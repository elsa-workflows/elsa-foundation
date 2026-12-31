import {
  activityDisplayNameMaxLength,
  indexActivityPresentation,
  resolveActivityLabel
} from "../../activities/activityPresentation";
import { flowchartStructureKind } from "../../workflow-model/flowchartStartNode";
import {
  collectActivityNodeIds,
  getChildSlots,
  findActivityNode,
  bpmnStructureKind,
  replaceSlotActivities,
  resolveScope,
  updateScopeOwner,
  type ActivityCatalogLookup,
  type ChildSlot,
  type ScopeFrame
} from "../../workflow-model/workflowAdapter";
import { compensationScopeStructureKind, compensationStepsSlotId } from "../../compensation/compensationScope";
import { remapActivityReferences, type ActivityReferenceResourceKind } from "./activityReferenceRemapping";
import type {
  ActivityNode,
  ActivityPresentationRecord,
  DesignMetadataRecord,
  WorkflowDraft
} from "../../workflow-model/workflowTypes";

export const duplicatePositionOffset = { x: 40, y: 40 };

export interface ActivityClipboardSnapshot {
  activities: ActivityNode[];
  siblingConnections: Record<string, unknown>[];
  layout: DesignMetadataRecord[];
  presentation: ActivityPresentationRecord[];
}

export interface ActivityDuplicatePlan {
  activities: ActivityNode[];
  siblingConnections: Record<string, unknown>[];
  layout: DesignMetadataRecord[];
  presentation: ActivityPresentationRecord[];
  selectedNodeIds: string[];
  idMap: Map<string, string>;
}

export type ActivityClipboardShortcut = "copy" | "paste" | "duplicate";

/** A slot such as the Then of an If holds one activity, so it takes a copy only while it is empty. */
export function canAddCopies(slot: ChildSlot, count: number) {
  return slot.cardinality === "many" || slot.activities.length + count <= 1;
}

export function matchActivityClipboardShortcut(event: {
  key: string;
  metaKey: boolean;
  ctrlKey: boolean;
  altKey: boolean;
  shiftKey: boolean;
}): ActivityClipboardShortcut | null {
  if (!(event.metaKey || event.ctrlKey) || event.altKey || event.shiftKey) return null;
  const key = event.key.toLowerCase();
  if (key === "c") return "copy";
  if (key === "v") return "paste";
  if (key === "d") return "duplicate";
  return null;
}

export function allocateActivityNodeId(
  prefix: string,
  usedIds: Set<string>,
  createSuffix: () => string = () => crypto.randomUUID().slice(0, 8)
) {
  const base = prefix.replace(/[^a-z0-9]+/gi, "").toLowerCase() || "activity";
  let next = `${base}-${createSuffix()}`;
  while (usedIds.has(next)) next = `${base}-${createSuffix()}`;
  usedIds.add(next);
  return next;
}

export function uniqueCopiedDisplayName(name: string, taken: Set<string>) {
  const base = name.trim() || "Activity";
  const assign = (candidate: string) => {
    const clipped = candidate.slice(0, activityDisplayNameMaxLength);
    taken.add(clipped.toLowerCase());
    return clipped;
  };
  const first = `${base} (copy)`;
  if (!taken.has(first.toLowerCase())) return assign(first);
  let index = 2;
  while (taken.has(`${base} (copy ${index})`.toLowerCase())) index += 1;
  return assign(`${base} (copy ${index})`);
}

export function snapshotSelectedActivities(options: {
  selectedNodeIds: string[];
  scopeActivities: ActivityNode[];
  scopeOwner: ActivityNode | null;
  catalog: ActivityCatalogLookup;
  layout: DesignMetadataRecord[];
  presentation: ActivityPresentationRecord[];
}): ActivityClipboardSnapshot | null {
  const selected = new Set(options.selectedNodeIds);
  const activities = options.scopeActivities.filter(activity => selected.has(activity.nodeId));
  if (activities.length === 0) return null;

  const copiedIds = new Set<string>();
  for (const activity of activities) {
    for (const nodeId of collectActivityNodeIds(activity, options.catalog)) copiedIds.add(nodeId);
  }

  return {
    activities: activities.map(activity => cloneValue(activity)),
    siblingConnections: readFlowchartConnections(options.scopeOwner)
      .filter(connection => {
        const source = readConnectionNodeId(connection, "source");
        const target = readConnectionNodeId(connection, "target");
        return !!source && !!target && selected.has(source) && selected.has(target);
      })
      .map(connection => cloneValue(connection)),
    layout: options.layout.filter(record => copiedIds.has(record.nodeId)).map(record => ({ ...record })),
    presentation: options.presentation.filter(record => copiedIds.has(record.nodeId)).map(record => ({ ...record }))
  };
}

