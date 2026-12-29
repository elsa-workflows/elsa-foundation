import { describe, expect, it } from "vitest";
import type { ActivityCatalogItem, ActivityNode } from "../../workflow-model/workflowTypes";
import { findVariableReferences, labelActivityMember } from "../variableUses";

const node = (nodeId: string, more: Partial<ActivityNode> = {}): ActivityNode => ({ nodeId, activityVersionId: "v1", inputs: [], outputs: [], structure: null, ...more });
const reference = { referenceKey: "count", declaringScopeId: "workflow" };
const box = (nodeId: string, ...activities: ActivityNode[]) => node(nodeId, { structure: { kind: "Sequence", schemaVersion: "1", payload: { activities } } });

const activity = (inputs: object[]) => ({ activityVersionId: "v1", activityTypeKey: "WriteLine", displayName: "Write Line", inputs, outputs: [] }) as unknown as ActivityCatalogItem;

describe("naming what uses a variable", () => {
  it("uses the name of the input, and falls back to the key", () => {
    const catalog = new Map([["v1", activity([{ name: "text", displayName: "Text to write" }])]]);
    expect(labelActivityMember({ nodeId: "a", key: "Text" }, node("a"), undefined, catalog)).toEqual({ activity: "Write Line", input: "Text to write" });
    expect(labelActivityMember({ nodeId: "gone", key: "Text" }, node("a"), undefined, catalog)).toEqual({ activity: "gone", input: "Text" });
  });
});

describe("finding what uses a variable", () => {
  it("finds inputs, captured outputs and engine steps at any depth, each in the activity that has it", () => {
    const root = box("root",
      node("read", { Text: { typeName: "String", expression: { type: "Variable", value: JSON.stringify(reference) } } }),
      box("inner", node("set", { intrinsic: { kind: "Set", variable: reference } as never })),
      node("capture", { Result: { variable: reference } }));
    expect(findVariableReferences(root, "workflow", "count")).toEqual([
      { nodeId: "read", key: "Text" },
      { nodeId: "set", key: "" },
      { nodeId: "capture", key: "Result" }
    ]);
  });

  it("finds an input that is still in the saved form", () => {
    const saved = node("read", { inputs: [{ referenceKey: "Text", value: { value: reference, expressionType: "Variable" } }] });
    expect(findVariableReferences(saved, "workflow", "count")).toEqual([{ nodeId: "read", key: "Text" }]);
  });

  it("leaves out a variable with the same key in another scope", () => {
    expect(findVariableReferences(node("read", { Text: { expression: { type: "Variable", value: reference } } }), "box", "count")).toEqual([]);
  });
});
