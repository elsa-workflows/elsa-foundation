import React from "react";
import { flushSync } from "react-dom";
import { createRoot, type Root } from "react-dom/client";
import { afterEach, describe, expect, it, vi } from "vitest";
import type { StudioActivityDescriptor, StudioExpressionDescriptor } from "@elsa-workflows/studio-sdk";
import { builtInPropertyEditors } from "../../../../../../../../studio/src/essentials/Elsa.Studio.Hosting/Client/src/app/propertyEditors";
import { IntrinsicInspector } from "../IntrinsicInspector";
import { createActivityNode } from "../../workflow-model/workflowAdapter";
import { readIntrinsicDescriptor } from "../../workflow-model/intrinsicActivities";
import type { ActivityNode, VisibleVariableView } from "../../workflow-model/workflowTypes";
import { setOutputActivity, setVariableActivity } from "../../__tests__/fixtures";
import { chooseFieldAction } from "../../__tests__/fieldMenu";

let active: { root: Root; container: HTMLElement } | null = null;

afterEach(() => {
  if (!active) return;
  flushSync(() => active!.root.unmount());
  active.container.remove();
  active = null;
});

function render(ui: React.ReactElement) {
  const container = document.createElement("div");
  document.body.appendChild(container);
  const root = createRoot(container);
  flushSync(() => root.render(ui));
  active = { root, container };
  return container;
}

const literalDescriptor: StudioExpressionDescriptor = { type: "Literal", displayName: "Literal", editingMode: "literal" };

const visibleVariables: VisibleVariableView[] = [
  { referenceKey: "counter", name: "Counter", scopeId: "workflow", isWorkflowScope: true },
  { referenceKey: "row", name: "Row", scopeId: "container-1", isWorkflowScope: false }
];

function descriptorFor(activity: typeof setVariableActivity): StudioActivityDescriptor {
  return {
    typeName: activity.activityTypeKey,
    name: activity.activityTypeKey.split(".").at(-1) ?? activity.activityTypeKey,
    displayName: activity.displayName,
    inputs: activity.inputs as StudioActivityDescriptor["inputs"],
    outputs: [],
    ports: []
  };
}

function inspector(activity: typeof setVariableActivity, node: ActivityNode, onChange = vi.fn(), variables = visibleVariables) {
  return (
    <IntrinsicInspector
      intrinsic={readIntrinsicDescriptor(activity)!}
      activity={node}
      descriptor={descriptorFor(activity)}
      editors={builtInPropertyEditors}
      expressionEditors={[]}
      expressionDescriptors={[literalDescriptor]}
      expressionDescriptorStatus="ready"
      descriptorStatus="ready"
      visibleVariables={variables}
      scopeStatus="ready"
      onChange={onChange}
    />
  );
}

function renderInspector(activity: typeof setVariableActivity, node: ActivityNode, onChange = vi.fn()) {
  const container = render(
    inspector(activity, node, onChange)
  );
  return { container, onChange };
}

it.each([["Set Variable", setVariableActivity], ["Set Output", setOutputActivity]])("lets a reader of %s change nothing", (_name, activity) => {
  const container = render(React.cloneElement(inspector(activity, createActivityNode(activity, "node-1")), { readOnly: true }));
  const controls = [...container.querySelectorAll<HTMLInputElement>("select, input, textarea")];
  expect(controls.length).toBeGreaterThan(1);
  expect(controls.filter(control => !control.disabled && !control.readOnly)).toEqual([]);
});

function openValueConversion(container: HTMLElement) {
  const row = container.querySelector<HTMLElement>('[role="group"][aria-label="Value property"]')!;
  chooseFieldAction(row, "Show conversion");
  return row;
}

function expectedType(container: HTMLElement) {
  return container.querySelector(".wf-conversion-expected-type")?.textContent;
}