export function planActivityDuplicate(options: {
  snapshot: ActivityClipboardSnapshot;
  resourceKind: ActivityReferenceResourceKind;
  draft: WorkflowDraft;
  frames: ScopeFrame[];
  catalog: ActivityCatalogLookup;
  allocateId?: (prefix: string, usedIds: Set<string>) => string;
  /** Where the top left copy goes. Without it, the copies go next to their originals. */
  at?: { x: number; y: number };
}): ActivityDuplicatePlan | null {
  const scope = resolveScope(options.draft.state.rootActivity, options.frames, options.catalog);
  if (!scope || !canAddCopies(scope.slot, options.snapshot.activities.length)) return null;
  if (options.snapshot.activities.length === 0) return null;

  const usedIds = options.draft.state.rootActivity
    ? collectActivityNodeIds(options.draft.state.rootActivity, options.catalog)
    : new Set<string>();
  for (const connection of readFlowchartConnections(scope.owner)) {
    const connectionId = readString(connection, "id");
    if (connectionId) usedIds.add(connectionId);
  }
  collectStructureIdentityIds(options.draft.state.rootActivity, options.catalog, usedIds);

  const allocateId = options.allocateId ?? allocateActivityNodeId;
  const topLevelIds = new Set(options.snapshot.activities.map(activity => activity.nodeId));
  // Allocate the complete selected forest before rewriting any reference, including sibling reads.
  // Structural identities must not authorize a producer or lexical-scope remap.
  const idMap = new Map<string, string>();
  const structureIdMap = new Map<string, string>();
  for (const activity of options.snapshot.activities) {
    for (const nodeId of collectActivityNodeIds(activity, options.catalog)) {
      if (!idMap.has(nodeId)) idMap.set(nodeId, allocateId(nodeIdPrefix(nodeId), usedIds));
    }
  }
  for (const activity of options.snapshot.activities) {
    for (const identity of collectStructureIdentityIds(activity, options.catalog, new Set())) {
      if (!structureIdMap.has(identity)) structureIdMap.set(identity, allocateId(nodeIdPrefix(identity), usedIds));
    }
  }
  const activities = options.snapshot.activities.map(activity =>
    rewriteActivityIds(cloneValue(activity), options.catalog, idMap, structureIdMap, options.resourceKind));

  const takenNames = collectDisplayNames(options.draft.state.rootActivity, options.draft.activityPresentation, options.catalog);
  const presentationBySource = indexActivityPresentation(options.snapshot.presentation);
  const presentation: ActivityPresentationRecord[] = [];
  for (const [from, to] of idMap) {
    const sourceActivity = findCopiedActivity(options.snapshot.activities, from, options.catalog);
    if (!sourceActivity) continue;
    const sourcePresentation = presentationBySource.get(from);
    if (!topLevelIds.has(from)) {
      if (sourcePresentation) presentation.push({ ...sourcePresentation, nodeId: to });
      continue;
    }
    const catalogItem = resolveCatalogItem(sourceActivity, options.catalog);
    const label = resolveActivityLabel(
      sourcePresentation,
      catalogItem,
      catalogItem?.activityTypeKey ?? sourceActivity.activityVersionId
    );
    presentation.push({
      nodeId: to,
      displayName: uniqueCopiedDisplayName(label, takenNames),
      description: sourcePresentation?.description
    });
  }

  const layoutBySource = new Map(options.snapshot.layout.map(record => [record.nodeId, record]));
  const originals = options.snapshot.layout.filter(record => topLevelIds.has(record.nodeId));
  const offset = options.at
    ? { x: options.at.x - Math.min(...originals.map(record => record.x)), y: options.at.y - Math.min(...originals.map(record => record.y)) }
    : { ...duplicatePositionOffset };
  // The next copy of the same activity must not hide the previous one.
  while (!options.at && originals.some(record => options.draft.layout.some(other => other.x === Math.round(record.x + offset.x) && other.y === Math.round(record.y + offset.y)))) {
    offset.x += duplicatePositionOffset.x;
    offset.y += duplicatePositionOffset.y;
  }
  const layout = [...idMap.entries()].flatMap(([from, to]) => {
    const isTopLevel = topLevelIds.has(from);
    if (scope.slot.mode === "sequence" && isTopLevel) return [];
    const source = layoutBySource.get(from);
    // An activity that was never placed has no record to move.
    if (!source) return isTopLevel && options.at ? [{ nodeId: to, x: Math.round(options.at.x), y: Math.round(options.at.y) }] : [];
    return [{
      ...source,
      nodeId: to,
      x: Math.round(source.x + (isTopLevel ? offset.x : 0)),
      y: Math.round(source.y + (isTopLevel ? offset.y : 0))
    }];
  });

  const siblingConnections = options.snapshot.siblingConnections.map(connection =>
    rewriteConnection(connection, idMap, usedIds, allocateId));

  return {
    activities,
    siblingConnections,
    layout,
    presentation,
    selectedNodeIds: options.snapshot.activities
      .map(activity => idMap.get(activity.nodeId))
      .filter((nodeId): nodeId is string => !!nodeId),
    idMap
  };
}

