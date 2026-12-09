import { describe, expect, it } from "vitest";
import { formatActivitySummary } from "../activitySummary";
import type { ActivityCatalogItem, ActivityNode } from "../workflowTypes";

/** A minimal wrapped input value, the shape the editor keeps on the expanded node. */
function wrapped(type: string, value: unknown) {
  return { typeName: "System.String", expression: { type, value } };
}

/** A catalog item carrying `inputs` as the primary-input picker consumes them. */
function catalog(inputs: unknown[]): ActivityCatalogItem {
  return {
    activityVersionId: "v1",
    activityTypeKey: "Elsa.WriteLine",
    version: "1.0.0",
    category: "Primitives",
    displayName: "Write Line",
    executionType: "Action",
    inputs,
    outputs: []
  } as unknown as ActivityCatalogItem;
}

function node(props: Record<string, unknown>): ActivityNode {
  return { nodeId: "n1", activityVersionId: "v1", inputs: [], outputs: [], ...props } as ActivityNode;
}

const textInput = { name: "Text", referenceKey: "text", typeName: "System.String" };

describe("formatActivitySummary", () => {
  it("quotes a literal string from the primary input", () => {
    const summary = formatActivitySummary(node({ text: wrapped("Literal", "Hello, World!") }), catalog([textInput]));
    expect(summary).toBe('"Hello, World!"');
  });

  it("renders numeric and boolean literals verbatim", () => {
    expect(formatActivitySummary(node({ text: wrapped("Literal", 42) }), catalog([textInput]))).toBe("42");
    expect(formatActivitySummary(node({ text: wrapped("Literal", false) }), catalog([textInput]))).toBe("false");
  });

  it("reads an unwrapped plain literal value", () => {
    expect(formatActivitySummary(node({ text: "Plain" }), catalog([textInput]))).toBe('"Plain"');
  });

  it("returns undefined for empty, null, or structured literals (falls back to kind)", () => {
    expect(formatActivitySummary(node({ text: wrapped("Literal", "   ") }), catalog([textInput]))).toBeUndefined();
    expect(formatActivitySummary(node({ text: wrapped("Literal", null) }), catalog([textInput]))).toBeUndefined();
    expect(formatActivitySummary(node({ text: wrapped("Literal", { a: 1 }) }), catalog([textInput]))).toBeUndefined();
  });

  it("treats Object JSON text as structured but keeps other Object text", () => {
    expect(formatActivitySummary(node({ text: wrapped("Object", '{"a":1}') }), catalog([textInput]))).toBeUndefined();
    expect(formatActivitySummary(node({ text: wrapped("Object", "[1]") }), catalog([textInput]))).toBeUndefined();
    expect(formatActivitySummary(node({ text: wrapped("Object", "{ not json") }), catalog([textInput]))).toBe('"{ not json"');
    expect(formatActivitySummary(node({ text: wrapped("Literal", "[draft]") }), catalog([textInput]))).toBe('"[draft]"');
  });

  it("shows the raw source for a text expression", () => {
    const summary = formatActivitySummary(node({ text: wrapped("JavaScript", "total > 100") }), catalog([textInput]));
    expect(summary).toBe("total > 100");
  });

  it.each(["expanded", "wire"])("shows the portable expression source for a %s node after Insert data", shape => {
    const definition = {
      language: "JavaScript", source: "  args.orders.length  ", resultType: { alias: "String", collectionKind: "Single" },
      parameters: { orders: { kind: "Variable", declaringScopeNodeId: "workflow", variableKey: "orders" } },
      options: {}, capabilityProfile: "binding-pure-v1"
    };
    const activity = shape === "expanded"
      ? node({ text: wrapped("JavaScript", definition) })
      : node({ inputs: [{ referenceKey: "text", value: { value: definition, expressionType: "JavaScript" } }] });
    expect(formatActivitySummary(activity, catalog([textInput]))).toBe("args.orders.length");
  });

  it("captions reference expressions rather than dumping the reference object", () => {
    expect(formatActivitySummary(node({ text: wrapped("Variable", { referenceKey: "x" }) }), catalog([textInput]))).toBe("Variable value");
    expect(formatActivitySummary(node({ text: wrapped("Input", { referenceKey: "y" }) }), catalog([textInput]))).toBe("Workflow input");
  });

  it("returns undefined when the activity has no browsable inputs", () => {
    expect(formatActivitySummary(node({ text: wrapped("Literal", "hidden") }), catalog([]))).toBeUndefined();
    expect(formatActivitySummary(node({ text: wrapped("Literal", "hidden") }), catalog([{ ...textInput, isBrowsable: false }]))).toBeUndefined();
  });

  it("honors an explicit order when picking the primary input", () => {
    const inputs = [
      { name: "Second", referenceKey: "second", typeName: "System.String", order: 2 },
      { name: "First", referenceKey: "first", typeName: "System.String", order: 1 }
    ];
    const summary = formatActivitySummary(
      node({ first: wrapped("Literal", "picked"), second: wrapped("Literal", "ignored") }),
      catalog(inputs)
    );
    expect(summary).toBe('"picked"');
  });

  it("resolves values from a wire-shaped node (inputs[] rather than expanded props)", () => {
    const wireNode = node({ inputs: [{ referenceKey: "text", value: { value: "From wire", expressionType: "Literal" } }] });
    expect(formatActivitySummary(wireNode, catalog([textInput]))).toBe('"From wire"');
  });
});

