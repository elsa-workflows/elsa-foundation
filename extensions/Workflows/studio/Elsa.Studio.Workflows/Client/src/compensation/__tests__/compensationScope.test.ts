import { describe, expect, it } from "vitest";
import {
  addCompensationStep,
  compensationScopeStructureKind,
  compensationStepProblems,
  compensationStepsSlotId,
  compensationValidationTarget,
  moveCompensationStep,
  nextCompensationStepName,
  readCompensationSteps,
  removeCompensationStep,
  updateCompensationStep
} from "../compensationScope";
import { buildExecutableActivityGraph } from "../../executables/executableGraph";
import { buildCanvas, findActivityNode, findNodeScopePath, getActivityDesignerSupport, getChildSlots, replaceSlotActivities, updateActivity } from "../../workflow-model/workflowAdapter";
import type { ActivityNode } from "../../workflow-model/workflowTypes";

describe("compensation scope model", () => {
  it("exposes a Steps slot first, then a forward and a compensation slot per step", () => {
    const scope = reservationScope();

    const slots = getChildSlots(scope);

    expect(slots.map(slot => slot.id)).toEqual([
      compensationStepsSlotId,
      `${compensationScopeStructureKind}:steps:steps:activity:0`,
      `${compensationScopeStructureKind}:steps:steps:compensation:0`,
      `${compensationScopeStructureKind}:steps:steps:activity:1`,
      `${compensationScopeStructureKind}:steps:steps:compensation:1`
    ]);
    expect(slots[0].mode).toBe("compensation");
    expect(slots[0].activities.map(activity => activity.nodeId)).toEqual(["reserve", "release", "confirm"]);
    expect(getActivityDesignerSupport(scope)).toBe("sequence");
  });

  it("shows only the Steps slot as a canvas badge", () => {
    const scope = reservationScope();
    const { nodes } = buildCanvas({ owner: scopeNode([]), slot: { ...getChildSlots(scopeNode([]))[0], activities: [scope] } }, [], []);

    expect(nodes[0].data.childSlots.map(slot => slot.label)).toEqual(["Steps"]);
  });

  it("writes through the Steps slot by node id and never stores it as an array", () => {
    const scope = reservationScope();
    const steps = getChildSlots(scope)[0];
    const renamed = leaf("release", "Release (edited)");

    const next = replaceSlotActivities(scope, steps, [leaf("reserve"), renamed]);

    const payloadSteps = next.structure!.payload.steps as unknown[];
    expect(Array.isArray(payloadSteps)).toBe(true);
    expect(readCompensationSteps(next)).toEqual([
      { name: "Reserve inventory", activity: leaf("reserve"), compensation: renamed },
      { name: "Confirm order", activity: null, compensation: null }
    ]);
  });

  it("updates a handler inside the scope through the generic tree update", () => {
    const root = reservationScope();

    const next = updateActivity(root, "release", activity => ({ ...activity, inputs: [{ referenceKey: "text", value: { expressionType: "Literal", value: "undo" } }] }));

    expect(findActivityNode(next, "release")?.inputs).toHaveLength(1);
    expect(readCompensationSteps(next)[0].compensation?.inputs).toHaveLength(1);
    expect(readCompensationSteps(next)[1].activity?.nodeId).toBe("confirm");
  });

  it("preserves authored step metadata and omitted optional children through an overview edit", () => {
    const scope = reservationScope();
    const rows = scope.structure!.payload.steps as Record<string, unknown>[];
    rows[0].future = { keep: "row metadata" };
    delete rows[1].compensation;
    const before = structuredClone(scope);
    const slot = getChildSlots(scope)[0];
    const edited = { ...slot.activities[0], inputs: [{ referenceKey: "text", value: { expressionType: "Literal", value: "edited" } }] };

    const next = replaceSlotActivities(scope, slot, slot.activities.map(child => child.nodeId === edited.nodeId ? edited : child));

    const expectedRows = structuredClone(before.structure!.payload.steps as Record<string, unknown>[]);
    expectedRows[0].activity = edited;
    expect(next.structure!.payload.steps).toEqual(expectedRows);
    expect(scope).toEqual(before);
  });

  it("adds, moves, renames and removes steps", () => {
    const steps = readCompensationSteps(reservationScope());

    const added = addCompensationStep(steps, 1, leaf("deliver"));
    expect(added.map(step => step.name)).toEqual(["Reserve inventory", "Step 3", "Confirm order"]);
    expect(moveCompensationStep(added, 2, 0).map(step => step.name)).toEqual(["Confirm order", "Reserve inventory", "Step 3"]);
    expect(updateCompensationStep(added, 1, { name: "Reserve delivery" })[1].name).toBe("Reserve delivery");
    expect(removeCompensationStep(added, 0).map(step => step.name)).toEqual(["Step 3", "Confirm order"]);
    expect(nextCompensationStepName([{ name: "Step 2", activity: null, compensation: null }])).toBe("Step 3");
  });

  it("reports blank and duplicate names and a missing activity per row", () => {
    const problems = compensationStepProblems([
      { name: "Reserve", activity: leaf("a"), compensation: null },
      { name: "Reserve ", activity: leaf("b"), compensation: null },
      { name: " ", activity: leaf("c"), compensation: null },
      { name: "Confirm", activity: null, compensation: null }
    ]);

    expect([...problems.entries()]).toEqual([
      [0, 'Step "Reserve" is defined more than once.'],
      [1, 'Step "Reserve" is defined more than once.'],
      [2, "Step needs a name."],
      [3, 'Step "Confirm" has no activity.']
    ]);
  });
});

