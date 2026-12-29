import { createElement } from "react";
import { renderToString } from "react-dom/server";
import { describe, expect, it, vi } from "vitest";
import type { StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import type { ActivityCatalogItem, ActivityNode, WorkflowDefinitionState } from "../../workflow-model/workflowTypes";
import { findVariableReferences, labelActivityMember, useVariableUses, type VariableUses } from "../variableUses";
import { planVariableRename } from "../variableRenameApi";

vi.mock("../variableRenameApi", () => ({ planVariableRename: vi.fn() }));

const node = (nodeId: string, more: Partial<ActivityNode> = {}): ActivityNode => ({ nodeId, activityVersionId: "v1", inputs: [], outputs: [], structure: null, ...more });
const reference = { referenceKey: "count", declaringScopeId: "workflow" };
const box = (nodeId: string, ...activities: ActivityNode[]) => node(nodeId, { structure: { kind: "Sequence", schemaVersion: "1", payload: { activities } } });

const activity = (inputs: object[]) => ({ activityVersionId: "v1", activityTypeKey: "WriteLine", displayName: "Write Line", inputs, outputs: [] }) as unknown as ActivityCatalogItem;

function renderUses(more: Partial<Parameters<typeof useVariableUses>[0]>) {
  let result!: VariableUses;
  const Probe = () => {
    result = useVariableUses({ context: {} as StudioEndpointContext, state: { variables: [], rootActivity: box("root", node("a"), node("b")) } as unknown as WorkflowDefinitionState,
      presentation: undefined, catalog: new Map([["v1", activity([])]]), ...more });
    return null;
  };
  renderToString(createElement(Probe));
  return { result };
}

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

  it("finds an output value of the graph itself", () => {
    const results = [{ name: "Total", value: { syntax: "Variable", value: reference } }, { name: "Other", value: { syntax: "Literal", value: "count" } }];
    const { result } = renderUses({ results });
    expect(result.describe(result.bound("workflow", "count"))).toEqual(["Output Total"]);
  });

  it("tells unread scripts from scripts that don't read the variable", async () => {
    vi.mocked(planVariableRename).mockResolvedValueOnce(null).mockRejectedValueOnce(new Error("offline")).mockResolvedValueOnce({ oldName: "", newName: "", edits: [], flags: [] });
    const { result } = renderUses({});
    expect(await result.scripts("workflow", "count", "Count")).toBeNull();
    expect(await result.scripts("workflow", "count", "Count")).toBeNull();
    expect(await result.scripts("workflow", "count", "Count")).toEqual([]);
  });

  it.each([
    ["variables.Total + 1", true], ['variables["Total"]', true], ["{{ Variables.Total }}", true],
    ["variables.TotalTax", false], ["inputs.Total", false]
  ])("tells whether the script %s of an output value reads the variable", async (script, reads) => {
    vi.mocked(planVariableRename).mockResolvedValueOnce({ oldName: "", newName: "", edits: [], flags: [] });
    const { result } = renderUses({ results: [{ name: "Amount", value: { syntax: "JavaScript", value: script } }] });
    expect(await result.scripts("workflow", "total", "Total")).toEqual(reads ? [{ nodeId: "", key: "Amount" }] : []);
  });

  it("counts activities with the same name once each", () => {
    const { result } = renderUses({});
    expect(result.describe([{ nodeId: "a", key: "Text" }, { nodeId: "a", key: "Text" }, { nodeId: "b", key: "Text" }])).toEqual(["Write Line (Text) ×2"]);
  });

  it("leaves out a variable with the same key in another scope", () => {
    expect(findVariableReferences(node("read", { Text: { expression: { type: "Variable", value: reference } } }), "box", "count")).toEqual([]);
  });
});
