// @vitest-environment node
import { describe, expect, it } from "vitest";
import { createActivityNode, flowchartStructureKind, sequenceStructureKind } from "../workflowAdapter";
import { planExtractNativeBlock, planUngroupNativeBlock, type NativeBlockContext, type NativeBlockPlan } from "../graph-authoring/nativeBlocks";
import { describeNativeBlockChange } from "../graph-authoring/nativeBlockPreview";
import { nativeBlockWorkflowState } from "../graph-authoring/nativeBlockEditorContext";
import { WORKFLOW_SCOPE_ID } from "../scopedVariables";
import type { ActivityCatalogItem, ActivityNode, VariableDefinition, WorkflowDefinitionState } from "../workflowTypes";
import { flowchartActivity, sequenceActivity, writeLine } from "./fixtures";

// #6707: a block extracted from the workflow root declares its transferred result on the workflow, since the
// kernel maps workflow variables only. Nested extraction keeps the owning container's declaration.
const action: ActivityCatalogItem = { ...writeLine, ports: [{ name: "Done", isBrowsable: true }] };
const outcomes = (item: ActivityCatalogItem) => ({ ...item, ports: [{ name: "Done" }], designFacets: [...item.designFacets ?? [], { kind: "elsa.outcomes", schemaVersion: "1", payload: { ports: [{ name: "Done" }] } }] });
const setVariable: ActivityCatalogItem = { ...action, activityVersionId: "elsa.intrinsic.set@1", intrinsic: { kind: "Set", valueInputKey: "value" } };
const catalog = [action, outcomes(sequenceActivity), outcomes(flowchartActivity), setVariable];
const node = (id: string): ActivityNode => ({ nodeId: id, activityVersionId: action.activityVersionId, inputs: [], outputs: [] });
const edge = (from: string, to: string) => ({ id: `${from}-${to}`, source: { nodeId: from }, target: { nodeId: to } });
function container(kind: "sequence" | "flowchart", id: string, children: ActivityNode[], extra = {}) {
  const result = createActivityNode(kind === "sequence" ? sequenceActivity : flowchartActivity, id);
  result.structure!.payload = { ...result.structure!.payload, activities: children, ...extra };
  return result;
}
const existing: VariableDefinition = { referenceKey: "new-block-result-1", name: "Block result 1", type: { alias: "Int32", collectionKind: "Single" }, storageDriverType: null, default: null };
function context(rootActivity: ActivityNode, workflowVariables: VariableDefinition[] | null = [existing]): NativeBlockContext {
  return {
    document: { rootActivity, layout: [{ nodeId: "b", x: 100, y: 80 }], activityPresentation: [], ...(workflowVariables ? { workflowVariables } : {}) },
    catalog: structuredClone(catalog), scope: [], canEdit: true, sourceKey: "workflow:1",
    // The Workflow editor's resource context is its state without the root, including the same variables.
    referenceContext: workflowVariables ? [{ variables: workflowVariables, inputs: [], outputs: [] }] : [],
    expressionScopePreservation: { revision: "test", allowsVariableAddition: () => true }
  };
}
function accepted(plan: NativeBlockPlan) {
  expect(plan.status, JSON.stringify(plan)).toBe("ready");
  if (plan.status !== "ready") throw new Error(JSON.stringify(plan));
  return plan;
}
const request = { nodeId: "new-block", displayName: "Grouped" };
const children = (owner: ActivityNode) => owner.structure!.payload.activities as ActivityNode[];
const reader = (producerScopeId?: string): ActivityNode["inputs"] => [
  { referenceKey: "text", value: { expressionType: "ActivityResult", value: { producerNodeId: "b", projectionKey: "$result", ...(producerScopeId ? { producerScopeId } : {}) } } },
  { referenceKey: "expression", value: { expressionType: "JavaScript", value: {
    language: "JavaScript", source: "args.prior + 1", resultType: { alias: "Object", collectionKind: "single" }, options: {}, capabilityProfile: "binding-pure-v1",
    parameters: { prior: { kind: "ActivityResult", producerNodeId: "b", projectionKey: "$result", ...(producerScopeId ? { producerScopeId } : {}) } }
  } } }
];