describe("compensation scope validation targets", () => {
  it("lands a row's validation path on that row's activity, inside the scope's Steps designer", () => {
    const scope = reservationScope();

    expect(compensationValidationTarget(scope, "scope/steps/1")).toBe("confirm");
    const root: ActivityNode = {
      nodeId: "root",
      activityVersionId: "sequence-v1",
      inputs: [],
      outputs: [],
      structure: { kind: "elsa.sequence.structure", schemaVersion: "1.0.0", payload: { activities: [scope] } }
    };
    expect(findNodeScopePath(root, "confirm")).toEqual([{ ownerNodeId: "scope", slotId: compensationStepsSlotId, label: expect.any(String) }]);
  });

  it("falls back to the scope for a row without an activity, an unrelated path or another node", () => {
    const scope = scopeNode([{ name: "Empty", activity: null, compensation: null }]);

    expect(compensationValidationTarget(scope, "scope/steps/0")).toBeNull();
    expect(compensationValidationTarget(scope, "scope/inputs/faultAfterCompensation")).toBeNull();
    expect(compensationValidationTarget(reservationScope(), "other/steps/0")).toBeNull();
    expect(compensationValidationTarget(leaf("plain"), "plain/steps/0")).toBeNull();
  });
});

describe("compensation scope from a pinned executable", () => {
  it("rebuilds the steps in executable order from the named step and compensation slots", () => {
    const leafNode = (id: string) => ({ executableNodeId: id, authoredActivityId: id, activityType: "Elsa.WriteLine", activityTypeVersion: "1.0.0" });
    const graph = buildExecutableActivityGraph({
      executableNodeId: "scope",
      authoredActivityId: "scope",
      activityType: "Elsa.CompensationScope",
      activityTypeVersion: "1.0.0",
      structureKind: compensationScopeStructureKind,
      childSlots: [
        { name: "CompensationScope.Step[Reserve inventory]", activities: [leafNode("reserve")] },
        { name: "CompensationScope.Compensation[Reserve inventory]", activities: [leafNode("release")] },
        { name: "CompensationScope.Step[Confirm order]", activities: [leafNode("confirm")] }
      ]
    } as never, []);

    expect(readCompensationSteps(graph.root).map(step => [step.name, step.activity?.nodeId, step.compensation?.nodeId ?? null])).toEqual([
      ["Reserve inventory", "reserve", "release"],
      ["Confirm order", "confirm", null]
    ]);
  });
});

function leaf(nodeId: string, label?: string): ActivityNode {
  return { nodeId, activityVersionId: `${nodeId}-v1`, inputs: [], outputs: [], ...(label ? { description: label } : {}) } as ActivityNode;
}

function scopeNode(steps: { name: string; activity: ActivityNode | null; compensation: ActivityNode | null }[]): ActivityNode {
  return {
    nodeId: "scope",
    activityVersionId: "scope-v1",
    inputs: [],
    outputs: [],
    structure: { kind: compensationScopeStructureKind, schemaVersion: "1.0.0", payload: { steps } }
  };
}

function reservationScope(): ActivityNode {
  return scopeNode([
    { name: "Reserve inventory", activity: leaf("reserve"), compensation: leaf("release") },
    { name: "Confirm order", activity: leaf("confirm"), compensation: null }
  ]);
}
