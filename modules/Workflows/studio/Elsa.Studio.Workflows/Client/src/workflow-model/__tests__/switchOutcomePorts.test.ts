import { describe, expect, it } from "vitest";
import { createActivityNode, getActivitySourcePorts, hasSwitchCaseOutgoingConnections, updateActivity, flowchartEdges } from "../workflowAdapter";
import { bpmnActivity, collectionActivity, flowchartActivity, flowchartNode, leafNode } from "../../__tests__/fixtures";
import { reconcileSwitchOutcomeConnections } from "../switchOutcomePorts";
import type { ActivityNode } from "../workflowTypes";

function subject(labels = ["Approved", "Rejected"]) {
  const node = createActivityNode(collectionActivity("switch"), "switch");
  node.structure!.payload.cases = labels.map((match, i) => ({ match, activity: null,
    caseId: `case-${i}`, condition: { value: { expressionType: "Literal", value: true } } }));
  return node;
}
function graph(node: ActivityNode, port = "Approved") {
  const root = flowchartNode("root", [node, leafNode("target")]);
  root.structure!.payload.connections = [
    { id: "case-wire", source: { nodeId: "switch", port, future: true }, target: { nodeId: "target" }, vertices: [{ x: 1, y: 2 }], extra: "keep" },
    { id: "default-wire", source: { nodeId: "switch", port: "Default" }, target: { nodeId: "target" } }
  ];
  root.structure!.payload.connectionMetadata = { "case-wire": { configuration: { keep: "yes" } }, "default-wire": { label: "fallback" } };
  return root;
}
function change(root: ActivityNode, cases: unknown[]) {
  return updateActivity(root, "switch", node => ({ ...node,
    structure: { ...node.structure!, payload: { ...node.structure!.payload, cases } } }), [flowchartActivity, collectionActivity("switch")]);
}
function items(node: ActivityNode) { return node.structure!.payload.cases as Record<string, unknown>[]; }
function wires(root: ActivityNode) { return root.structure!.payload.connections as { id: string; source: { nodeId: string; port: string }; target: { nodeId: string } }[]; }

