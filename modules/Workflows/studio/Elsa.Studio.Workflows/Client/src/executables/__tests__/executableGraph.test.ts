import { describe, expect, it, vi } from "vitest";
import { buildExecutableActivityGraph, findExecutableNodeFacts, ghostNodeLabel, isGhostFact } from "../executableGraph";
import { buildExecutableInspectorCanvas } from "../WorkflowExecutableInspector";
import { getActivitySourcePorts, getChildSlots, planSlotNavigation, findNodeScopePath, resolveScope, type ScopeFrame } from "../../workflow-model/workflowAdapter";
import type { ActivityNode, WorkflowDefinitionVersionDetails, WorkflowExecutableNode, WorkflowInstanceDetails } from "../../workflow-model/workflowTypes";
import { bpmnActivity, collectionActivity, ifActivity, flowchartActivity, forEachActivity, sequenceActivity, setVariableActivity, setOutputActivity, writeLine } from "../../__tests__/fixtures";
import { buildBpmnCanvas } from "../../bpmn/bpmnAdapter";
import { buildInstanceCanvas } from "../../runs/WorkflowInstances";
import { expectExecutableSlotsNavigable } from "./executableStructureConformance";

// The Executable Inspector adapts the Execution Material wire tree (executable nodes + named child
// slots and compact topology) back into the authored ActivityNode shape so buildCanvas/resolveScope
// can render it. These tests pin the adaptation: facet-based slot mapping, generic fallback, ghost
// nodes for catalog misses, and Layout Sidecar geometry with auto-layout fallback.

const catalog = [flowchartActivity, sequenceActivity, forEachActivity, bpmnActivity, writeLine];

function executableNode(overrides: Partial<WorkflowExecutableNode> = {}): WorkflowExecutableNode {
  return {
    executableNodeId: "exec-1",
    authoredActivityId: "write-line-1",
    activityType: writeLine.activityTypeKey,
    activityTypeVersion: "1.0.0",
    structureKind: null,
    inputBindings: [],
    childSlots: [],
    ...overrides
  };
}

it("keeps every pinned runtime outcome, including unconnected task actions, when the catalog changes or is missing", () => {
  const outcomes = ["Approve", "Reject", "Request More Info", "Unmatched"];
  const root = executableNode({ outcomes });
  for (const available of [catalog, []]) {
    const graph = buildExecutableActivityGraph(root, available);
    expect(getActivitySourcePorts(graph.root, available[0]).map(port => port.name)).toEqual(outcomes);
  }
});

it("honors an explicitly empty pinned outcome contract while retaining older-host fallback", () => {
  for (const available of [catalog, []]) {
    const empty = buildExecutableActivityGraph(executableNode({ outcomes: [] }), available);
    expect(getActivitySourcePorts(empty.root, available[0])).toEqual([]);
    for (const outcomes of [null, undefined]) {
      const legacy = buildExecutableActivityGraph(executableNode({ outcomes }), available);
      expect(getActivitySourcePorts(legacy.root, available[0]).map(port => port.name)).toEqual(["Done"]);
    }
  }
});

function sequenceRoot(children: WorkflowExecutableNode[]): WorkflowExecutableNode {
  return executableNode({
    executableNodeId: "exec-root",
    authoredActivityId: "root",
    activityType: sequenceActivity.activityTypeKey,
    structureKind: "elsa.sequence.structure",
    childSlots: [{ name: "Sequence.Activities", activities: children }]
  });
}

function flowchartRoot(children: WorkflowExecutableNode[]): WorkflowExecutableNode {
  return executableNode({
    executableNodeId: "exec-root",
    authoredActivityId: "root",
    activityType: flowchartActivity.activityTypeKey,
    structureKind: "elsa.flowchart.structure",
    childSlots: [{ name: "Flowchart.Activities", activities: children }]
  });
}

