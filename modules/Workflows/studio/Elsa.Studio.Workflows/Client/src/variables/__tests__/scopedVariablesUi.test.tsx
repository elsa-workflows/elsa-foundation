import React from "react";
import { flushSync } from "react-dom";
import { createRoot, type Root } from "react-dom/client";
import { afterEach, describe, expect, it, vi } from "vitest";
import type { StudioActivityDescriptor } from "@elsa-workflows/studio-sdk";
import { ActivityPropertiesPanel } from "../../activity-properties/ActivityPropertiesPanel";
import { variableReferenceContribution } from "../variableReferenceContribution";
import { VariableReferenceEditor } from "../VariableReferenceEditor";
import type { ActivityNode, VisibleVariableView } from "../../workflow-model/workflowTypes";
import { chosenVariable, offeredVariables, pickVariable, variableField } from "./pickVariable";
import { chooseFieldAction } from "../../__tests__/fieldMenu";

let active: { root: Root; container: HTMLElement } | null = null;

afterEach(() => {
  if (active) {
    flushSync(() => active!.root.unmount());
    active.container.remove();
    active = null;
  }
});

function render(ui: React.ReactElement) {
  const container = document.createElement("div");
  document.body.appendChild(container);
  const root = createRoot(container);
  flushSync(() => root.render(ui));
  active = { root, container };
  return container;
}

function setInputValue(input: HTMLInputElement, value: string) {
  const setter = Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, "value")!.set!;
  setter.call(input, value);
  flushSync(() => input.dispatchEvent(new Event("input", { bubbles: true })));
}

function clickButton(button: HTMLButtonElement) {
  flushSync(() => button.dispatchEvent(new MouseEvent("click", { bubbles: true })));
}

const visibleVariables: VisibleVariableView[] = [
  { referenceKey: "k1", name: "Count", scopeId: "workflow", isWorkflowScope: true },
  { referenceKey: "k2", name: "Inner", scopeId: "node-c", isWorkflowScope: false }
];

const descriptor: StudioActivityDescriptor = {
  typeName: "MyActivity",
  inputs: [{ name: "Source", displayName: "Source", typeName: "System.Int32", isWrapped: true, defaultSyntax: "Variable" }],
  outputs: [],
  ports: []
};

function variableActivity(reference: unknown): ActivityNode {
  return {
    nodeId: "n1",
    activityVersionId: "v1",
    inputs: [],
    outputs: [],
    source: { typeName: "System.Object", expression: { type: "Variable", value: reference } }
  };
}