export function applyActivityDuplicatePlan(
  draft: WorkflowDraft,
  frames: ScopeFrame[],
  plan: ActivityDuplicatePlan,
  catalog: ActivityCatalogLookup,
  insertAfterNodeId?: string
): WorkflowDraft | null {
  const rootActivity = draft.state.rootActivity;
  if (!rootActivity || plan.activities.length === 0) return null;
  const scope = resolveScope(rootActivity, frames, catalog);
  if (!scope) return null;

  const afterIndex = scope.slot.mode === "sequence" && insertAfterNodeId
    ? scope.slot.activities.findIndex(activity => activity.nodeId === insertAfterNodeId)
    : -1;
  const insertIndex = afterIndex >= 0 ? afterIndex + 1 : scope.slot.activities.length;
  const nextActivities = [...scope.slot.activities.slice(0, insertIndex), ...plan.activities, ...scope.slot.activities.slice(insertIndex)];
  let nextOwner = replaceSlotActivities(scope.owner, scope.slot, nextActivities);
  if (plan.siblingConnections.length > 0 && nextOwner.structure?.kind === flowchartStructureKind) {
    const connections = [...readFlowchartConnections(nextOwner), ...plan.siblingConnections];
    nextOwner = {
      ...nextOwner,
      structure: nextOwner.structure
        ? {
            ...nextOwner.structure,
            payload: {
              ...nextOwner.structure.payload,
              connections
            }
          }
        : nextOwner.structure
    };
  }

  return {
    ...draft,
    layout: [...draft.layout, ...plan.layout],
    activityPresentation: [...(draft.activityPresentation ?? []), ...plan.presentation],
    state: {
      ...draft.state,
      rootActivity: updateScopeOwner(rootActivity, frames, nextOwner, catalog)
    }
  };
}

export function pasteActivitiesIntoDraft(options: {
  draft: WorkflowDraft;
  frames: ScopeFrame[];
  snapshot: ActivityClipboardSnapshot;
  resourceKind: ActivityReferenceResourceKind;
  catalog: ActivityCatalogLookup;
  allocateId?: (prefix: string, usedIds: Set<string>) => string;
  /** Where the top left copy goes. Without it, the copies go next to their originals. */
  at?: { x: number; y: number };
  insertAfterNodeId?: string;
}) {
  const plan = planActivityDuplicate(options);
  if (!plan) return null;
  const nextDraft = applyActivityDuplicatePlan(options.draft, options.frames, plan, options.catalog, options.insertAfterNodeId);
  return nextDraft ? { draft: nextDraft, selectedNodeIds: plan.selectedNodeIds, idMap: plan.idMap } : null;
}

function ownedChildSlots(activity: ActivityNode, catalog: ActivityCatalogLookup) {
  // The compensation Steps slot is an aggregate view over the per-step owned locations.
  return getChildSlots(activity, catalog).filter(slot =>
    activity.structure?.kind !== compensationScopeStructureKind || slot.id !== compensationStepsSlotId);
}