describe("Extract block result variables (#6707)", () => {
  it.each(["sequence", "flowchart"] as const)("declares a root %s block's result on the workflow, not on the root container", kind => {
    const root = kind === "sequence"
      ? container("sequence", "root", [node("a"), node("b"), node("c")])
      : container("flowchart", "root", [node("a"), node("b"), node("c")], { connections: [edge("a", "b"), edge("b", "c")], startNodeId: "a" });
    children(root)[2].inputs = reader("scope:root");
    const ctx = context(root);
    const before = structuredClone({ document: ctx.document, referenceContext: ctx.referenceContext });
    const plan = accepted(planExtractNativeBlock(ctx, { ...request, activityVersionId: (kind === "sequence" ? sequenceActivity : flowchartActivity).activityVersionId, selectedNodeIds: ["b"] }));
    expect({ document: ctx.document, referenceContext: ctx.referenceContext }).toEqual(before);

    // The root container declares nothing; the workflow gains one variable whose key and name avoid its existing one.
    expect(plan.document.rootActivity.structure!.payload.variables).toBeUndefined();
    expect(plan.document.workflowVariables).toEqual([existing, { referenceKey: "new-block-result-2", name: "Block result 2", type: { alias: "Elsa.Any", collectionKind: "Single" }, storageDriverType: null, default: null }]);

    // The Set inside the block and both readers name the variable at workflow scope.
    const block = children(plan.document.rootActivity).find(item => item.nodeId === "new-block")!;
    const capture = children(block).find(item => item.nodeId.startsWith("new-block-capture-"))!;
    expect(capture.intrinsic).toMatchObject({ kind: "set", variable: { referenceKey: "new-block-result-2", declaringScopeId: WORKFLOW_SCOPE_ID } });
    const consumer = children(plan.document.rootActivity).find(item => item.nodeId === "c")!;
    expect(consumer.inputs[0]).toEqual({ referenceKey: "text", value: { expressionType: "Variable", value: { referenceKey: "new-block-result-2", declaringScopeId: WORKFLOW_SCOPE_ID } } });
    const expression = (consumer.inputs[1] as { value: { value: { source: string; parameters: unknown } } }).value.value;
    expect(expression.source).toBe("args.prior + 1");
    expect(expression.parameters).toEqual({ prior: { kind: "Variable", declaringScopeNodeId: WORKFLOW_SCOPE_ID, variableKey: "new-block-result-2" } });

    // The review dialog still lists the added variable.
    expect(describeNativeBlockChange(ctx.document, plan.document, ctx.catalog).addedVariables).toEqual(["Block result 2 in the workflow"]);

    // Ungroup keeps the transfer and its workflow variable.
    const inverse = accepted(planUngroupNativeBlock({ ...ctx, document: plan.document }, "new-block"));
    expect(inverse.document.workflowVariables).toEqual(plan.document.workflowVariables);
    expect(children(inverse.document.rootActivity).map(item => item.nodeId)).toEqual(["a", "b", capture.nodeId, "c"]);
  });

  it("keeps a nested block's result on the owning container", () => {
    const inner = container("sequence", "inner", [node("b"), node("c")]);
    children(inner)[1].inputs = reader("scope:inner");
    const ctx = context(container("sequence", "root", [node("a"), inner]));
    ctx.scope = [{ ownerNodeId: "inner", slotId: `${sequenceStructureKind}:activities`, label: "Inner" }];
    const plan = accepted(planExtractNativeBlock(ctx, { ...request, activityVersionId: sequenceActivity.activityVersionId, selectedNodeIds: ["b"] }));
    expect(plan.document.workflowVariables).toEqual([existing]);
    expect(plan.document.rootActivity.structure!.payload.variables).toBeUndefined();
    const owner = children(plan.document.rootActivity)[1];
    expect(owner.structure!.payload.variables).toEqual([expect.objectContaining({ referenceKey: "new-block-result-2", name: "Block result 2" })]);
    const capture = children(children(owner)[0])[1];
    expect(capture.intrinsic).toMatchObject({ variable: { referenceKey: "new-block-result-2", declaringScopeId: "inner" } });
    expect(children(owner)[1].inputs[0]).toEqual({ referenceKey: "text", value: { expressionType: "Variable", value: { referenceKey: "new-block-result-2", declaringScopeId: "inner" } } });
    expect(describeNativeBlockChange(ctx.document, plan.document, ctx.catalog).addedVariables).toEqual(["Block result 2 in Sequence"]);
  });

  it("lets a nested extraction proceed beside a malformed workflow declaration, which only a root extraction refuses", () => {
    const malformed = [existing, { name: "No key" }] as unknown as VariableDefinition[];
    const inner = container("sequence", "inner", [node("b"), node("c")]);
    children(inner)[1].inputs = reader("scope:inner");
    const nested = context(container("sequence", "root", [node("a"), inner]), malformed);
    nested.scope = [{ ownerNodeId: "inner", slotId: `${sequenceStructureKind}:activities`, label: "Inner" }];
    const plan = accepted(planExtractNativeBlock(nested, { ...request, activityVersionId: sequenceActivity.activityVersionId, selectedNodeIds: ["b"] }));
    expect(children(plan.document.rootActivity)[1].structure!.payload.variables).toEqual([expect.objectContaining({ referenceKey: "new-block-result-2" })]);
    const root = container("sequence", "root", [node("a"), node("b"), node("c")]);
    children(root)[2].inputs = reader();
    const refused = planExtractNativeBlock(context(root, malformed), { ...request, activityVersionId: sequenceActivity.activityVersionId, selectedNodeIds: ["b"] });
    expect(refused).toMatchObject({ status: "refused", diagnostics: [{ code: "malformed-variables", path: "workflowVariables" }] });
  });

  it("keeps the root container declaration for a host without a workflow scope", () => {
    const root = container("sequence", "root", [node("a"), node("b"), node("c")]);
    children(root)[2].inputs = reader();
    const plan = accepted(planExtractNativeBlock(context(root, null), { ...request, activityVersionId: sequenceActivity.activityVersionId, selectedNodeIds: ["b"] }));
    expect(plan.document.workflowVariables).toBeUndefined();
    expect(plan.document.rootActivity.structure!.payload.variables).toEqual([expect.objectContaining({ referenceKey: "new-block-result-1", name: "Block result 1" })]);
    expect(children(plan.document.rootActivity)[2].inputs[0]).toEqual({ referenceKey: "text", value: { expressionType: "Variable", value: { referenceKey: "new-block-result-1", declaringScopeId: "root" } } });
  });

  it("refuses an opaque workflow-level read that a new workflow variable could change", () => {
    const root = container("sequence", "root", [node("a"), node("b"), node("c")]);
    children(root)[2].inputs = reader();
    const ctx = context(root);
    ctx.referenceContext = [{ variables: [existing], outputs: [{ value: { expressionType: "JavaScript", value: "getVariable('Block result 2')" } }] }];
    expect(planExtractNativeBlock(ctx, { ...request, activityVersionId: sequenceActivity.activityVersionId, selectedNodeIds: ["b"] }))
      .toMatchObject({ status: "refused", diagnostics: [{ code: "opaque-result-scope", path: "referenceContext[0].outputs[0].value" }] });
  });
});

describe("Workflow editor native block state (#6707)", () => {
  const state: WorkflowDefinitionState = { rootActivity: node("old"), variables: [existing], inputs: [] };
  it("saves the workflow variables an edit declared with the new root", () => {
    const added = { ...existing, referenceKey: "new-block-result-2", name: "Block result 2" };
    const next = nativeBlockWorkflowState(state, { rootActivity: node("new"), layout: [], activityPresentation: [], workflowVariables: [existing, added] });
    expect(next).toEqual({ rootActivity: node("new"), variables: [existing, added], inputs: [] });
  });

  it("leaves the workflow variables alone when the edit declared none", () => {
    expect(nativeBlockWorkflowState(state, { rootActivity: node("new"), layout: [], activityPresentation: [], workflowVariables: [existing] }).variables).toBe(state.variables);
    expect(nativeBlockWorkflowState({ rootActivity: node("old") }, { rootActivity: node("new"), layout: [], activityPresentation: [], workflowVariables: [] })).toEqual({ rootActivity: node("new") });
    expect(nativeBlockWorkflowState(state, { rootActivity: node("new"), layout: [], activityPresentation: [] }).variables).toBe(state.variables);
  });
});