function bpmnRoot(children: WorkflowExecutableNode[]): WorkflowExecutableNode {
  return executableNode({
    executableNodeId: "exec-bpmn",
    authoredActivityId: "bpmn-root",
    activityType: bpmnActivity.activityTypeKey,
    structureKind: "elsa.bpmn.structure",
    childSlots: children.length ? [{ name: "Bpmn.Activities", activities: children }] : [],
    bpmnStructure: {
      elements: [
        { elementId: "start", elementType: "startEvent" },
        ...children.map((child, index) => ({ elementId: `task-${index}`, elementType: "task", childNodeId: child.executableNodeId })),
        { elementId: "end", elementType: "endEvent" }
      ],
      sequenceFlows: [{ flowId: "flow", sourceRef: "start", targetRef: children.length ? "task-0" : "end", conditionOutcome: "Done" }]
    }
  });
}

describe("buildExecutableActivityGraph", () => {
  it.each([
    [setVariableActivity, "set", "Set Variable"],
    [setOutputActivity, "setoutput", "Set Output"],
    [{ ...setOutputActivity, activityVersionId: "elsa.intrinsic.set-correlation-id@1", intrinsic: { kind: "SetCorrelationId", valueInputKey: "value" }, displayName: "Set Correlation Id" }, "setcorrelationid", "Set Correlation Id"],
    [{ ...setOutputActivity, activityVersionId: "elsa.intrinsic.set-instance-name@1", intrinsic: { kind: "SetInstanceName", valueInputKey: "value" }, displayName: "Set Instance Name" }, "setinstancename", "Set Instance Name"],
    [{ ...setOutputActivity, activityVersionId: "elsa.intrinsic.finish@1", intrinsic: { kind: "Finish", valueInputKey: "outcome" }, displayName: "Finish" }, "finish", "Finish"]
  ] as const)("resolves intrinsic catalog metadata for %s", (descriptor, kind, label) => {
    const intrinsic = executableNode({ activityType: `elsa.intrinsic.${kind}` });
    const activities = [sequenceActivity, descriptor];
    const graph = buildExecutableActivityGraph(sequenceRoot([intrinsic]), activities);
    const canvas = buildExecutableInspectorCanvas(graph, activities, [], [], () => {});

    expect(graph.factsByNodeId.get(intrinsic.authoredActivityId)?.available).toBe(true);
    expect(canvas.nodes.find(node => node.id === intrinsic.authoredActivityId)?.data).toMatchObject({ label });
    expect(canvas.nodes.find(node => node.id === intrinsic.authoredActivityId)?.data.ghost).not.toBe(true);
  });

  it("uses a friendly intrinsic label when the historical catalog entry is absent", () => {
    const intrinsic = executableNode({ activityType: "elsa.intrinsic.set" });
    const graph = buildExecutableActivityGraph(sequenceRoot([intrinsic]), [sequenceActivity], [], [], null,
      [{ executableNodeId: intrinsic.executableNodeId, description: "Updates the counter" }]);
    const canvas = buildExecutableInspectorCanvas(graph, [sequenceActivity], [], [], () => {});

    expect(canvas.nodes.find(node => node.id === intrinsic.authoredActivityId)?.data).toMatchObject({ label: "Set Variable", ghost: true });
    expect(ghostNodeLabel("elsa.intrinsic.setoutput")).toBe("Set Output");
  });

  it("labels historical intrinsic BPMN bindings through the adapted presentation", () => {
    const intrinsic = executableNode({ activityType: "elsa.intrinsic.set" });
    const graph = buildExecutableActivityGraph(bpmnRoot([intrinsic]), [bpmnActivity], [], [], null,
      [{ executableNodeId: intrinsic.executableNodeId, description: "Updates the counter" }]);
    const scope = resolveScope(graph.root, [], [bpmnActivity])!;
    const canvas = buildBpmnCanvas(scope, [bpmnActivity], [], graph.activityPresentation);

    expect(canvas.nodes.find(node => node.id === "task-0")?.data.boundActivity?.label).toBe("Set Variable");
  });

  it("rebuilds pinned BPMN topology and maps its bindings to exact graph identities", () => {
    const graph = buildExecutableActivityGraph(bpmnRoot([
      executableNode({ executableNodeId: "exec-1", authoredActivityId: "shared" }),
      executableNode({ executableNodeId: "exec-2", authoredActivityId: "shared" })
    ]), catalog);
    const canvas = buildBpmnCanvas(resolveScope(graph.root, [], catalog)!, catalog, []);

    expect(canvas.nodes.map(node => node.id)).toEqual(["start", "task-0", "task-1", "end"]);
    expect(canvas.nodes.find(node => node.id === "task-0")?.data.boundActivity?.nodeId).toBe("exec-1");
    expect(canvas.nodes.find(node => node.id === "task-1")?.data.boundActivity?.nodeId).toBe("exec-2");
    expect(canvas.edges).toMatchObject([{ id: "flow", source: "start", target: "task-0", label: "Done" }]);
  });

  it("does not guess a BPMN binding from an unrecognized executable identity", () => {
    const wire = bpmnRoot([executableNode()]);
    wire.bpmnStructure!.elements[1]!.childNodeId = "write-line-1";
    const graph = buildExecutableActivityGraph(wire, catalog);
    const canvas = buildBpmnCanvas(resolveScope(graph.root, [], catalog)!, catalog, []);
    expect(canvas.nodes.find(node => node.id === "task-0")?.data.boundActivity).toBeUndefined();
  });

  it("preserves BPMN event topology without any child activities", () => {
    const graph = buildExecutableActivityGraph(bpmnRoot([]), catalog);
    const canvas = buildBpmnCanvas(resolveScope(graph.root, [], catalog)!, catalog, []);

    expect(canvas.nodes.map(node => node.id)).toEqual(["start", "end"]);
    expect(canvas.edges).toMatchObject([{ source: "start", target: "end" }]);
  });

  it("copies only compact BPMN wire fields and excludes malformed entries", () => {
    const projected = {
      elements: [
        { elementId: "task", elementType: "task", childNodeId: "exec-1", name: "Pinned task", properties: { secret: "must not cross" } },
        { elementId: "", elementType: "task" }
      ],
      sequenceFlows: [
        { flowId: "flow", sourceRef: "task", targetRef: "task", name: "Pinned flow", isDefault: true, vertices: [{ x: 123, y: 456 }] },
        { flowId: "bad", sourceRef: "", targetRef: "task" }
      ]
    };
    const graph = buildExecutableActivityGraph({ ...bpmnRoot([executableNode()]), bpmnStructure: projected }, catalog);

    expect(graph.root.structure?.payload.elements).toEqual([
      { elementId: "task", elementType: "task", childNodeId: "write-line-1", name: "Pinned task" }
    ]);
    expect(graph.root.structure?.payload.sequenceFlows).toEqual([
      { flowId: "flow", sourceRef: "task", targetRef: "task", name: "Pinned flow", isDefault: true }
    ]);
  });
  it("maps facet slots onto an authored-style structure and resolves catalog activities", () => {
    const root = sequenceRoot([
      executableNode({ inputBindings: [{ inputName: "Text", source: "Literal", summary: "\"Hello\"" }] }),
      executableNode({
        executableNodeId: "exec-2",
        authoredActivityId: "for-each-1",
        activityType: forEachActivity.activityTypeKey,
        structureKind: "elsa.foreach.structure",
        childSlots: [{
          name: "ForEach.Body",
          activities: [executableNode({ executableNodeId: "exec-3", authoredActivityId: "write-line-2" })]
        }]
      })
    ]);

    const graph = buildExecutableActivityGraph(root, catalog);

    expect(graph.root.nodeId).toBe("root");
    expect(graph.root.activityVersionId).toBe(sequenceActivity.activityVersionId);
    expect(graph.root.structure?.kind).toBe("elsa.sequence.structure");
    const children = graph.root.structure?.payload.activities as ActivityNode[];
    expect(children.map(child => child.nodeId)).toEqual(["write-line-1", "for-each-1"]);

    // The single-cardinality facet slot maps to a single child, not an array, so getChildSlots
    // resolves it through the facet exactly like an authored ForEach.
    const forEach = children[1];
    expect(forEach.structure?.kind).toBe("elsa.foreach.structure");
    expect((forEach.structure?.payload.body as ActivityNode).nodeId).toBe("write-line-2");
    const bodySlot = getChildSlots(forEach, catalog)[0];
    expect(bodySlot.cardinality).toBe("single");
    expect(bodySlot.activities.map(activity => activity.nodeId)).toEqual(["write-line-2"]);

    expect(graph.factsByNodeId.get("write-line-1")).toMatchObject({
      executableNodeId: "exec-1",
      available: true,
      inputBindings: [{ inputName: "Text", source: "Literal", summary: "\"Hello\"" }]
    });
  });

  it("keeps Parallel branches navigable in the run and executable canvases, including nested BPMN", () => {
    const parallel = collectionActivity("parallel");
    const activities = [...catalog, parallel];
    const branchName = "Branch [2]. nested";
    const wire = sequenceRoot([executableNode({
      executableNodeId: "exec-parallel", authoredActivityId: "parallel", activityType: parallel.activityTypeKey,
      structureKind: "elsa.parallel.structure",
      childSlots: [
        { name: "Parallel.Branch[Branch 1]", activities: [executableNode()] },
        { name: `Parallel.Branch[${branchName}]`, activities: [bpmnRoot([
          executableNode({ executableNodeId: "exec-nested", authoredActivityId: "nested-leaf" })
        ])] }
      ]
    })]);
    const before = structuredClone(wire);
    const catalogBefore = structuredClone(activities);
    const graph = buildExecutableActivityGraph(wire, activities);
    const timestamp = "2026-11-18T22:45:36Z";
    const version: WorkflowDefinitionVersionDetails = {
      id: "version", version: "1.0.0", layout: [], state: { rootActivity: graph.root },
      definition: { id: "definition", name: "Parallel test", createdAt: timestamp, lastModifiedAt: timestamp }
    };
    const instanceDetails: WorkflowInstanceDetails = {
      instance: { workflowExecutionId: "run", artifactId: "artifact", artifactHash: "sha256:test", artifactVersion: "1.0.0",
        definitionId: "definition", definitionVersionId: "version", status: "Completed", createdAt: timestamp, activityCount: 6, incidentCount: 0 },
      activities: [], incidents: []
    };

    const parallelNode = getChildSlots(graph.root, activities)[0].activities[0];
    expectExecutableSlotsNavigable(graph.root, parallelNode, activities, [
      (navigate: (frames: ScopeFrame[]) => void) => buildInstanceCanvas(version, activities, instanceDetails, null, [], navigate),
      (navigate: (frames: ScopeFrame[]) => void) => buildExecutableInspectorCanvas(graph, activities, [], [], navigate)
    ]);

    for (const build of [
      (navigate: ReturnType<typeof vi.fn>) => buildInstanceCanvas(version, activities, instanceDetails, null, [], navigate),
      (navigate: ReturnType<typeof vi.fn>) => buildExecutableInspectorCanvas(graph, activities, [], [], navigate)
    ]) {
      const navigate = vi.fn();
      const canvas = build(navigate);
      const node = canvas.nodes.find(item => item.id === "parallel")!;
      expect(node.data.childSlots.map(slot => slot.label)).toEqual(["Branch 1", branchName]);
      node.data.onEnterSlot!(node.data.childSlots[0]);
      const firstPath = navigate.mock.calls.at(-1)![0];
      expect(resolveScope(graph.root, firstPath, activities)?.slot.activities.map(child => child.nodeId)).toEqual(["write-line-1"]);
      node.data.onEnterSlot!(node.data.childSlots[1]);
      const nestedPath = navigate.mock.calls.at(-1)![0];
      expect(resolveScope(graph.root, nestedPath, activities)?.owner.nodeId).toBe("bpmn-root");
      expect(resolveScope(graph.root, nestedPath, activities)?.slot.activities.map(child => child.nodeId)).toEqual(["nested-leaf"]);
      const nestedCanvas = buildInstanceCanvas(version, activities, instanceDetails, null, nestedPath, navigate);
      expect(nestedCanvas.nodes.map(item => item.id)).toEqual(["start", "task-0", "end"]);
    }
    expect(wire).toEqual(before);
    expect(activities).toEqual(catalogBefore);
  });

  it("keeps collection-backed branches available without a catalog entry", () => {
    const graph = buildExecutableActivityGraph(executableNode({
      activityType: "Elsa.Parallel", structureKind: "elsa.parallel.structure",
      childSlots: [{ name: "Parallel.Branch[Branch 1]", activities: [executableNode({ executableNodeId: "exec-child", authoredActivityId: "child" })] }]
    }), []);
    expect(getChildSlots(graph.root, []).flatMap(slot => slot.activities.map(child => child.nodeId))).toEqual(["child"]);
  });

  it("does not invent branches for an empty Parallel collection", () => {
    const parallel = collectionActivity("parallel");
    const facet = parallel.designFacets![0] as { payload: { initialPayload: Record<string, unknown> } };
    facet.payload.initialPayload = { branches: [{ name: "template branch", activity: { nodeId: "template" } }] };
    const graph = buildExecutableActivityGraph(executableNode({
      activityType: parallel.activityTypeKey, structureKind: "elsa.parallel.structure"
    }), [parallel]);
    expect(getChildSlots(graph.root, [parallel])).toEqual([]);
    expect(graph.root.structure?.payload.branches).toEqual([]);
  });

  it("preserves unmapped pinned slots and all single-slot children with diagnostics", () => {
    const parallel = collectionActivity("parallel");
    const activities = [...catalog, parallel];
    const wire = sequenceRoot([executableNode({
      executableNodeId: "exec-parallel", authoredActivityId: "parallel", activityType: parallel.activityTypeKey,
      structureKind: "elsa.parallel.structure",
      childSlots: [
        { name: "Parallel.Unrecognized", activities: [executableNode({ executableNodeId: "exec-unmatched", authoredActivityId: "unmatched-child" })] },
        { name: "Parallel.Branch[overflow]", activities: [
          executableNode({ executableNodeId: "exec-overflow-a", authoredActivityId: "overflow-a" }),
          executableNode({ executableNodeId: "exec-overflow-b", authoredActivityId: "overflow-b" })
        ] }
      ]
    })]);
    const before = structuredClone(wire);
    const graph = buildExecutableActivityGraph(wire, activities);
    const parallelNode = getChildSlots(graph.root, activities)[0].activities[0];
    const slots = getChildSlots(parallelNode, activities);

    expect(slots.map(slot => slot.label)).toEqual(["Parallel.Unrecognized", "Parallel.Branch[overflow]"]);
    expect(slots.flatMap(slot => slot.activities.map(child => child.nodeId))).toEqual([
      "unmatched-child", "overflow-a", "overflow-b"
    ]);
    expect(graph.factsByNodeId.get("parallel")?.structureDiagnostics.map(diagnostic => [diagnostic.code, diagnostic.wireSlot])).toEqual([
      ["unmatched", "Parallel.Unrecognized"],
      ["single-cardinality-overflow", "Parallel.Branch[overflow]"]
    ]);

    const timestamp = "2026-11-18T22:45:36Z";
    const version: WorkflowDefinitionVersionDetails = {
      id: "version", version: "1.0.0", layout: [], state: { rootActivity: graph.root },
      definition: { id: "definition", name: "Parallel fallback test", createdAt: timestamp, lastModifiedAt: timestamp }
    };
    const instanceDetails: WorkflowInstanceDetails = {
      instance: { workflowExecutionId: "run", artifactId: "artifact", artifactHash: "sha256:test", artifactVersion: "1.0.0",
        definitionId: "definition", definitionVersionId: "version", status: "Completed", createdAt: timestamp, activityCount: 4, incidentCount: 0 },
      activities: [], incidents: []
    };
    expectExecutableSlotsNavigable(graph.root, parallelNode, activities, [
      (navigate: (frames: ScopeFrame[]) => void) => buildInstanceCanvas(version, activities, instanceDetails, null, [], navigate),
      (navigate: (frames: ScopeFrame[]) => void) => buildExecutableInspectorCanvas(graph, activities, [], [], navigate)
    ]);
    expect(wire).toEqual(before);
  });

  it("maps collection items alongside fixed slots and preserves empty branches", () => {
    const activity = collectionActivity("switch");
    const graph = buildExecutableActivityGraph(executableNode({
      executableNodeId: "exec-switch", authoredActivityId: "switch",
      activityType: activity.activityTypeKey, structureKind: "elsa.switch.structure",
      childSlots: [
        { name: "Switch.Case[Default]", activities: [executableNode()] },
        { name: "Switch.Case[]", activities: [] },
        { name: "Switch.Default", activities: [executableNode({ executableNodeId: "exec-default", authoredActivityId: "default-child" })] }
      ]
    }), [activity]);
    const slots = getChildSlots(graph.root, [activity]);
    expect(slots.map(slot => slot.label)).toEqual(['"Default"', '""', "Default"]);
    expect(slots.map(slot => slot.activities.map(child => child.nodeId))).toEqual([["write-line-1"], [], ["default-child"]]);
    expect(new Set(slots.map(slot => slot.id)).size).toBe(3);
  });

  it("marks activity-catalog misses as ghosts", () => {
    const graph = buildExecutableActivityGraph(sequenceRoot([
      executableNode({ authoredActivityId: "send-email-1", activityType: "Elsa.Activities.Email.SendEmail" })
    ]), catalog);

    const fact = graph.factsByNodeId.get("send-email-1");
    expect(isGhostFact(fact)).toBe(true);
    const ghost = (graph.root.structure?.payload.activities as ActivityNode[])[0];
    expect(ghost.activityVersionId).toBe("executable-missing:Elsa.Activities.Email.SendEmail@1.0.0");
    expect(ghostNodeLabel("Elsa.Activities.Email.SendEmail")).toBe("SendEmail");
  });

  it("attaches only the pinned authored sidecar records for each executable node", () => {
    const graph = buildExecutableActivityGraph(sequenceRoot([executableNode()]), catalog, [
      { executableNodeId: "exec-1", inputKey: "text-key", expressionType: "Liquid", value: "{{ customer.name }}" },
      { executableNodeId: "other-node", inputKey: "other-key", expressionType: "Literal", value: "Other" }
    ], [], "visible");

    expect(findExecutableNodeFacts(graph, { executableNodeId: "exec-1" })).toMatchObject({
      authoredInputsAccess: "visible",
      authoredInputs: [{ inputKey: "text-key", expressionType: "Liquid", value: "{{ customer.name }}" }]
    });
  });

  it("keeps repeated authored nodes distinct by executable identity and presentation", () => {
    const graph = buildExecutableActivityGraph(sequenceRoot([
      executableNode({ executableNodeId: "exec-1", authoredActivityId: "shared-child" }),
      executableNode({ executableNodeId: "exec-2", authoredActivityId: "shared-child" })
    ]), catalog, [], [], null, [
      { executableNodeId: "exec-1", displayName: "First placement" },
      { executableNodeId: "exec-2", displayName: "Second placement" }
    ]);

    const children = graph.root.structure?.payload.activities as ActivityNode[];
    expect(children.map(child => child.nodeId)).toEqual(["exec-1", "exec-2"]);
    expect(graph.activityPresentation).toEqual([
      { nodeId: "exec-1", displayName: "First placement", description: undefined },
      { nodeId: "exec-2", displayName: "Second placement", description: undefined }
    ]);
    expect(findExecutableNodeFacts(graph, { executableNodeId: "exec-1" })?.presentation?.displayName)
      .toBe("First placement");
    expect(findExecutableNodeFacts(graph, { executableNodeId: "exec-2" })?.presentation?.displayName)
      .toBe("Second placement");
  });

  it("falls back to generic slots when the catalog cannot supply a structure facet", () => {
    const graph = buildExecutableActivityGraph(executableNode({
      authoredActivityId: "custom-1",
      activityType: "Acme.Activities.Custom",
      childSlots: [{ name: "Custom.Branches", activities: [executableNode()] }]
    }), catalog);

    expect(graph.root.structure?.kind).toBe("executable:Acme.Activities.Custom");
    expect(Object.keys(graph.root.structure?.payload ?? {})).toEqual(["branches"]);
    const slots = getChildSlots(graph.root, catalog);
    expect(slots).toHaveLength(1);
    expect(slots[0].activities.map(activity => activity.nodeId)).toEqual(["write-line-1"]);
  });

  it("keeps projected connections out of non-flowchart synthesized payloads", () => {
    const graph = buildExecutableActivityGraph({
      ...sequenceRoot([executableNode()]),
      connections: [{
        source: { nodeId: "write-line-1" },
        target: { nodeId: "write-line-2" }
      }]
    }, catalog);

    expect(graph.root.structure?.payload).not.toHaveProperty("connections");
  });
});