describe("HTTP endpoint summaries", () => {
  const pathInput = { name: "Path", referenceKey: "Path", typeName: "System.String", order: 10 };
  const startInput = { name: "CanStartWorkflow", referenceKey: "CanStartWorkflow", typeName: "System.Boolean", order: 0 };
  const endpointCatalog = (inputs: unknown[] = [startInput, pathInput]) => ({
    ...catalog(inputs), activityTypeKey: "Elsa.Activities.Http.Activities.HttpEndpoint"
  });

  it.each(["expanded", "wire"])("shows Path instead of CanStartWorkflow on a %s node", shape => {
    const activity = shape === "expanded"
      ? node({ CanStartWorkflow: wrapped("Literal", true), Path: wrapped("Literal", "echo-header-337468") })
      : node({ inputs: [
        { referenceKey: "CanStartWorkflow", value: { value: true, expressionType: "Literal" } },
        { referenceKey: "Path", value: { value: "echo-header-337468", expressionType: "Literal" } }
      ] });
    expect(formatActivitySummary(activity, endpointCatalog())).toBe('"echo-header-337468"');
  });

  it("keeps expression formatting for the path", () => {
    expect(formatActivitySummary(node({ Path: wrapped("JavaScript", "routePath") }), endpointCatalog())).toBe("routePath");
  });

  it.each([undefined, "", "  "])("does not substitute the boolean when Path is %s", path => {
    expect(formatActivitySummary(node({ CanStartWorkflow: true, Path: path }), endpointCatalog())).toBeUndefined();
  });

  it("does not substitute another input when the path descriptor is absent or hidden", () => {
    const activity = node({ CanStartWorkflow: true, Path: "hidden" });
    expect(formatActivitySummary(activity, endpointCatalog([startInput]))).toBeUndefined();
    expect(formatActivitySummary(activity, endpointCatalog([startInput, { ...pathInput, isBrowsable: false }]))).toBeUndefined();
  });

  it("retains declared input order for other activities", () => {
    expect(formatActivitySummary(node({ CanStartWorkflow: true, Path: "route" }), catalog([startInput, pathInput]))).toBe("true");
  });
});