function rewriteActivityIds(activity: ActivityNode, catalog: ActivityCatalogLookup,
  activityIds: Map<string, string>, structureIds: Map<string, string>, resourceKind: ActivityReferenceResourceKind): ActivityNode {
  let next = remapActivityReferences(activity, resolveCatalogItem(activity, catalog), activityIds, resourceKind);
  next = { ...next, nodeId: activityIds.get(activity.nodeId) ?? activity.nodeId };
  for (const slot of ownedChildSlots(activity, catalog)) {
    next = rewriteOwnedSlot(next, slot, child => rewriteActivityIds(child, catalog, activityIds, structureIds, resourceKind));
  }
  if (!next.structure) return next;
  const payload = { ...next.structure.payload };
  if (next.structure.kind === flowchartStructureKind) {
    if (Array.isArray(payload.connections)) payload.connections = payload.connections.map(item =>
      isRecord(item) ? rewriteConnection(item, activityIds, undefined, undefined, structureIds) : item);
    if (typeof payload.startNodeId === "string") payload.startNodeId = activityIds.get(payload.startNodeId) ?? payload.startNodeId;
    if (isRecord(payload.nodeMetadata)) payload.nodeMetadata = remapRecordKeys(payload.nodeMetadata, activityIds);
    if (isRecord(payload.connectionMetadata)) payload.connectionMetadata = remapRecordKeys(payload.connectionMetadata, structureIds);
  }
  if (next.structure.kind === bpmnStructureKind) {
    if (Array.isArray(payload.elements)) payload.elements = payload.elements.map(item => rewriteBpmnElement(item, activityIds, structureIds));
    if (Array.isArray(payload.sequenceFlows)) payload.sequenceFlows = payload.sequenceFlows.map(item => rewriteBpmnFlow(item, structureIds));
  }
  return { ...next, structure: { ...next.structure, payload } };
}

/** The designer projects only recognized children. Copy must retain raw unknown entries at the owned location. */
function rewriteOwnedSlot(owner: ActivityNode, slot: ChildSlot, rewrite: (child: ActivityNode) => ActivityNode): ActivityNode {
  if (!owner.structure) return owner;
  const mapValue = (value: unknown) => slot.cardinality === "many" && Array.isArray(value)
    ? value.map(child => isActivityNode(child) ? rewrite(child) : child)
    : slot.cardinality === "single" && isActivityNode(value) ? rewrite(value) : value;
  const payload = owner.structure.payload;
  if (slot.collectionProperty && slot.childProperty && slot.collectionIndex !== undefined) {
    const collection = payload[slot.collectionProperty];
    if (!Array.isArray(collection)) return owner;
    const item = collection[slot.collectionIndex];
    if (!isRecord(item) || !(slot.childProperty in item)) return owner;
    const nextCollection = [...collection];
    nextCollection[slot.collectionIndex] = { ...item, [slot.childProperty]: mapValue(item[slot.childProperty]) };
    return { ...owner, structure: { ...owner.structure, payload: { ...payload, [slot.collectionProperty]: nextCollection } } };
  }
  if (!(slot.property in payload)) return owner;
  return { ...owner, structure: { ...owner.structure, payload: { ...payload, [slot.property]: mapValue(payload[slot.property]) } } };
}

function rewriteConnection(
  connection: Record<string, unknown>,
  idMap: Map<string, string>,
  usedIds?: Set<string>,
  allocateId?: (prefix: string, usedIds: Set<string>) => string,
  structureIds?: Map<string, string>
) {
  const next = { ...connection };
  const source = isRecord(connection.source) ? { ...connection.source } : null;
  const target = isRecord(connection.target) ? { ...connection.target } : null;
  if (source && typeof source.nodeId === "string") source.nodeId = idMap.get(source.nodeId) ?? source.nodeId;
  if (target && typeof target.nodeId === "string") target.nodeId = idMap.get(target.nodeId) ?? target.nodeId;
  if (source) next.source = source;
  if (target) next.target = target;
  const previousId = readString(connection, "id");
  if (previousId) {
    next.id = structureIds?.get(previousId)
      ?? (usedIds && allocateId ? allocateId("flow", usedIds) : `${previousId}-copy`);
  }
  return next;
}

function rewriteBpmnElement(value: unknown, idMap: Map<string, string>, structureIds: Map<string, string>) {
  if (!isRecord(value)) return value;
  const next = { ...value };
  if (typeof next.elementId === "string") next.elementId = structureIds.get(next.elementId) ?? next.elementId;
  if (typeof next.childNodeId === "string") next.childNodeId = idMap.get(next.childNodeId) ?? next.childNodeId;
  if (typeof next.defaultFlowId === "string") next.defaultFlowId = structureIds.get(next.defaultFlowId) ?? next.defaultFlowId;
  return next;
}