describe("variable picker", () => {
  function renderPicker(options: {
    reference?: unknown;
    variables?: VisibleVariableView[];
    typeName?: string;
    collectionKind?: "Single" | "Array" | "HashSet";
    variableCollectionKind?: "Single" | "Array";
    status?: "loading" | "ready" | "unavailable" | "error";
    retry?: () => void;
    onChange?: ReturnType<typeof vi.fn>;
  } = {}) {
    const onChange = options.onChange ?? vi.fn();
    const container = render(
      <ActivityPropertiesPanel
        workflowState={{
          variables: [
            { referenceKey: "k1", name: "Count", type: { alias: "Int32", collectionKind: options.variableCollectionKind ?? "Single" }, storageDriverType: null, default: null },
            { referenceKey: "k3", name: "Message", type: { alias: "String", collectionKind: "Single" }, storageDriverType: null, default: null },
            { referenceKey: "k4", name: "Sales order", type: { alias: "Contoso.Sales.Order", collectionKind: "Single" }, storageDriverType: null, default: null },
            { referenceKey: "k5", name: "Shipping order", type: { alias: "Fabrikam.Shipping.Order", collectionKind: "Single" }, storageDriverType: null, default: null }
          ],
          rootActivity: {
            nodeId: "node-c",
            activityVersionId: "container-v1",
            inputs: [],
            outputs: [],
            structure: {
              kind: "elsa.sequence.structure",
              schemaVersion: "1.0.0",
              payload: {
                variables: [
                  { referenceKey: "k2", name: "Inner", type: { alias: "Int32", collectionKind: "Single" }, storageDriverType: null, default: null }
                ],
                activities: []
              }
            }
          }
        }}
        activity={variableActivity(options.reference ?? { referenceKey: "k1", declaringScopeId: "workflow" })}
        descriptor={options.typeName ? {
          ...descriptor,
          inputs: [{ ...descriptor.inputs[0], typeName: options.typeName, collectionKind: options.collectionKind }]
        } : descriptor}
        editors={[]}
        expressionEditors={[{ ...variableReferenceContribution, surfaces: { inline: VariableReferenceEditor } }]}
        expressionDescriptors={[{ type: "Variable", displayName: "Variable", editingMode: "reference" }]}
        expressionDescriptorStatus="ready"
        descriptorStatus="ready"
        visibleVariables={options.variables ?? [
          visibleVariables[0],
          { referenceKey: "k3", name: "Message", scopeId: "workflow", isWorkflowScope: true }
        ]}
        scopeStatus={options.status ?? "ready"}
        scopeRetry={options.retry}
        onChange={onChange}
      />
    );
    return { container, onChange };
  }

  const offered = (container: HTMLElement) => offeredVariables(container).map(option => option.textContent);

  it("offers the variables that fit and counts the others", () => {
    const { container } = renderPicker();
    expect(offered(container)).toEqual(["Count Int32"]);
    expect(document.querySelector('[role="dialog"] p')?.textContent).toBe("1 variable has another type.");
    setInputValue(document.querySelector<HTMLInputElement>('[role="dialog"] [role="combobox"]')!, "message");
    expect(document.querySelector('[role="dialog"] p')?.textContent).toBe("Message has another type, so it doesn't fit here.");
  });

  it("lets any activity select scalar and object variables for a nullable JSON input", () => {
    const { container } = renderPicker({ typeName: "System.Text.Json.JsonElement?" });
    expect(offered(container)).toEqual(["Count Int32", "Message String"]);
    chooseFieldAction(container, "Show conversion");
    expect(container.querySelector(".wf-conversion-expected-type")?.textContent).toBe("Expected type: JSON?");
  });

  it("does not widen scalar variables into JSON collection inputs described by element alias", () => {
    const { container } = renderPicker({ typeName: "System.Text.Json.JsonElement", collectionKind: "Array" });
    expect(offered(container)).toEqual([]);
  });

  it("does not offer arrays for HashSet inputs because that can remove duplicates", () => {
    const { container } = renderPicker({ typeName: "Int32", collectionKind: "HashSet", variableCollectionKind: "Array" });
    expect(offered(container)).toEqual([]);
  });

  it("keeps distinct fully-qualified aliases incompatible even when their short names match", () => {
    const { container } = renderPicker({
      typeName: "Contoso.Sales.Order",
      variables: [
        { referenceKey: "k4", name: "Sales order", scopeId: "workflow", isWorkflowScope: true },
        { referenceKey: "k5", name: "Shipping order", scopeId: "workflow", isWorkflowScope: true }
      ]
    });
    expect(offered(container)).toEqual(["Sales order Order"]);
  });

  it("writes a structured scope-aware reference when a compatible Variable is selected", () => {
    const variables = [
      { referenceKey: "k2", name: "Inner", scopeId: "node-c", isWorkflowScope: false },
      visibleVariables[0]
    ];
    const { container, onChange } = renderPicker({ reference: null, variables });
    expect(variableField(container).labels[0].textContent).toBe("Source");

    pickVariable(container, "Inner");

    expect(onChange).toHaveBeenCalledWith(expect.objectContaining({
      source: expect.objectContaining({
        expression: { type: "Variable", value: { referenceKey: "k2", declaringScopeId: "node-c" } }
      })
    }));
  });

  it("keeps an unresolved reference until the author picks another variable", () => {
    const { container, onChange } = renderPicker({
      reference: { referenceKey: "missing", declaringScopeId: "old-scope" }
    });
    expect(chosenVariable(container)).toBe("missing (not visible from this scope)");
    expect(onChange).not.toHaveBeenCalled();

    pickVariable(container, "Count");
    expect(onChange).toHaveBeenCalledWith(expect.objectContaining({
      source: expect.objectContaining({
        expression: { type: "Variable", value: { referenceKey: "k1", declaringScopeId: "workflow" } }
      })
    }));
  });

  it("disables changes while loading without erasing the current reference", () => {
    const { container } = renderPicker({ status: "loading", variables: [] });
    // The field keeps the focus that a choice gives it.
    expect(variableField(container).getAttribute("aria-disabled")).toBe("true");
    expect(offeredVariables(container)).toEqual([]);
    expect(chosenVariable(container)).toBe("Count");
    expect(container.textContent).toContain("Loading visible variables");
  });

  it("preserves the current reference and offers Retry after analysis fails", () => {
    const retry = vi.fn();
    const { container, onChange } = renderPicker({ status: "error", variables: [], retry });

    expect(chosenVariable(container)).toBe("Count");
    expect(container.textContent).toContain("Variable scope information could not be loaded");
    clickButton([...container.querySelectorAll("button")].find(button => button.textContent === "Retry")!);
    expect(retry).toHaveBeenCalledTimes(1);
    expect(onChange).not.toHaveBeenCalled();
  });

  it("preserves an existing Variable reference as read-only until its Contribution is available", () => {
    const onChange = vi.fn();
    const container = render(
      <ActivityPropertiesPanel
        activity={variableActivity({ referenceKey: "k1", declaringScopeId: "workflow" })}
        descriptor={descriptor}
        editors={[]}
        expressionEditors={[]}
        expressionDescriptors={[]}
        expressionDescriptorStatus="ready"
        descriptorStatus="ready"
        visibleVariables={visibleVariables}
        scopeStatus="ready"
        onChange={onChange}
      />
    );

    expect(container.textContent).toContain("current value is preserved and read-only");
    expect(variableField(container)).toBeNull();
    expect(onChange).not.toHaveBeenCalled();
  });
});
