import { useEffect, useMemo, useState } from "react";
import type { StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import { useActivityInspection } from "../activity-properties/useActivityInspection";
import { capabilityIds, resolveCapabilityLink } from "../shared/capabilities";
import { canonicalizeStateForWire } from "../workflow-model/activityInputWire";
import { createActivityNode, getChildSlots, type ChildSlot } from "../workflow-model/workflowAdapter";
import type { ActivityCatalogItem, ActivityNode } from "../workflow-model/workflowTypes";

export type PlacementScope = { owner: ActivityNode; property: string };
export type PlacementDecision = {
  nodeId: string;
  status: "Available" | "Configurable" | "Unknown" | "Conflict" | "Violation";
  reason?: string;
  answers: { key: string; answer: "Yes" | "No" | "Unknown" }[];
};
type Report = {
  requirements: string[];
  filters: { key: string; name: string }[];
  decisions: PlacementDecision[];
};
type Result = { report?: Report; failed?: boolean };

export function placementPath(root: ActivityNode | null | undefined, ownerId: string | undefined,
  slot: ChildSlot | undefined, catalog: Map<string, ActivityCatalogItem>): PlacementScope[] {
  if (!root || !slot || !ownerId) return [];
  function visit(owner: ActivityNode): PlacementScope[] | undefined {
    const scope = (property: string) => {
      // Only the enclosing configuration matters. Never include a sibling's payload in the palette request.
      const structure = owner.structure && { ...owner.structure, payload: {} };
      const node = canonicalizeStateForWire({ rootActivity: { ...owner, structure } }).rootActivity!;
      return { owner: node, property };
    };
    if (owner.nodeId === ownerId) return [scope(slot!.property)];
    for (const group of getChildSlots(owner, catalog)) {
      for (const child of group.activities) {
        const path = visit(child);
        if (path) return [scope(group.property), ...path];
      }
    }
  }
  return visit(root) ?? [];
}

export function accepts(decision?: PlacementDecision) {
  return !decision || decision.status === "Available" || decision.status === "Configurable";
}

export function placementReason(decision?: PlacementDecision) {
  if (!decision) return;
  if (decision.status === "Unknown") return "Unverified. " + decision.reason;
  if (decision.status === "Conflict") return "Conflicting sources. " + decision.reason;
  return decision.reason;
}

export function usePlacementReport(context: StudioEndpointContext, path: PlacementScope[], candidates: ActivityNode[]) {
  // The graph editor rematerializes objects on render. Key requests by wire content so typing into
  // search, panning and opening disclosures never repeat analysis or display another slot's result.
  const body = candidates.length ? JSON.stringify({ path, candidates }) : "";
  const [attempt, retry] = useState(0);
  const request = useMemo(() => ({ context, body, attempt }), [context, body, attempt]);
  const [result, setResult] = useState<Result & { request: typeof request }>();

  useEffect(() => {
    if (!request.body) return;
    const controller = new AbortController();
    const { signal } = controller;
    async function evaluate() {
      try {
        const url = await resolveCapabilityLink(request.context, capabilityIds.workflowDesign, "activity-placement");
        const query = JSON.parse(request.body) as { path: PlacementScope[]; candidates: ActivityNode[] };
        let report: Report | undefined;
        for (let i = 0; i < query.candidates.length; i += 256) {
          if (signal.aborted) return;
          const part = await request.context.http.postJson<Report>(url,
            { path: query.path, candidates: query.candidates.slice(i, i + 256) }, { signal });
          if (!report) report = part;
          else report.decisions.push(...part.decisions);
        }
        if (!signal.aborted) setResult({ request, report });
      } catch {
        if (!signal.aborted) setResult({ request, failed: true });
      }
    }
    void evaluate();
    return () => controller.abort();
  }, [request]);
  const current = result?.request === request ? result : undefined;
  return { ...current, loading: !!body && !current, retry: () => retry(value => value + 1) };
}

export function useActivityPlacement(context: StudioEndpointContext, root: ActivityNode | null | undefined,
  ownerId: string | undefined, slot: ChildSlot | undefined, catalog: Map<string, ActivityCatalogItem>, items: ActivityCatalogItem[]) {
  const enabled = useActivityInspection(context, "activity-placement");
  const path = useMemo(() => enabled ? placementPath(root, ownerId, slot, catalog) : [], [enabled, root, ownerId, slot, catalog]);
  const candidates = useMemo(() => enabled ? items.map(item =>
    canonicalizeStateForWire({ rootActivity: createActivityNode(item, item.activityVersionId) }).rootActivity!) : [], [enabled, items]);
  const result = usePlacementReport(context, path, candidates);
  const decisions = useMemo(() => new Map(result.report?.decisions.map(d => [d.nodeId, d])), [result.report]);
  return { ...result, decisions, path: enabled ? path : undefined };
}

export type ActivityPlacement = ReturnType<typeof useActivityPlacement>;