describe("Event activity summaries", () => {
  const eventNameInput = { name: "EventName", referenceKey: "EventName", typeName: "System.String", order: 1 };
  const canStartInput = { name: "CanStartWorkflow", referenceKey: "CanStartWorkflow", typeName: "System.Boolean", order: 0 };
  const eventCatalog = (inputs: unknown[] = [canStartInput, eventNameInput]) => ({
    ...catalog(inputs), activityTypeKey: "Elsa.Event", displayName: "Event"
  });

  it.each(["expanded", "wire"])("shows EventName instead of CanStartWorkflow on a %s node", shape => {
    const activity = shape === "expanded"
      ? node({ CanStartWorkflow: wrapped("Literal", true), EventName: wrapped("Literal", "ux-qa-wait-2") })
      : node({ inputs: [
        { referenceKey: "CanStartWorkflow", value: { value: true, expressionType: "Literal" } },
        { referenceKey: "EventName", value: { value: "ux-qa-wait-2", expressionType: "Literal" } }
      ] });
    expect(formatActivitySummary(activity, eventCatalog())).toBe('"ux-qa-wait-2"');
  });

  it("does not surface a GUID or version-hash EventName on the card", () => {
    expect(formatActivitySummary(
      node({ EventName: wrapped("Literal", "3fa85f64-5717-4562-b3fc-2c963f66afa6") }),
      eventCatalog()
    )).toBeUndefined();
    expect(formatActivitySummary(
      node({ EventName: wrapped("Literal", "0+e26c11bd94bc7a99d6cd0c522ada89961ef72aa5") }),
      eventCatalog()
    )).toBeUndefined();
  });
});

describe("formatActivitySummary for masked and secret-only inputs", () => {
  const storedValue = "stored-value-words";
  const sensitiveInput = { ...textInput, isSensitive: true };
  const secretOnlyInput = { ...textInput, isSensitive: true, isCredential: true };
  const wireNode = (expressionType: string, value: unknown) => node({ inputs: [{ referenceKey: "text", value: { value, expressionType } }] });

  it.each([
    ["sensitive", sensitiveInput],
    ["password-hinted", { ...textInput, uiHint: "password" }]
  ])("never shows the value or expression source of a %s input", (_label, input) => {
    expect(formatActivitySummary(node({ text: wrapped("Literal", storedValue) }), catalog([input]))).toBe("Protected value");
    expect(formatActivitySummary(node({ text: wrapped("JavaScript", storedValue) }), catalog([input]))).toBe("Protected value");
    expect(formatActivitySummary(wireNode("Literal", storedValue), catalog([input]))).toBe("Protected value");
    expect(formatActivitySummary(wireNode("Liquid", storedValue), catalog([input]))).toBe("Protected value");
  });

  it("never shows a literal stored on a secret-only input", () => {
    expect(formatActivitySummary(node({ text: wrapped("Literal", storedValue) }), catalog([secretOnlyInput]))).toBeUndefined();
    expect(formatActivitySummary(wireNode("Literal", storedValue), catalog([secretOnlyInput]))).toBe("Protected value");
  });

  it("names a Secret Reference held as JSON text on a wire-shaped node, and falls back to the kind when nothing is authored", () => {
    expect(formatActivitySummary(wireNode("Secret", '{"name":"tokens"}'), catalog([secretOnlyInput]))).toContain("tokens");
    expect(formatActivitySummary(node({ text: wrapped("Literal", "   ") }), catalog([sensitiveInput]))).toBeUndefined();
  });

  it.each([
    ["a sensitive", sensitiveInput],
    ["a secret-only", secretOnlyInput]
  ])("shows only the name of a Secret Reference that carries another field, on %s input", (_label, input) => {
    const carrying = { name: "tokens", rawValue: "extra-field-words" };

    expect(formatActivitySummary(wireNode("Secret", JSON.stringify(carrying)), catalog([input]))).toBe("tokens");
    expect(formatActivitySummary(node({ text: wrapped("Secret", carrying) }), catalog([input]))).toBeUndefined();
  });

  it("does not summarize a Secret Reference held as an object on the editor's node", () => {
    expect(formatActivitySummary(node({ text: wrapped("Secret", { name: "tokens" }) }), catalog([secretOnlyInput]))).toBeUndefined();
  });

  // The backend accepts a malformed Secret payload at save and refuses it only at publish.
  it.each([
    ["a plain string on a wire-shaped node", wireNode("Secret", storedValue)],
    ["a plain string on the editor's node", node({ text: wrapped("Secret", storedValue) })],
    ["JSON text with a blank name", wireNode("Secret", '{"name":"  "}')]
  ])("protects %s under the Secret syntax, which names no secret", (_label, activity) => {
    expect(formatActivitySummary(activity, catalog([secretOnlyInput]))).toBe("Protected value");
    expect(formatActivitySummary(activity, catalog([sensitiveInput]))).toBe("Protected value");
  });
});
