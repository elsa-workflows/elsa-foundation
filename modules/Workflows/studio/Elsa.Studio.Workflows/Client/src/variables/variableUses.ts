import { useMemo } from "react";
import type { StudioActivityInputDescriptor, StudioActivityOutputDescriptor, StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import { findActivityNode, getChildSlots, type ActivityCatalogLookup } from "../workflow-model/workflowAdapter";
import { resolveActivityLabel } from "../activities/activityPresentation";
import { isPlainRecord } from "../workflow-model/workflowProperties";
import type { ActivityCatalogItem, ActivityNode, ActivityPresentationRecord, WorkflowDefinitionState } from "../workflow-model/workflowTypes";
import { readVariableReference, WORKFLOW_SCOPE_ID } from "./scopedVariables";
import { planVariableRename } from "./variableRenameApi";

/** An activity's input or output that needs the variable. The key is empty for a place that is neither. An empty node is the graph itself. */
export interface VariableUse {
  nodeId: string;
  key: string;
}

/** Whether the value holds a reference to the variable, at any depth outside the given activities. */
function refersToVariable(value: unknown, scopeId: string, referenceKey: string, outside: ActivityNode[] = []): boolean {
  if (Array.isArray(value)) return value.some(item => refersToVariable(item, scopeId, referenceKey, outside));
  if (!isPlainRecord(value) || outside.some(activity => activity === value)) return false;
  const reference = [value.type, value.expressionType, value.syntax].includes("Variable") ? readVariableReference(value.value)
    : "declaringScopeId" in value ? readVariableReference(value) : null;
  return reference?.referenceKey === referenceKey && (reference.declaringScopeId || WORKFLOW_SCOPE_ID) === scopeId
    || Object.values(value).some(item => refersToVariable(item, scopeId, referenceKey, outside));
}

/** Whether a script in the value reads the variable by its name, as in `variables.Total` or `variables["Total"]`. */
function readsVariable(value: unknown, name: string): boolean {
  if (typeof value === "string") {
    const literal = name.replace(/[.*+?^${}()|[\]\\]/g, "\\$&");
    return new RegExp(`\\bvariables\\s*(?:\\??\\.\\s*${literal}(?![\\w$])|(?:\\?\\.)?\\[\\s*(["'\`])${literal}\\1)`, "i").test(value);
  }
  return value !== null && typeof value === "object" && Object.values(value).some(item => readsVariable(item, name));
}

/** The inputs and outputs bound to the variable by its key. Scripts name a variable instead, so they are not here. */
export function findVariableReferences(root: ActivityNode | null | undefined, scopeId: string, referenceKey: string, catalog?: ActivityCatalogLookup): VariableUse[] {
  const uses: VariableUse[] = [];
  const visit = (node: ActivityNode) => {
    const children = getChildSlots(node, catalog).flatMap(slot => slot.activities);
    const refers = (value: unknown) => refersToVariable(value, scopeId, referenceKey, children);
    const add = (key: string) => { if (!uses.some(use => use.nodeId === node.nodeId && use.key === key)) uses.push({ nodeId: node.nodeId, key }); };
    const { inputs, outputs, structure, intrinsic, ...authored } = node;
    for (const [key, value] of Object.entries(authored)) if (refers(value)) add(key);
    // An input or output that was not edited since it was loaded stays in its list; an edited one hides its entry there.
    for (const argument of [...inputs ?? [], ...outputs ?? []])
      if (isPlainRecord(argument) && typeof argument.referenceKey === "string" && !(argument.referenceKey in authored) && refers(argument.value)) add(argument.referenceKey);
    if (refers(structure) || refers(intrinsic)) add("");
    children.forEach(visit);
  };
  if (root) visit(root);
  return uses;
}

/** The activity and its input or output as the author knows them. */
export function labelActivityMember({ nodeId, key }: VariableUse, root: ActivityNode | null | undefined, presentation: ActivityPresentationRecord[] | undefined, catalog: Map<string, ActivityCatalogItem>) {
  if (!nodeId) return { activity: `Output ${key}`, input: "" };
  const node = findActivityNode(root, nodeId, catalog);
  if (!node) return { activity: nodeId, input: key };
  const item = catalog.get(node.activityVersionId);
  const members = [...item?.inputs ?? [], ...item?.outputs ?? []] as (StudioActivityInputDescriptor | StudioActivityOutputDescriptor)[];
  const member = members.find(candidate => candidate.name.toLowerCase() === key.toLowerCase());
  return {
    activity: resolveActivityLabel(presentation?.find(record => record.nodeId === nodeId), item, item?.activityTypeKey ?? node.activityVersionId),
    input: member ? member.displayName || member.name : key
  };
}

/** Finds what needs a variable, in the graph as it is now. */
export interface VariableUses {
  /** The inputs and outputs bound to the variable. */
  bound(scopeId: string, referenceKey: string): VariableUse[];
  /** The scripts that the server finds reading the variable. Null when it did not check them. */
  scripts(scopeId: string, referenceKey: string, name: string): Promise<VariableUse[] | null>;
  /** The uses as the author knows them. Activities with the same name are counted. */
  describe(uses: VariableUse[]): string[];
}

/** A new object for every change of the graph, so that what it told before can be asked again. */
export function useVariableUses({ context, state, presentation, catalog, results }: {
  context: StudioEndpointContext;
  state: WorkflowDefinitionState | undefined;
  /** The values that the graph itself returns, by the name of the output. */
  results?: { name: string; value: unknown }[];
  presentation: ActivityPresentationRecord[] | undefined;
  catalog: Map<string, ActivityCatalogItem>;
}): VariableUses {
  return useMemo(() => ({
    bound: (scopeId, referenceKey) => [
      ...findVariableReferences(state?.rootActivity, scopeId, referenceKey, catalog),
      ...(results ?? []).filter(result => refersToVariable(result.value, scopeId, referenceKey)).map(result => ({ nodeId: "", key: result.name }))
    ],
    scripts: async (scopeId, referenceKey, name) => {
      if (!state) return null;
      try {
        // What a rename has to change is what reads the variable now. A script with a computed name only might read it.
        const plan = await planVariableRename(context, state, scopeId, referenceKey, `${name}_`);
        return plan && [
          ...[...plan.edits, ...plan.flags.filter(flag => flag.reason !== "ComputedRead" && flag.reason !== "Captured")]
            .map(({ nodeId, inputKey }) => ({ nodeId, key: inputKey })),
          // The server looks at the activities only.
          ...(results ?? []).filter(result => readsVariable(result.value, name)).map(result => ({ nodeId: "", key: result.name }))
        ];
      } catch {
        return null;
      }
    },
    describe: uses => {
      const distinct = new Map(uses.map(use => [`${use.nodeId}/${use.key}`, use]));
      const counts = new Map<string, number>();
      for (const use of distinct.values()) {
        const { activity, input } = labelActivityMember(use, state?.rootActivity, presentation, catalog);
        const label = input ? `${activity} (${input})` : activity;
        counts.set(label, (counts.get(label) ?? 0) + 1);
      }
      return [...counts].map(([label, count]) => count === 1 ? label : `${label} ×${count}`);
    }
  }), [catalog, context, presentation, results, state]);
}