describe("buildExecutableInspectorCanvas", () => {
  const root = sequenceRoot([
    executableNode(),
    executableNode({ executableNodeId: "exec-2", authoredActivityId: "send-email-1", activityType: "Elsa.Activities.Email.SendEmail" })
  ]);
  const graph = buildExecutableActivityGraph(root, catalog);

  it("places nodes from the Layout Sidecar, auto-placing sidecar misses, and renders honest ghosts", () => {
    const canvas = buildExecutableInspectorCanvas(graph, catalog, [{ nodeId: "write-line-1", x: 40, y: 20 }], [], () => {});

    const writeLineNode = canvas.nodes.find(node => node.id === "write-line-1")!;
    expect(writeLineNode.position).toEqual({ x: 40, y: 20 });
    expect(writeLineNode.data.label).toBe("Write Line");
    expect(writeLineNode.data.ghost).toBeUndefined();
    expect(writeLineNode.draggable).toBe(false);
    expect(writeLineNode.deletable).toBe(false);

    // No sidecar record: the second sequence entry auto-places at index * 280.
    const ghostNode = canvas.nodes.find(node => node.id === "send-email-1")!;
    expect(ghostNode.position).toEqual({ x: 280, y: 0 });
    expect(ghostNode.data.ghost).toBe(true);
    expect(ghostNode.data.label).toBe("SendEmail");

    expect(canvas.edges).toHaveLength(1);
    expect(canvas.edges[0]).toMatchObject({ source: "write-line-1", target: "send-email-1", deletable: false });
  });

  it("renders a secondary root slot and its container with read-only ownership intact", () => {
    const activities = [...catalog, ifActivity];
    const graph = buildExecutableActivityGraph(executableNode({
      executableNodeId: "exec-if", authoredActivityId: "if-root", activityType: ifActivity.activityTypeKey, structureKind: "elsa.if.structure",
      childSlots: [
        { name: "If.Then", activities: [executableNode({ executableNodeId: "exec-sibling", authoredActivityId: "sibling" })] },
        { name: "If.Else", activities: [sequenceRoot([executableNode({ executableNodeId: "exec-else-leaf", authoredActivityId: "else-leaf" })])] }
      ]
    }), activities);
    const before = structuredClone(graph.root);
    const slot = getChildSlots(graph.root, activities)[1];
    const plan = planSlotNavigation([], graph.root, graph.root.nodeId, slot, "If / Else", activities)!;
    const path = findNodeScopePath(graph.root, "else-leaf", node => node.nodeId === "if-root" ? "If" : node.nodeId, activities)!;
    expect(path).toEqual(plan.frames);
    const canvas = buildExecutableInspectorCanvas(graph, activities, [], path, () => {});
    expect(canvas.nodes.map(node => node.id)).toEqual(["else-leaf"]);
    expect(canvas.nodes[0]).toMatchObject({ draggable: false, connectable: false, deletable: false });
    expect(graph.root).toEqual(before);
  });

  it("renders the scope a frame path addresses", () => {
    const nested = buildExecutableActivityGraph(sequenceRoot([
      executableNode({
        executableNodeId: "exec-2",
        authoredActivityId: "for-each-1",
        activityType: forEachActivity.activityTypeKey,
        structureKind: "elsa.foreach.structure",
        childSlots: [{ name: "ForEach.Body", activities: [executableNode({ executableNodeId: "exec-3", authoredActivityId: "write-line-2" })] }]
      })
    ]), catalog);

    const canvas = buildExecutableInspectorCanvas(
      nested,
      catalog,
      [],
      [{ ownerNodeId: "for-each-1", slotId: "elsa.foreach.structure:body", label: "For Each / Body" }],
      () => {}
    );

    expect(canvas.nodes.map(node => node.id)).toEqual(["write-line-2"]);
  });

  it("renders projected flowchart connections with ports while ignoring undeclared routing vertices", () => {
    const rawRoot = {
      ...flowchartRoot([
        executableNode({ authoredActivityId: "write-line-1" }),
        executableNode({ executableNodeId: "exec-2", authoredActivityId: "write-line-2" })
      ]),
      connections: [{
        source: { nodeId: "write-line-1", port: "True" },
        target: { nodeId: "write-line-2", port: "Input" },
        vertices: [{ x: 120, y: 45 }, { x: 180, y: 90 }]
      }]
    } as unknown as WorkflowExecutableNode;
    const graph = buildExecutableActivityGraph(rawRoot, catalog);

    const canvas = buildExecutableInspectorCanvas(graph, catalog, [
      { nodeId: "write-line-1", x: 40, y: 20 },
      { nodeId: "write-line-2", x: 420, y: 180 }
    ], [], () => {});

    expect(canvas.nodes.map(node => ({ id: node.id, position: node.position }))).toEqual([
      { id: "write-line-1", position: { x: 40, y: 20 } },
      { id: "write-line-2", position: { x: 420, y: 180 } }
    ]);
    expect(canvas.edges).toHaveLength(1);
    expect(canvas.edges[0]).toMatchObject({
      id: "flow-0-write-line-1-write-line-2",
      source: "write-line-1",
      target: "write-line-2",
      sourceHandle: "True",
      targetHandle: "Input",
      label: "True",
      deletable: false,
      focusable: true,
      ariaRole: "button",
      ariaLabel: "Connection from Write Line (write-line-1), True output, to Write Line (write-line-2). Not selected.",
      domAttributes: { "aria-pressed": false }
    });
    // Routing vertices stay ignored; "True" is not among the node's outcomes, so the connection is kept and flagged (spec 1208 FR-013).
    expect(canvas.edges[0].data).toEqual({ missingPort: true });
  });

  it("treats a null connections projection as no flowchart edges", () => {
    const rawRoot = {
      ...flowchartRoot([executableNode()]),
      connections: null
    } as unknown as WorkflowExecutableNode;

    const graph = buildExecutableActivityGraph(rawRoot, catalog);
    const canvas = buildExecutableInspectorCanvas(graph, catalog, [], [], () => {});

    expect(canvas.edges).toEqual([]);
  });

  it("reads a null source port as Done and omits a malformed target port", () => {
    const rawRoot = {
      ...flowchartRoot([
        executableNode({ authoredActivityId: "write-line-1" }),
        executableNode({ executableNodeId: "exec-2", authoredActivityId: "write-line-2" })
      ]),
      connections: [{
        source: { nodeId: "write-line-1", port: null },
        target: { nodeId: "write-line-2", port: 42 }
      }]
    } as unknown as WorkflowExecutableNode;

    const graph = buildExecutableActivityGraph(rawRoot, catalog);
    const canvas = buildExecutableInspectorCanvas(graph, catalog, [], [], () => {});

    expect(canvas.edges).toHaveLength(1);
    expect(canvas.edges[0]).toMatchObject({
      source: "write-line-1",
      target: "write-line-2",
      sourceHandle: "Done",
      targetHandle: undefined,
      label: undefined
    });
  });

  it("skips malformed connection entries and missing or invalid endpoints", () => {
    const rawRoot = {
      ...flowchartRoot([
        executableNode({ authoredActivityId: "write-line-1" }),
        executableNode({ executableNodeId: "exec-2", authoredActivityId: "write-line-2" })
      ]),
      connections: [
        null,
        { target: { nodeId: "write-line-2" } },
        { source: { nodeId: "write-line-1" } },
        { source: { nodeId: 42 }, target: { nodeId: "write-line-2" } },
        { source: { nodeId: "   " }, target: { nodeId: "write-line-2" } },
        { source: { nodeId: "write-line-1", port: "Done" }, target: { nodeId: "write-line-2" } }
      ]
    } as unknown as WorkflowExecutableNode;

    const graph = buildExecutableActivityGraph(rawRoot, catalog);
    const canvas = buildExecutableInspectorCanvas(graph, catalog, [], [], () => {});

    expect(canvas.edges).toHaveLength(1);
    expect(canvas.edges[0]).toMatchObject({
      id: "flow-0-write-line-1-write-line-2",
      source: "write-line-1",
      target: "write-line-2",
      sourceHandle: "Done"
    });
  });
});