function rewriteBpmnFlow(value: unknown, idMap: Map<string, string>) {
  if (!isRecord(value)) return value;
  const next = { ...value };
  if (typeof next.flowId === "string") next.flowId = idMap.get(next.flowId) ?? next.flowId;
  if (typeof next.sourceRef === "string") next.sourceRef = idMap.get(next.sourceRef) ?? next.sourceRef;
  if (typeof next.targetRef === "string") next.targetRef = idMap.get(next.targetRef) ?? next.targetRef;
  return next;
}

function collectStructureIdentityIds(
  activity: ActivityNode | null | undefined,
  catalog: ActivityCatalogLookup,
  result: Set<string>
) {
  if (!activity) return result;
  const structure = activity.structure;
  const payload = structure?.payload;
  if (payload && structure.kind === bpmnStructureKind) {
    if (Array.isArray(payload.elements)) for (const element of payload.elements) {
      if (isRecord(element) && typeof element.elementId === "string") result.add(element.elementId);
    }
    if (Array.isArray(payload.sequenceFlows)) for (const flow of payload.sequenceFlows) {
      if (isRecord(flow) && typeof flow.flowId === "string") result.add(flow.flowId);
    }
  }
  if (payload && structure.kind === flowchartStructureKind && Array.isArray(payload.connections)) {
    for (const connection of payload.connections) {
      const connectionId = isRecord(connection) ? readString(connection, "id") : null;
      if (connectionId) result.add(connectionId);
    }
  }
  for (const slot of ownedChildSlots(activity, catalog)) {
    for (const child of slot.activities) collectStructureIdentityIds(child, catalog, result);
  }
  return result;
}

function collectDisplayNames(
  root: ActivityNode | null | undefined,
  presentation: ActivityPresentationRecord[] | undefined,
  catalog: ActivityCatalogLookup
) {
  const names = new Set<string>();
  const presentationByNodeId = indexActivityPresentation(presentation);
  const visit = (activity: ActivityNode | null | undefined) => {
    if (!activity) return;
    const catalogItem = resolveCatalogItem(activity, catalog);
    const label = resolveActivityLabel(
      presentationByNodeId.get(activity.nodeId),
      catalogItem,
      catalogItem?.activityTypeKey ?? activity.activityVersionId
    );
    if (label) names.add(label.toLowerCase());
    for (const slot of ownedChildSlots(activity, catalog)) for (const child of slot.activities) visit(child);
  };
  visit(root);
  return names;
}

function findCopiedActivity(
  activities: ActivityNode[],
  nodeId: string,
  catalog: ActivityCatalogLookup
): ActivityNode | null {
  for (const activity of activities) {
    const found = findActivityNode(activity, nodeId, catalog);
    if (found) return found;
  }
  return null;
}

function readFlowchartConnections(owner: ActivityNode | null | undefined): Record<string, unknown>[] {
  const connections = owner?.structure?.payload.connections;
  return Array.isArray(connections) ? connections.filter(isRecord) : [];
}

function readConnectionNodeId(connection: Record<string, unknown>, side: "source" | "target") {
  const endpoint = connection[side];
  return isRecord(endpoint) && typeof endpoint.nodeId === "string" ? endpoint.nodeId : null;
}

function remapRecordKeys(record: Record<string, unknown>, idMap: Map<string, string>) {
  return Object.fromEntries(Object.entries(record).map(([key, value]) => [idMap.get(key) ?? key, value]));
}

function resolveCatalogItem(activity: ActivityNode, catalog: ActivityCatalogLookup) {
  if (!catalog) return undefined;
  if (Array.isArray(catalog)) return catalog.find(item => item.activityVersionId === activity.activityVersionId);
  if (catalog instanceof Map) return catalog.get(activity.activityVersionId);
  return catalog.activityVersionId === activity.activityVersionId ? catalog : undefined;
}

function nodeIdPrefix(nodeId: string) {
  return nodeId.replace(/-[a-f0-9]{8}$/i, "") || nodeId;
}

function isActivityNode(value: unknown): value is ActivityNode {
  return isRecord(value) && typeof value.nodeId === "string" && typeof value.activityVersionId === "string";
}

function isRecord(value: unknown): value is Record<string, unknown> {
  return !!value && typeof value === "object" && !Array.isArray(value);
}

function readString(record: Record<string, unknown>, key: string) {
  const value = record[key];
  return typeof value === "string" && value ? value : null;
}

function cloneValue<T>(value: T): T {
  return typeof structuredClone === "function"
    ? structuredClone(value)
    : JSON.parse(JSON.stringify(value)) as T;
}