describe("IntrinsicInspector", () => {
  it("renders the selected variable's current type and updates it after declaration or target changes", () => {
    const node: ActivityNode = {
      ...createActivityNode(setVariableActivity, "set-typed"),
      intrinsic: { kind: "Set", valueType: { alias: "Any", collectionKind: "Single" }, variable: { referenceKey: "counter", declaringScopeId: "workflow" } }
    };
    const variables = visibleVariables.map(variable => ({ ...variable, type: { alias: "Int32", collectionKind: "Single" as const } }));
    const container = render(inspector(setVariableActivity, node, vi.fn(), variables));
    openValueConversion(container);
    expect(expectedType(container)).toBe("Expected type: Int32");
    expect(container.querySelector('input[inputmode="numeric"]')).not.toBeNull();

    const changed = variables.map(variable => ({ ...variable, type: { alias: variable.scopeId === "workflow" ? "Boolean" : "String", collectionKind: "Single" as const } }));
    flushSync(() => active!.root.render(inspector(setVariableActivity, node, vi.fn(), changed)));
    expect(expectedType(container)).toBe("Expected type: Boolean");
    expect(container.querySelector('input[type="checkbox"]')).not.toBeNull();
    expect(container.querySelector('input[inputmode="numeric"]')).toBeNull();

    const retargeted: ActivityNode = { ...node, intrinsic: { ...node.intrinsic!, variable: { referenceKey: "row", declaringScopeId: "container-1" } } };
    flushSync(() => active!.root.render(inspector(setVariableActivity, retargeted, vi.fn(), changed)));
    expect(expectedType(container)).toBe("Expected type: String");
    expect(container.querySelector('input[type="text"]')).not.toBeNull();
    expect(container.querySelector('input[type="checkbox"]')).toBeNull();
  });

  it("matches the declaration by scope when keys and names are shadowed", () => {
    const node: ActivityNode = {
      ...createActivityNode(setVariableActivity, "set-scoped"),
      intrinsic: { kind: "Set", valueType: { alias: "Any", collectionKind: "Single" }, variable: { referenceKey: "counter", declaringScopeId: "container-1" } }
    };
    const variables = [
      { ...visibleVariables[0], type: { alias: "Int32", collectionKind: "Single" as const } },
      { ...visibleVariables[0], scopeId: "container-1", isWorkflowScope: false, type: { alias: "Boolean", collectionKind: "Single" as const } }
    ];
    const container = render(inspector(setVariableActivity, node, vi.fn(), variables));

    expect(expectedType(openValueConversion(container))).toBe("Expected type: Boolean");
  });

  it("renders a variable-target picker and hides the variable pseudo-input from the properties panel", () => {
    const node = createActivityNode(setVariableActivity, "set-1");
    const { container } = renderInspector(setVariableActivity, node);

    const picker = container.querySelector<HTMLSelectElement>(".wf-intrinsic-variable select");
    expect(picker).not.toBeNull();
    expect([...picker!.options].map(option => option.textContent)).toEqual([
      "Select a variable…",
      "Counter · workflow",
      "Row · container"
    ]);

    // The value input renders in the properties panel; the "variable" pseudo-input does NOT (it is
    // authored by the picker instead), so "Variable" appears exactly once — as the picker label.
    const labels = [...container.querySelectorAll("label")].map(label => label.textContent);
    expect(labels.filter(label => label === "Variable")).toHaveLength(1);
    expect(labels).toContain("Value");
  });

  it("writes the selected variable onto the intrinsic block", () => {
    const node = createActivityNode(setVariableActivity, "set-1");
    const { container, onChange } = renderInspector(setVariableActivity, node);

    const picker = container.querySelector<HTMLSelectElement>(".wf-intrinsic-variable select")!;
    picker.value = "container-1::row";
    flushSync(() => picker.dispatchEvent(new Event("change", { bubbles: true })));

    expect(onChange).toHaveBeenCalledWith(expect.objectContaining({
      nodeId: "set-1",
      intrinsic: expect.objectContaining({
        kind: "Set",
        variable: { referenceKey: "row", declaringScopeId: "container-1" }
      })
    }));
  });

  it("reflects the currently authored variable target in the picker", () => {
    const node: ActivityNode = {
      ...createActivityNode(setVariableActivity, "set-1"),
      intrinsic: {
        kind: "Set",
        valueType: { alias: "Any", collectionKind: "Single" },
        variable: { referenceKey: "counter", declaringScopeId: "workflow" }
      }
    };
    const { container } = renderInspector(setVariableActivity, node);
    expect(container.querySelector<HTMLSelectElement>(".wf-intrinsic-variable select")!.value).toBe("workflow::counter");
  });

  it("uses the selected output's declared JSON type for compatible variable editing", () => {
    const node = { ...createActivityNode(setOutputActivity, "json-output"), name: { typeName: "String", expression: { type: "Literal", value: "ReviewData" } } };
    const container = render(<IntrinsicInspector intrinsic={readIntrinsicDescriptor(setOutputActivity)!} activity={node}
      descriptor={descriptorFor(setOutputActivity)} editors={builtInPropertyEditors} expressionEditors={[]}
      expressionDescriptors={[literalDescriptor]} expressionDescriptorStatus="ready" descriptorStatus="ready"
      visibleVariables={[]} scopeStatus="ready" workflowState={{ outputs: [{ name: "ReviewData", type: { alias: "System.Text.Json.JsonElement", collectionKind: "Single" } }] }} onChange={vi.fn()} />);
    expect(expectedType(openValueConversion(container))).toBe("Expected type: JSON");
  });

  it("reads unsaved draft output additions and flags renamed or removed selections without changing them", () => {
    const node = createActivityNode(setOutputActivity, "out-draft");
    const onChange = vi.fn();
    const renderState = (outputs: unknown[], current = node) => <IntrinsicInspector
      intrinsic={readIntrinsicDescriptor(setOutputActivity)!} activity={current} descriptor={descriptorFor(setOutputActivity)}
      editors={builtInPropertyEditors} expressionEditors={[]} expressionDescriptors={[literalDescriptor]}
      expressionDescriptorStatus="ready" descriptorStatus="ready" visibleVariables={[]} scopeStatus="ready"
      workflowState={{ outputs }} onChange={onChange} />;
    const container = render(renderState([]));
    expect(container.querySelector<HTMLSelectElement>(".wf-property-row select")!.disabled).toBe(true);
    expect(container.textContent).toContain("Add an output");
    flushSync(() => active!.root.render(renderState([{ name: "ReviewData" }])));
    let picker = container.querySelector<HTMLSelectElement>(".wf-property-row select")!;
    expect(picker.disabled).toBe(false);
    flushSync(() => { picker.value = "ReviewData"; picker.dispatchEvent(new Event("change", { bubbles: true })); });
    const changed = onChange.mock.calls.at(-1)![0] as ActivityNode;
    expect(changed.name).toMatchObject({ expression: { type: "Literal", value: "ReviewData" } });
    flushSync(() => active!.root.render(renderState([{ name: "Renamed", type: { alias: "System.Text.Json.JsonElement", collectionKind: "Single" } }], changed)));
    picker = container.querySelector<HTMLSelectElement>(".wf-property-row select")!;
    expect(picker.value).toBe("ReviewData"); expect(picker.getAttribute("aria-invalid")).toBe("true");
    expect(container.textContent).toContain("renamed or removed");
    // The missing output is a visible field error, not only aria-invalid: the shared field's error state and message.
    const expectFieldError = (text: string) => {
      const field = container.querySelector<HTMLElement>(".wf-property-row.studio-field")!;
      const select = field.querySelector<HTMLSelectElement>("select")!;
      expect(field.dataset.invalid).toBe("true");
      const message = field.querySelector<HTMLElement>(":scope > .studio-field-error")!;
      expect(message.getAttribute("role")).toBe("alert");
      expect(message.textContent).toBe(text);
      expect(select.getAttribute("aria-describedby")?.split(" ")).toContain(message.id);
    };
    expectFieldError("This output is no longer defined. Select its current name.");
    flushSync(() => active!.root.render(renderState([], changed)));
    expect(container.querySelector<HTMLSelectElement>(".wf-property-row select")!.disabled).toBe(true);
    expectFieldError("This output is no longer defined. Add an output in this editor's Outputs tab, then select it here.");
    flushSync(() => active!.root.render(renderState([{ name: "ReviewData" }], changed)));
    const valid = container.querySelector<HTMLElement>(".wf-property-row.studio-field")!;
    expect(valid.dataset.invalid).toBe("false");
    expect(valid.querySelector(".studio-field-error")).toBeNull();
    expect(valid.querySelector(":scope > .studio-field-hint")!.textContent).toBe("Assign a value to an output declared in this draft.");
    expect(onChange).toHaveBeenCalledTimes(1);
  });

  it("keeps a populated output target read-only", () => {
    const node = { ...createActivityNode(setOutputActivity, "readonly-output"), name: { typeName: "String", expression: { type: "Literal", value: "Sum" } } };
    const onChange = vi.fn();
    const container = render(<IntrinsicInspector intrinsic={readIntrinsicDescriptor(setOutputActivity)!} activity={node}
      descriptor={descriptorFor(setOutputActivity)} editors={builtInPropertyEditors} expressionEditors={[]}
      expressionDescriptors={[literalDescriptor]} expressionDescriptorStatus="ready" descriptorStatus="ready"
      visibleVariables={[]} scopeStatus="ready" workflowState={{ outputs: [{ name: "Sum", type: { alias: "Double", collectionKind: "Single" } }] }} readOnly onChange={onChange} />);
    const picker = container.querySelector<HTMLSelectElement>(".wf-property-row select")!;
    expect(picker.value).toBe("Sum"); expect(picker.disabled).toBe(true);
    expect(expectedType(openValueConversion(container))).toBe("Expected type: Double");
    expect(onChange).not.toHaveBeenCalled();
  });

  it("shows no variable picker for Set Output and renders its name + value inputs", () => {
    const node = createActivityNode(setOutputActivity, "out-1");
    const { container } = renderInspector(setOutputActivity, node);

    expect(container.querySelector(".wf-intrinsic-variable")).toBeNull();
    const labels = [...container.querySelectorAll("label")].map(label => label.textContent);
    expect(labels).toContain("Output Name");
    expect(labels).toContain("Value");
  });
});
