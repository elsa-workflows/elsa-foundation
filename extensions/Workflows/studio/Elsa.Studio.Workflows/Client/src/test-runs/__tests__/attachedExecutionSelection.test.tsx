import { flushSync } from "react-dom";
import { createRoot, type Root } from "react-dom/client";
import { afterEach, beforeEach, expect, it, vi } from "vitest";
import { authSessionEndedEvent, authSessionStartedEvent, type StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import { buildExecutableActivityGraph, type ExecutableActivityGraph } from "../../executables/executableGraph";
import type { ActivityCatalogItem, ActivityExecutionInspection, ActivityExecutionStateSummary, WorkflowExecutableNode } from "../../workflow-model/workflowTypes";
import { prepareAttachedExecution } from "../prepareAttachedExecution";
import { findMatchingExecutionScope, isKnownExecutionInScope, loadExecutionScope, resolveExecutionScopeAncestorId, resolveKnownExecutionScope, sameExecutionScopes, trimExecutionScopesForTarget, type ExecutionScopeEntry } from "../../runs/activities/executionScope";
import { useAttachedExecutionSelection, type AttachedExecutionSelection } from "../useAttachedExecutionSelection";

const api = vi.hoisted(() => ({ browse: vi.fn(), inspect: vi.fn(), layout: vi.fn(), supported: vi.fn(), payload: vi.fn() }));
vi.mock("../../runs/activities/activityExecutionValuePayloadApi", () => ({ getActivityExecutionValuePayload: api.payload }));
vi.mock("../../runs/runtimeApi", () => ({ browseActivityExecutions: api.browse, getActivityExecutionInspection: api.inspect,
  getActivityExecutionLayout: api.layout, supportsActivityExecutionBrowsing: api.supported }));
const context = {} as StudioEndpointContext;
const summary = (id = "write-4", node = "write", parent: string | null = "body-4"): ActivityExecutionStateSummary => ({
  activityExecutionId: id, executableNodeId: node, authoredActivityId: node, workflowExecutionId: "run",
  activityType: "Test.Activity", activityTypeVersion: "1", status: "Completed", scheduledAt: "2026-10-27T10:00:00Z",
  parentActivityExecutionId: parent, metadata: {}
});
const inspection = (value: ActivityExecutionStateSummary): ActivityExecutionInspection => ({ ...value,
  executionSequence: 1, provenance: { parentActivityExecutionId: value.parentActivityExecutionId, iterationId: value.iterationId, metadata: {} },
  outcomeNames: [], valueSnapshots: [], incidents: [], bookmarks: []
});
const graph = { factsByNodeId: new Map(["root", "do", "body", "write"].map(node => [node, { authoredActivityId: node, executableNodeId: node }])) } as unknown as ExecutableActivityGraph;
const labelFor = (value: ActivityExecutionStateSummary) => value.authoredActivityId;
const tree = new Map<string, ActivityExecutionInspection>();
const options = (extra = {}) => ({ graph, includeSelf: false, labelFor, signal: new AbortController().signal, ...extra });

beforeEach(() => {
  vi.resetAllMocks(); tree.clear();
  for (const value of [summary(), { ...summary("body-4", "body", "do-1"), iterationId: "iteration-4" }, summary("do-1", "do", "root-1"), summary("root-1", "root", null)]) tree.set(value.activityExecutionId, inspection(value));
  api.inspect.mockImplementation(async (_context, _run, id) => { const value = tree.get(id); if (!value) throw new Error("Unavailable"); return value; });
  api.supported.mockResolvedValue(true);
  api.browse.mockImplementation(async (_context, _run, query) => ({ totalCount: 10, items: [{ execution: summary(query.anchorActivityExecutionId, query.executableNodeId), iterationPosition: 4 }] }));
});

it("resolves exact nested ancestry and reads an iteration position inside its exact parent", async () => {
  const result = await loadExecutionScope(context, "run", summary(), options());
  expect(result.scopes.map(item => [item.execution.activityExecutionId, item.label])).toEqual([
    ["root-1", "root"], ["do-1", "do"], ["body-4", "body · Iteration 4"]
  ]);
  expect(api.browse).toHaveBeenCalledWith(context, "run", { executableNodeId: "body", parentActivityExecutionId: "do-1", anchorActivityExecutionId: "body-4", limit: 1 }, expect.any(AbortSignal));
  expect(result.activities[0].activityExecutionId).toBe("write-4");
});

it("keeps retry attempts distinct from iteration numbering", async () => {
  tree.set("body-4", { ...tree.get("body-4")!, attempt: { attemptNumber: 2, firstAttemptActivityExecutionId: "body-first" } });
  const result = await loadExecutionScope(context, "run", summary(), options());
  expect(result.scopes.at(-1)?.label).toBe("body");
  expect(api.browse).not.toHaveBeenCalled();
});

it("does not cross from one parallel parent into another", async () => {
  tree.set("write-4", inspection(summary("write-4", "write", "branch-left")));
  tree.set("branch-left", inspection(summary("branch-left", "body", "root-1")));
  const result = await loadExecutionScope(context, "run", summary(), options());
  expect(result.scopes.map(item => item.execution.activityExecutionId)).toEqual(["root-1", "branch-left"]);
  expect(api.inspect.mock.calls.map(call => call[2])).not.toContain("branch-right");
});

it("rejects a foreign run and an identity-mismatched ancestry response", async () => {
  await expect(loadExecutionScope(context, "another-run", summary(), options())).rejects.toThrow("identity");
  expect(api.inspect).not.toHaveBeenCalled();
  tree.set("body-4", { ...tree.get("body-4")!, activityExecutionId: "body-10" });
  await expect(loadExecutionScope(context, "run", summary(), options())).rejects.toThrow("identity");
});

it("rejects cyclic recorded ancestry", async () => {
  tree.set("root-1", inspection(summary("root-1", "root", "body-4")));
  await expect(loadExecutionScope(context, "run", summary(), options())).rejects.toThrow("cyclic");
});

it("requires pinned boundary structure for an execution absent from the outer graph", async () => {
  const inner = summary("inner", "private-child", "body-4"); tree.set("inner", inspection(inner));
  await expect(loadExecutionScope(context, "run", inner, options())).rejects.toThrow("boundary structure");
  tree.set("body-4", { ...tree.get("body-4")!, boundary: { layoutAvailable: true } as ActivityExecutionInspection["boundary"] });
  api.layout.mockResolvedValue({ activityExecutionId: "body-4", workflowExecutionId: "run", nodes: [] });
  const result = await loadExecutionScope(context, "run", inner, options());
  expect(result.layout?.activityExecutionId).toBe("body-4");
  api.layout.mockResolvedValue({ activityExecutionId: "wrong", workflowExecutionId: "run", nodes: [] });
  await expect(loadExecutionScope(context, "run", inner, options())).rejects.toThrow("boundary identity");
});

it("does not load pinned boundary layout for executions already present in the outer graph", async () => {
  tree.set("write-4", { ...tree.get("write-4")!, boundary: { layoutAvailable: true } as ActivityExecutionInspection["boundary"] });
  tree.set("body-4", { ...tree.get("body-4")!, boundary: { layoutAvailable: true } as ActivityExecutionInspection["boundary"] });
  const result = await loadExecutionScope(context, "run", summary(), options());
  expect(result.layout).toBeNull();
  expect(api.layout).not.toHaveBeenCalled();
});

it("stops a late ancestry read after cancellation", async () => {
  let release!: (value: ActivityExecutionInspection) => void;
  api.inspect.mockImplementationOnce(() => new Promise(resolve => { release = resolve; }));
  const controller = new AbortController();
  const task = loadExecutionScope(context, "run", summary(), options({ signal: controller.signal }));
  controller.abort(); release(tree.get("write-4")!);
  await expect(task).rejects.toMatchObject({ name: "AbortError" });
  expect(api.inspect).toHaveBeenCalledTimes(1);
});

it("aligns execution scopes and ancestor lookups to the target node in the outer graph", () => {
  const rootExecutable: WorkflowExecutableNode = {
    executableNodeId: "compiled-root-seq",
    authoredActivityId: "root-seq",
    activityType: "Elsa.Sequence",
    activityTypeVersion: "1",
    structureKind: "elsa.sequence.structure",
    inputBindings: [],
    childSlots: [{
      name: "Sequence.Activities",
      activities: [
        { executableNodeId: "compiled-write-1", authoredActivityId: "write-1", activityType: "Elsa.WriteLine", activityTypeVersion: "1", inputBindings: [], childSlots: [] },
        {
          executableNodeId: "compiled-greeter",
          authoredActivityId: "greeter",
          activityType: "Custom.Greeter",
          activityTypeVersion: "1",
          inputBindings: [],
          childSlots: [{
            name: "activity-graph",
            activities: [{
              executableNodeId: "compiled-inner-seq",
              authoredActivityId: "inner-seq",
              activityType: "Elsa.Sequence",
              activityTypeVersion: "1",
              structureKind: "elsa.sequence.structure",
              inputBindings: [],
              childSlots: [{
                name: "Sequence.Activities",
                activities: [{ executableNodeId: "compiled-inner-write", authoredActivityId: "inner-write", activityType: "Elsa.WriteLine", activityTypeVersion: "1", inputBindings: [], childSlots: [] }]
              }]
            }]
          }]
        }
      ]
    }]
  };
  const customGraph = buildExecutableActivityGraph(rootExecutable, []);
  const scopes: ExecutionScopeEntry[] = [
    { execution: summary("seq-exec", "compiled-root-seq", null), label: "Sequence" },
    { execution: summary("greeter-exec", "compiled-greeter", "seq-exec"), label: "Greeter" }
  ];

  // Navigating back to the outer Sequence or clicking sibling Write Line trims Greeter out of the active scope.
  expect(trimExecutionScopesForTarget(scopes, customGraph.root, customGraph, [], "root-seq").map(item => item.execution.activityExecutionId)).toEqual(["seq-exec"]);
  expect(trimExecutionScopesForTarget(scopes, customGraph.root, customGraph, [], "write-1").map(item => item.execution.activityExecutionId)).toEqual(["seq-exec"]);
  // Staying on Greeter or inside its activity-graph keeps Greeter in scope.
  expect(trimExecutionScopesForTarget(scopes, customGraph.root, customGraph, [], "greeter").map(item => item.execution.activityExecutionId)).toEqual(["seq-exec", "greeter-exec"]);
  expect(trimExecutionScopesForTarget(scopes, customGraph.root, customGraph, [], "inner-seq").map(item => item.execution.activityExecutionId)).toEqual(["seq-exec", "greeter-exec"]);
  expect(trimExecutionScopesForTarget(scopes, customGraph.root, customGraph, [], "opaque-child").map(item => item.execution.activityExecutionId)).toEqual(["seq-exec", "greeter-exec"]);

  // Resolving ancestor ID for Greeter or its sibling uses the outer Sequence, not Greeter itself.
  expect(resolveExecutionScopeAncestorId(scopes, customGraph.root, customGraph, [], "greeter", undefined)).toBe("seq-exec");
  expect(resolveExecutionScopeAncestorId(scopes, customGraph.root, customGraph, [], "greeter", "greeter-exec")).toBe("seq-exec");
  expect(resolveExecutionScopeAncestorId(scopes, customGraph.root, customGraph, [], "write-1", undefined)).toBe("seq-exec");
  // Resolving ancestor ID for nodes inside Greeter or opaque boundary nodes stays scoped to Greeter.
  expect(resolveExecutionScopeAncestorId(scopes, customGraph.root, customGraph, [], "inner-seq", undefined)).toBe("greeter-exec");
  expect(resolveExecutionScopeAncestorId(scopes, customGraph.root, customGraph, [], "inner-write", undefined)).toBe("greeter-exec");
  expect(resolveExecutionScopeAncestorId(scopes, customGraph.root, customGraph, [], "opaque-child", undefined)).toBe("greeter-exec");
  expect(resolveExecutionScopeAncestorId(scopes, customGraph.root, customGraph, [], "root-seq", undefined)).toBeUndefined();

  expect(findMatchingExecutionScope(scopes, "compiled-greeter")).toEqual({ index: 1, entry: scopes[1] });
  expect(findMatchingExecutionScope(scopes, "compiled-write-1")).toBeUndefined();
});

let root: Root | undefined;
let container: HTMLDivElement | undefined;
let current: AttachedExecutionSelection;
let props: Parameters<typeof useAttachedExecutionSelection>[0];
function mount(update = {}) {
  props = { ...(props ?? { context, attachmentId: "test:artifact:snapshot", workflowExecutionId: "run", enabled: true, nodeId: "write" }), ...update };
  if (!container) { container = document.createElement("div"); document.body.append(container); root = createRoot(container); }
  // Keep the probe's component identity stable across renders.
  flushSync(() => root!.render(<SelectionProbe />));
}
function SelectionProbe() { current = useAttachedExecutionSelection(props); return null; }
afterEach(() => { if (root) flushSync(() => root!.unmount()); container?.remove(); root = undefined; container = undefined; props = undefined as unknown as typeof props; });

it("retains verified exact selection while the inspector changes tabs, and clears it on draft drift", async () => {
  mount(); await current.choose(summary(), graph, labelFor);
  mount(); expect(current.execution?.activityExecutionId).toBe("write-4");
  expect(current.scopes.at(-1)?.execution.activityExecutionId).toBe("body-4");
  mount({ enabled: false }); expect(current.execution).toBeNull(); expect(current.scopes).toEqual([]);
});

it("prevents an obsolete attachment response from restoring old evidence", async () => {
  mount(); let release!: (value: ActivityExecutionInspection) => void;
  api.inspect.mockImplementationOnce(() => new Promise(resolve => { release = resolve; }));
  const task = current.choose(summary(), graph, labelFor);
  await vi.waitFor(() => expect(api.inspect).toHaveBeenCalledTimes(1));
  mount({ attachmentId: "new-test" }); expect(current.execution).toBeNull();
  release(tree.get("write-4")!); await task;
  expect(current.execution).toBeNull(); expect(current.scopes).toEqual([]);
});

it("revokes selection on sign-out and does not reuse it after sign-in", async () => {
  mount(); await current.choose(summary(), graph, labelFor); mount();
  flushSync(() => window.dispatchEvent(new Event(authSessionEndedEvent)));
  expect(current.execution).toBeNull(); expect(current.scopes).toEqual([]);
  expect(await current.choose(summary(), graph, labelFor)).toBe(false);
  flushSync(() => window.dispatchEvent(new Event(authSessionStartedEvent)));
  expect(current.execution).toBeNull();
});

it("rejects an in-flight selection when authorization refreshes without a sign-out", async () => {
  mount(); let release!: (value: ActivityExecutionInspection) => void;
  api.inspect.mockImplementationOnce(() => new Promise(resolve => { release = resolve; }));
  const task = current.choose(summary(), graph, labelFor);
  await vi.waitFor(() => expect(api.inspect).toHaveBeenCalledTimes(1));
  flushSync(() => window.dispatchEvent(new Event(authSessionStartedEvent)));
  expect(current.execution).toBeNull();
  release(tree.get("write-4")!);
  expect(await task).toBe(false);
  mount(); expect(current.execution).toBeNull(); expect(current.scopes).toEqual([]);
});

it("rejects foreign-run selections and clears evidence across backend contexts", async () => {
  mount(); expect(await current.choose({ ...summary(), workflowExecutionId: "other" }, graph, labelFor)).toBe(false);
  await current.choose(summary(), graph, labelFor); mount();
  mount({ workflowExecutionId: "replacement-run" }); expect(current.execution).toBeNull(); expect(current.scopes).toEqual([]);
  mount({ context: {} as StudioEndpointContext }); expect(current.execution).toBeNull(); expect(current.scopes).toEqual([]);
});

it("binds an incident selection after its different canvas activity becomes selected", async () => {
  mount(); await current.choose(summary(), graph, labelFor); mount();
  const target = summary("body-4", "body", "do-1");
  flushSync(() => {
    current.queue(target, graph, labelFor, "body");
    props = { ...props, nodeId: "body" };
    root!.render(<SelectionProbe />);
  });
  await vi.waitFor(() => expect(current.execution?.activityExecutionId).toBe("body-4"));
  expect(current.execution?.activityExecutionId).not.toBe("write-4");
});

it("keeps an unavailable scope blocked until an explicit reset", async () => {
  mount(); await current.choose(summary(), graph, labelFor); mount();
  flushSync(() => current.unavailable());
  expect(current.execution).toBeNull(); expect(current.scopes).toEqual([]); expect(current.error).toContain("unavailable");
  flushSync(() => current.clear()); expect(current.error).toBe("");
});

it("keeps confirmed evidence and scope while the next occurrence loads, then commits together", async () => {
  mount(); await current.choose(summary(), graph, labelFor); mount();
  const previousScopes = current.scopes;
  const next = summary("write-5"); tree.set(next.activityExecutionId, inspection(next));
  let release!: (value: ActivityExecutionInspection) => void;
  api.inspect.mockImplementationOnce(() => new Promise(resolve => { release = resolve; }));
  const task = current.choose(next, graph, labelFor);
  await vi.waitFor(() => expect(current.loading).toBe(true));
  expect(current.execution?.activityExecutionId).toBe("write-4");
  expect(current.scopes).toBe(previousScopes);
  release(inspection(next)); await task; mount();
  expect(current.loading).toBe(false);
  expect(current.execution?.activityExecutionId).toBe("write-5");
});

it("retains the confirmed occurrence after a transient navigation failure and allows retry", async () => {
  mount(); await current.choose(summary(), graph, labelFor); mount();
  const next = summary("write-5"); tree.set(next.activityExecutionId, inspection(next));
  api.inspect.mockRejectedValueOnce(new Error("Connection interrupted"));
  expect(await current.choose(next, graph, labelFor)).toBe(false); mount();
  expect(current.execution?.activityExecutionId).toBe("write-4");
  expect(current.error).toContain("Connection interrupted");
  expect(current.canRetry).toBe(true);
  expect(await current.retry()).toBe(true); mount();
  expect(current.execution?.activityExecutionId).toBe("write-5");
  expect(current.error).toBe("");
});

it.each([401, 403, 404])("clears retained evidence when navigation returns %s", async status => {
  mount(); await current.choose(summary(), graph, labelFor); mount();
  api.inspect.mockRejectedValueOnce({ status });
  await current.choose(summary("write-5"), graph, labelFor); mount();
  expect(current.execution).toBeNull(); expect(current.scopes).toEqual([]);
  expect(current.canRetry).toBe(false);
});

it("does not let a late occurrence response overwrite a newer navigation", async () => {
  mount(); await current.choose(summary(), graph, labelFor); mount();
  const slow = summary("write-5"), newest = summary("write-6");
  tree.set(newest.activityExecutionId, inspection(newest));
  let release!: (value: ActivityExecutionInspection) => void;
  api.inspect.mockImplementationOnce(() => new Promise(resolve => { release = resolve; }));
  const oldTask = current.choose(slow, graph, labelFor);
  await vi.waitFor(() => expect(release).toBeTypeOf("function"));
  expect(await current.choose(newest, graph, labelFor)).toBe(true); mount();
  release(inspection(slow)); expect(await oldTask).toBe(false); mount();
  expect(current.execution?.activityExecutionId).toBe("write-6");
  expect(current.prepared?.inspection?.activityExecutionId).toBe("write-6");
});

it("waits for the destination's visible captured values and never prefetches sensitive values", async () => {
  mount(); await current.choose(summary(), graph, labelFor); mount();
  const next = summary("write-5");
  const captured = { name: "Value", inputKey: "Value", evidenceId: "value-5", subject: "ActivityInput" as const,
    captureMode: "Payload", captureState: "payloadCaptured", accessState: "resolutionAvailable", isSensitive: false,
    capturedAt: "2026-11-02T09:00:00Z", captureReason: "Diagnostic policy", metadata: {} };
  tree.set(next.activityExecutionId, { ...inspection(next), valueSnapshots: [captured, { ...captured, name: "Secret", inputKey: "Secret", evidenceId: "secret-5", isSensitive: true }] });
  let release!: (value: { payload: string }) => void;
  api.payload.mockImplementation(() => new Promise(resolve => { release = resolve; }));
  const task = current.choose(next, graph, labelFor);
  await vi.waitFor(() => expect(release).toBeTypeOf("function"));
  mount(); expect(current.execution?.activityExecutionId).toBe("write-4");
  expect(current.loading).toBe(true);
  expect(api.payload).toHaveBeenCalledTimes(1);
  expect(api.payload).toHaveBeenCalledWith(context, "run", "write-5", "value-5", "Payload", expect.any(AbortSignal));
  release({ payload: "Current: 5" }); await task; mount();
  expect(current.execution?.activityExecutionId).toBe("write-5");
  expect([...current.prepared!.values.values()]).toEqual([{ status: "ready", payload: "Current: 5" }]);
});

it("stages a nested scope's selected child and overlays before committing its breadcrumb", async () => {
  const nextBody = { ...summary("body-5", "body", "do-1"), iterationId: "iteration-5" };
  const nextWrite = summary("write-5", "write", "body-5");
  tree.set(nextBody.activityExecutionId, inspection(nextBody)); tree.set(nextWrite.activityExecutionId, inspection(nextWrite));
  api.browse.mockImplementation(async (_context, _run, query) => query.executableNodeId === "write"
    ? { totalCount: 1, items: [{ execution: query.ancestorActivityExecutionId === "body-5" ? nextWrite : summary(), position: 1 }] }
    : { totalCount: 10, items: [{ execution: nextBody, iterationPosition: 5, position: 5 }] });
  mount({ canvasOwnerId: "body", visibleNodeIds: ["write"] });
  await current.choose(summary(), graph, labelFor); mount();
  const previous = current.prepared;
  let release!: (value: ActivityExecutionInspection) => void;
  api.inspect.mockImplementation(async (_context, _run, id) => id === "write-5"
    ? new Promise(resolve => { release = resolve; }) : tree.get(id)!);
  const task = current.choose(nextBody, graph, labelFor, true);
  await vi.waitFor(() => expect(release).toBeTypeOf("function")); mount();
  expect(current.scopes.at(-1)?.execution.activityExecutionId).toBe("body-4");
  expect(current.prepared).toBe(previous);
  release(inspection(nextWrite)); await task; mount();
  expect(current.scopes.at(-1)?.execution.activityExecutionId).toBe("body-5");
  expect(current.prepared?.inspection?.activityExecutionId).toBe("write-5");
  expect(current.prepared?.canvas?.ancestorId).toBe("body-5");
  expect(current.prepared?.canvas?.evidence.activities[0]?.activityExecutionId).toBe("write-5");
});

it.each(["password", "declaration", "authored", "compiled"])("does not prefetch values protected by %s sensitivity", async sensitivity => {
  const next = summary("write-5");
  tree.set(next.activityExecutionId, { ...inspection(next), valueSnapshots: [{ name: "Token", inputKey: "token", evidenceId: "secret",
    subject: "ActivityInput", captureMode: "Payload", captureState: "payloadCaptured", accessState: "resolutionAvailable", isSensitive: false,
    capturedAt: "2026-11-02T09:00:00Z", captureReason: "Diagnostic policy", metadata: {} }] });
  const protectedGraph = { ...graph, factsByNodeId: new Map(graph.factsByNodeId) };
  protectedGraph.factsByNodeId.set("write", { ...graph.factsByNodeId.get("write")!,
    authoredInputs: [{ executableNodeId: "write", inputKey: "token", expressionType: "Literal", value: "PRIVATE", isSensitive: sensitivity === "authored" }],
    inputBindings: [{ inputKey: "token", inputName: "Token", source: "Literal", isSensitive: sensitivity === "compiled" }] });
  mount({ activityCatalog: [{ activityTypeKey: "Test.Activity", inputs: [{ referenceKey: "token", name: "Token", typeName: "System.String",
    uiHint: sensitivity === "password" ? "password" : undefined, isSensitive: sensitivity === "declaration" }] } as ActivityCatalogItem] });
  expect(await current.choose(next, protectedGraph, labelFor)).toBe(true); mount();
  expect(api.payload).not.toHaveBeenCalled();
  expect(current.prepared?.values.size).toBe(0);
});

it("commits valid run data when an individual captured value is unavailable", async () => {
  const next = summary("write-5");
  tree.set(next.activityExecutionId, { ...inspection(next), outcomeNames: ["Done"], valueSnapshots: [{ name: "Value", inputKey: "Value", evidenceId: "unavailable",
    subject: "ActivityInput", captureMode: "Payload", captureState: "payloadCaptured", accessState: "resolutionAvailable", isSensitive: false,
    capturedAt: "2026-11-02T09:00:00Z", captureReason: "Diagnostic policy", metadata: {} }] });
  api.payload.mockRejectedValue(Object.assign(new Error("Captured payload is unavailable"), { status: 409 }));
  mount(); expect(await current.choose(next, graph, labelFor)).toBe(true); mount();
  expect(current.execution?.activityExecutionId).toBe("write-5");
  expect(current.prepared?.inspection?.outcomeNames).toEqual(["Done"]);
  expect([...current.prepared!.values.values()]).toEqual([{ status: "failed", error: "Captured payload is unavailable" }]);
  expect(current.error).toBe("");
});

it.each(["incidents", "bookmarks"] as const)("keeps exact attached selection when %s are unavailable in selected and ancestor responses", async collection => {
  for (const value of tree.values()) Reflect.deleteProperty(value, collection);
  mount();
  expect(await current.choose(summary(), graph, labelFor)).toBe(true);
  mount();
  expect(current.execution?.activityExecutionId).toBe("write-4");
  expect(current.scopes.map(item => item.execution.activityExecutionId)).toEqual(["root-1", "do-1", "body-4"]);
  const count = collection === "incidents" ? "incidentCount" : "bookmarkCount";
  const ids = collection === "incidents" ? "incidentIds" : "bookmarkIds";
  expect(current.scopes.map(item => item.execution[count])).toEqual([null, null, null]);
  expect(current.scopes.every(item => item.execution[ids] === undefined)).toBe(true);
  expect(current.error).toBe("");
});

it("prepares Journal execution identity without reading hidden captured-value payloads", async () => {
  const selected = summary();
  const captured = { name: "Result", evidenceId: "journal-output", subject: "ActivityOutput" as const,
    captureMode: "Payload", captureState: "payloadCaptured", accessState: "resolutionAvailable", isSensitive: false,
    capturedAt: "2026-11-02T09:00:00Z", captureReason: "Diagnostic policy", metadata: {} };
  tree.set(selected.activityExecutionId, { ...inspection(selected), valueSnapshots: [captured] });
  const scope = await loadExecutionScope(context, "run", selected, options());
  const prepared = await prepareAttachedExecution(context, "run", selected, scope, graph, "write",
    new AbortController().signal, undefined, undefined, [], false);
  expect(prepared.inspection?.activityExecutionId).toBe(selected.activityExecutionId);
  expect(prepared.inspection?.valueSnapshots).toEqual([captured]);
  expect(prepared.values.size).toBe(0); expect(api.payload).not.toHaveBeenCalled();
});

it("resolves known outer-graph execution scopes synchronously and falls back when async metadata is needed", () => {
  const rootExec = summary("root-1", "root", null);
  const doExec = summary("do-1", "do", "root-1");
  const bodyExec = summary("body-1", "body", "do-1");
  const writeA = summary("write-a", "write", "body-1");
  const writeB = summary("write-b", "write", "body-1");
  const known = [rootExec, doExec, bodyExec, writeA, writeB];

  const resolvedFromKnown = resolveKnownExecutionScope("run", writeA, {
    graph,
    includeSelf: false,
    currentScopes: [],
    knownActivities: known,
    labelFor
  });
  expect(resolvedFromKnown?.map(item => [item.execution.activityExecutionId, item.label])).toEqual([
    ["root-1", "root"], ["do-1", "do"], ["body-1", "body"]
  ]);

  // Sibling in the same active scope preserves existing scope chain (including iteration labels).
  const iterScopes: ExecutionScopeEntry[] = [
    { execution: rootExec, label: "root" },
    { execution: doExec, label: "do" },
    { execution: { ...bodyExec, iterationId: "iter-1" }, label: "body · Iteration 1" }
  ];
  const siblingScopes = resolveKnownExecutionScope("run", writeB, {
    graph,
    includeSelf: false,
    currentScopes: iterScopes,
    knownActivities: known,
    labelFor
  });
  expect(siblingScopes).toBeTruthy();
  expect(sameExecutionScopes(iterScopes, siblingScopes!)).toBe(true);

  // Clicking an ancestor crumb or root resolves synchronously.
  expect(resolveKnownExecutionScope("run", rootExec, {
    graph, includeSelf: false, currentScopes: iterScopes, knownActivities: known, labelFor
  })).toEqual([]);
  expect(resolveKnownExecutionScope("run", doExec, {
    graph, includeSelf: true, currentScopes: iterScopes, knownActivities: known, labelFor
  })?.map(item => item.execution.activityExecutionId)).toEqual(["root-1", "do-1"]);

  // Falls back to async load when ancestry is unknown, unlabelled iteration, or outside the outer graph.
  const unknownParent = { ...writeA, parentActivityExecutionId: undefined };
  expect(resolveKnownExecutionScope("run", unknownParent, {
    graph, includeSelf: false, currentScopes: [], knownActivities: known, labelFor
  })).toBeNull();
  expect(resolveKnownExecutionScope("run", writeA, {
    graph, includeSelf: false, currentScopes: [], knownActivities: [rootExec, doExec, { ...bodyExec, iterationId: "iter-1" }], labelFor
  })).toBeNull();
  expect(resolveKnownExecutionScope("run", summary("private-1", "private-child", "body-1"), {
    graph, includeSelf: false, currentScopes: iterScopes, knownActivities: known, labelFor
  })).toBeNull();

  // Scope membership check validates run, node, and ancestor ancestry without guessing unknown parents.
  expect(isKnownExecutionInScope("run", "write", writeA, undefined, known)).toBe(true);
  expect(isKnownExecutionInScope("run", "write", writeA, "body-1", known)).toBe(true);
  expect(isKnownExecutionInScope("run", "write", writeA, "root-1", known)).toBe(true);
  expect(isKnownExecutionInScope("run", "write", writeA, "other-scope", known)).toBe(false);
  expect(isKnownExecutionInScope("run", "write", unknownParent, "body-1", known)).toBe(false);
  expect(isKnownExecutionInScope("other-run", "write", writeA, undefined, known)).toBe(false);
  expect(isKnownExecutionInScope("run", "other-node", writeA, undefined, known)).toBe(false);
});