describe("structured Switch outcome ports", () => {
  it("projects human-readable case ports", () => {
    expect(getActivitySourcePorts(subject()).map(port => port.displayName)).toEqual(["Approved", "Rejected", "Default", "Break"]);
  });
  it("uses the runtime's normalization and shares reserved outcomes", () => {
    expect(getActivitySourcePorts(subject([" Approved ", "Approved", "", " ", "Done", "Default", "Break"]))).toEqual([
      { name: "Approved", displayName: "Approved" }, { name: "Done", displayName: "Done" },
      { name: "Default", displayName: "Default" }, { name: "Break", displayName: "Break" }
    ]);
  });
  it("renames a connected case by stable identity in one immutable update", () => {
    const node = subject(), root = graph(node);
    const next = change(root, items(node).map((item, i) => i === 0 ? { ...item, match: "Accepted" } : item));
    expect(wires(next)[0]).toEqual({ ...((root.structure!.payload.connections as unknown[])[0] as object),
      source: { nodeId: "switch", port: "Accepted", future: true } });
    expect(next.structure!.payload.connectionMetadata).toEqual(root.structure!.payload.connectionMetadata);
    expect(wires(root)[0].source.port).toBe("Approved");
    expect(flowchartEdges(next)[0].label).toBe("Accepted");
  });
  it("keeps wires through reordering and removes only a deleted case's connections", () => {
    const node = subject(), root = graph(node);
    expect(wires(change(root, [...items(node)].reverse()))).toEqual(wires(root));
    const removed = change(root, items(node).slice(1));
    expect(wires(removed).map(wire => wire.id)).toEqual(["default-wire"]);
    expect(removed.structure!.payload.connectionMetadata).toEqual({ "default-wire": { label: "fallback" } });
  });
  it("does not retarget a deleted case to the case that reuses its old label", () => {
    const node = subject(), root = graph(node);
    const next = change(root, [{ ...items(node)[1], match: "Approved" }]);
    expect(wires(next).map(wire => wire.id)).toEqual(["default-wire"]);
  });
  it("preserves both destinations when a shared runtime outcome splits after renaming", () => {
    const node = subject(["Default"]), root = graph(node, "Default");
    const next = change(root, [{ ...items(node)[0], match: "Approved" }]);
    expect(wires(next).map(wire => wire.source.port).sort()).toEqual(["Approved", "Approved", "Default", "Default"]);
    expect(wires(next).filter(wire => wire.source.port === "Default").map(wire => wire.id)).toEqual(["case-wire", "default-wire"]);
    expect(wires(next).every(wire => wire.target.nodeId === "target")).toBe(true);
    expect(new Set(wires(next).map(wire => wire.id)).size).toBe(4);
  });
  it("keeps invalid or unsupported documents diagnosable without pruning wires", () => {
    const node = subject(), root = graph(node);
    expect(wires(change(root, [{ match: "other", activity: null }]))).toEqual(wires(root));
    node.structure!.schemaVersion = "future";
    expect(getActivitySourcePorts(node)).toEqual([{ name: "Done", displayName: "Done" }]);
  });
  it("moves a wire to Done when its label becomes blank, and warns before removing that case", () => {
    const node = subject(), root = graph(node);
    const next = change(root, items(node).map((item, i) => i === 0 ? { ...item, match: " " } : item));
    expect(wires(next).map(wire => [wire.id, wire.source.port])).toEqual([["case-wire", "Done"], ["default-wire", "Default"]]);
    const blank = subject([" "]);
    expect(getActivitySourcePorts(blank).map(port => port.name)).toEqual(["Done", "Default", "Break"]);
    expect(hasSwitchCaseOutgoingConnections(graph(blank, "Done"), blank, 0)).toBe(true);
  });
  it("keeps the wires of a blank case and a Done case that share a port", () => {
    const node = subject(["", "Done"]), root = graph(node, "Done");
    expect(getActivitySourcePorts(node).map(port => port.name)).toEqual(["Done", "Default", "Break"]);
    expect(hasSwitchCaseOutgoingConnections(root, node, 0)).toBe(false);
    expect(wires(change(root, items(node).slice(1)))).toEqual(wires(root));
    const renamed = change(root, items(node).map((item, i) => i === 0 ? { ...item, match: "Approved" } : item));
    expect(wires(renamed).map(wire => wire.source.port).sort()).toEqual(["Approved", "Default", "Done"]);
  });
  it.each([["missing", {}], ["null", { port: null }], ["blank", { port: " " }]])("treats a wire with a %s port as Done", (_, port) => {
    const blank = subject([""]), root = graph(blank);
    wires(root)[0].source = { nodeId: "switch", ...port } as { nodeId: string; port: string };
    expect(flowchartEdges(root)[0].sourceHandle).toBe("Done");
    const renamed = change(root, items(blank).map(item => ({ ...item, match: "Approved" })));
    expect(wires(renamed).map(wire => [wire.id, wire.source.port])).toEqual([["case-wire", "Approved"], ["default-wire", "Default"]]);
    expect(hasSwitchCaseOutgoingConnections(root, blank, 0)).toBe(true);
    expect(wires(change(root, [])).map(wire => wire.id)).toEqual(["default-wire"]);
  });
  it("leaves a BPMN flow without a condition alone when a blank case is renamed", () => {
    const blank = subject([""]), next = subject(["Accepted"]);
    const scope = createActivityNode(bpmnActivity, "process");
    scope.structure!.payload = { elements: [{ elementId: "task", childNodeId: "switch" }],
      sequenceFlows: [{ flowId: "any", sourceRef: "task", targetRef: "end", conditionOutcome: " " }] };
    expect(reconcileSwitchOutcomeConnections(scope, [blank], [next])).toBe(scope);
    expect(hasSwitchCaseOutgoingConnections(scope, blank, 0)).toBe(false);
  });
  it("warns before removing connected outcomes, while retaining shared Default wires", () => {
    const node = subject(), root = graph(node);
    expect(hasSwitchCaseOutgoingConnections(root, node, 0)).toBe(true);
    expect(hasSwitchCaseOutgoingConnections(root, node, 1)).toBe(false);
    const shared = subject(["Default"]);
    expect(hasSwitchCaseOutgoingConnections(graph(shared, "Default"), shared, 0)).toBe(false);
  });
  it("reconciles existing explicit BPMN outcome conditions without changing native default flows", () => {
    const node = subject(), next = { ...node, structure: { ...node.structure!, payload: { ...node.structure!.payload,
      cases: items(node).map((item, i) => i === 0 ? { ...item, match: "Accepted" } : item) } } };
    const scope = createActivityNode(bpmnActivity, "process");
    scope.structure!.payload = { elements: [{ elementId: "task", childNodeId: "switch", defaultFlowId: "fallback-by-id" }], sequenceFlows: [
      { flowId: "selected", sourceRef: "task", targetRef: "end", conditionOutcome: "Approved", extra: "keep" },
      { flowId: "fallback", sourceRef: "task", targetRef: "end", conditionOutcome: "Approved", isDefault: true },
      { flowId: "fallback-by-id", sourceRef: "task", targetRef: "end", conditionOutcome: "Approved" }
    ] };
    const result = reconcileSwitchOutcomeConnections(scope, [node], [next]);
    expect(result.structure!.payload.sequenceFlows).toEqual([
      { flowId: "selected", sourceRef: "task", targetRef: "end", conditionOutcome: "Accepted", extra: "keep" },
      { flowId: "fallback", sourceRef: "task", targetRef: "end", conditionOutcome: "Approved", isDefault: true },
      { flowId: "fallback-by-id", sourceRef: "task", targetRef: "end", conditionOutcome: "Approved" }
    ]);
  });
  it("keeps the original wires when condition IDs are invalid or duplicated", () => {
    const node = subject(), root = graph(node);
    expect(wires(change(root, items(node).map(item => ({ ...item, caseId: "duplicate" }))))).toEqual(wires(root));
  });
  it("keeps readable ports in read-only canvas snapshots without mutating the node", () => {
    const node = subject(), before = structuredClone(node);
    expect(getActivitySourcePorts(node)).toHaveLength(4);
    expect(node).toEqual(before);
  });
});
