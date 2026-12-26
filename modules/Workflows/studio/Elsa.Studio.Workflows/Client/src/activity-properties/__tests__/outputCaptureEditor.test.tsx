import React from "react";
import { flushSync } from "react-dom";
import { createRoot, type Root } from "react-dom/client";
import { afterEach, describe, expect, it, vi } from "vitest";
import type { StudioActivityDescriptor, StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import { ActivityOutputsPanel } from "../ActivityOutputsPanel";
import { canonicalizeStateForWire } from "../../workflow-model/activityInputWire";
import { InspectorPanel } from "../InspectorPanel";
import type { ActivityNode, VisibleVariableView } from "../../workflow-model/workflowTypes";
import { chooseFieldAction } from "../../__tests__/fieldMenu";
import { fieldMenuTrigger } from "../FieldMenu";

let active: { root: Root; container: HTMLElement } | null = null;

afterEach(() => {
  if (!active) return;
  flushSync(() => active!.root.unmount());
  active.container.remove();
  active = null;
  vi.unstubAllGlobals();
});

function stubResizeObserver() {
  vi.stubGlobal("ResizeObserver", class {
    observe() {}
    disconnect() {}
  });
}

async function nextFrame() {
  await new Promise<void>(resolve => requestAnimationFrame(() => resolve()));
}

function render(ui: React.ReactElement) {
  const container = document.createElement("div");
  document.body.appendChild(container);
  const root = createRoot(container);
  flushSync(() => root.render(ui));
  active = { root, container };
  return container;
}

function change(el: HTMLSelectElement, value: string) {
  el.value = value;
  flushSync(() => el.dispatchEvent(new Event("change", { bubbles: true })));
}

function click(el: Element) {
  flushSync(() => el.dispatchEvent(new MouseEvent("click", { bubbles: true })));
}

const readLineNode: ActivityNode = {
  nodeId: "read-1",
  activityVersionId: "activity-read-line-v1",
  inputs: [],
  outputs: []
};

const visibleVariables: VisibleVariableView[] = [
  { referenceKey: "line", name: "Line", scopeId: "workflow", isWorkflowScope: true },
  { referenceKey: "row", name: "Row", scopeId: "container-1", isWorkflowScope: false }
];

function descriptor(overrides: Partial<StudioActivityDescriptor> = {}): StudioActivityDescriptor {
  return {
    typeName: "Elsa.ReadLine",
    inputs: [],
    outputs: [
      { name: "Result", typeName: "System.String", description: "The line that was read." },
      { name: "Hidden", typeName: "System.Int32", isBrowsable: false }
    ],
    ports: [],
    ...overrides
  };
}

function panel(node: ActivityNode, onChange: ReturnType<typeof vi.fn>, overrides: Partial<React.ComponentProps<typeof InspectorPanel>> = {}) {
  return (
    <InspectorPanel
      context={{} as StudioEndpointContext}
      selectedNode={node}
      selectedNodeLabel="Read Line"
      selectedActivityType="Elsa.ReadLine"
      selectedDescriptor={descriptor()}
      selectedNodeAvailability={null}
      selectedSlots={[]}
      catalog={[]}
      catalogByVersion={new Map()}
      selectedSupportsScopedVariables={false}
      propertyEditors={[]}
      expressionEditors={[]}
      expressionDescriptors={[]}
      expressionDescriptorStatus="ready"
      descriptorStatus="ready"
      onRetryExpressionDescriptors={() => undefined}
      scopedVariableAnalysis={{ visibleVariables, shadowingWarnings: [], status: "ready" }}
      activeTabId="outputs"
      onActiveTabChange={() => undefined}
      onSelectedActivityChange={onChange}
      onEnterSlot={vi.fn()}
      onReplaceSlotActivity={vi.fn()}
      {...overrides}
    />
  );
}

function outputSelect(container: HTMLElement) {
  return container.querySelector<HTMLSelectElement>(".wf-outputs .wf-output-row .wf-variable-picker select")!;
}

describe("ActivityOutputsPanel capture editor", () => {
  it("can hide its section heading when it is presented inside an Inspector tab", () => {
    const container = render(
      <ActivityOutputsPanel
        descriptor={descriptor()}
        activity={readLineNode}
        context={{} as StudioEndpointContext}
        visibleVariables={visibleVariables}
        scopeStatus="ready"
        showHeading={false}
        onChange={vi.fn()}
      />
    );

    expect(container.querySelector(".wf-section-label")).toBeNull();
    expect(container.querySelectorAll(".wf-output-row")).toHaveLength(1);
  });

  it("can render a caller-provided empty state when the activity exposes no outputs", () => {
    const container = render(
      <ActivityOutputsPanel
        descriptor={descriptor({ outputs: [] })}
        activity={readLineNode}
        context={{} as StudioEndpointContext}
        visibleVariables={visibleVariables}
        scopeStatus="ready"
        emptyLabel="This activity has no outputs."
        onChange={vi.fn()}
      />
    );

    expect(container.textContent).toContain("This activity has no outputs.");
  });

  it("renders a workflow-scope-only capture picker for each browsable output", () => {
    const container = render(panel(readLineNode, vi.fn()));

    expect(container.querySelectorAll(".wf-outputs .wf-output-row").length).toBe(1);
    expect(container.textContent).toContain("Result");
    expect(container.textContent).not.toContain("Hidden");

    // v1 offers workflow-scope variables only — the container-scoped "Row" is filtered out.
    const options = [...outputSelect(container).options].map(option => option.textContent);
    expect(options).toEqual(["Select a variable…", "Line · workflow"]);
  });

  it("writes a workflow-scope capture onto the node when a variable is selected", () => {
    const onChange = vi.fn();
    const container = render(panel(readLineNode, onChange));

    change(outputSelect(container), "workflow::line");

    expect(onChange).toHaveBeenCalledWith(expect.objectContaining({
      nodeId: "read-1",
      Result: { target: { referenceKey: "line", declaringScopeId: "workflow" } }
    }));
  });

  it("uses an output's stable referenceKey when its name differs and migrates a legacy name-keyed capture", () => {
    const onChange = vi.fn();
    const outputDescriptor = descriptor({
      outputs: [{ name: "Sum", referenceKey: "sum", typeName: "System.Int32" }]
    });
    const scopedVariableAnalysis = {
      visibleVariables: [...visibleVariables, { referenceKey: "other", name: "Other", scopeId: "workflow", isWorkflowScope: true }],
      shadowingWarnings: [],
      status: "ready" as const
    };
    const node: ActivityNode = {
      ...readLineNode,
      Sum: { target: { referenceKey: "line", declaringScopeId: "workflow" } }
    };
    const overrides = { selectedDescriptor: outputDescriptor, scopedVariableAnalysis };
    const container = render(panel(node, onChange, overrides));

    const select = outputSelect(container);
    expect(select.value).toBe("workflow::line");
    change(select, "workflow::other");

    const written = onChange.mock.calls[0][0] as ActivityNode;
    expect(written.sum).toEqual({ target: { referenceKey: "other", declaringScopeId: "workflow" } });
    expect(written).not.toHaveProperty("Sum");
    expect(canonicalizeStateForWire({ rootActivity: written }).rootActivity?.outputs).toEqual([{
      referenceKey: "sum",
      value: { value: { referenceKey: "other", declaringScopeId: "workflow" }, expressionType: "Variable" }
    }]);

    flushSync(() => active!.root.render(panel(written, onChange, overrides)));
    change(outputSelect(container), "");
    const cleared = onChange.mock.calls[1][0] as ActivityNode;
    expect(cleared).not.toHaveProperty("Sum");
    expect(cleared).not.toHaveProperty("sum");
  });

  it("preserves a non-capture property that matches an output name when setting or clearing a capture", () => {
    const onChange = vi.fn();
    const outputDescriptor = descriptor({
      outputs: [{ name: "Sum", referenceKey: "sum", typeName: "System.Int32" }]
    });
    const node: ActivityNode = { ...readLineNode, Sum: "keep me" };
    const overrides = { selectedDescriptor: outputDescriptor };
    const container = render(panel(node, onChange, overrides));

    change(outputSelect(container), "workflow::line");
    const written = onChange.mock.calls[0][0] as ActivityNode;
    expect(written.sum).toEqual({ target: { referenceKey: "line", declaringScopeId: "workflow" } });
    expect(written.Sum).toBe("keep me");

    flushSync(() => active!.root.render(panel(written, onChange, overrides)));
    change(outputSelect(container), "");
    const cleared = onChange.mock.calls[1][0] as ActivityNode;
    expect(cleared).not.toHaveProperty("sum");
    expect(cleared.Sum).toBe("keep me");
  });

  it("reflects an authored capture in the picker and clears it on empty selection", () => {
    const onChange = vi.fn();
    const node: ActivityNode = { ...readLineNode, Result: { target: { referenceKey: "line", declaringScopeId: "workflow" } } };
    const container = render(panel(node, onChange));

    expect(outputSelect(container).value).toBe("workflow::line");

    change(outputSelect(container), "");
    const written = onChange.mock.calls[0][0] as ActivityNode;
    expect("Result" in written).toBe(false);
  });

  it("hides the conversion control until a variable is captured", () => {
    const container = render(panel(readLineNode, vi.fn()));
    expect(fieldMenuTrigger(container.querySelector(".wf-output-row"))).toBeNull();
  });

  it("shows the conversion control once a variable is captured and writes the chosen mode", async () => {
    stubResizeObserver();
    const onChange = vi.fn();
    const node: ActivityNode = { ...readLineNode, Result: { target: { referenceKey: "line", declaringScopeId: "workflow" } } };
    const container = render(panel(node, onChange));

    chooseFieldAction(container.querySelector(".wf-output-row")!, "Show conversion");

    const trigger = container.querySelector<HTMLButtonElement>(".wf-output-row .wf-conversion-control .wf-syntax-picker-trigger")!;
    expect(trigger).toBeTruthy();
    flushSync(() => trigger.click());
    await nextFrame();

    // The mode listbox portals to document.body.
    const jsonOption = [...document.body.querySelectorAll<HTMLButtonElement>("[role='option']")]
      .find(option => option.textContent?.startsWith("JSON"))!;
    expect(jsonOption).toBeDefined();
    flushSync(() => jsonOption.click());

    expect(onChange).toHaveBeenCalledWith(expect.objectContaining({
      Result: { target: { referenceKey: "line", declaringScopeId: "workflow" }, conversion: { mode: "json" } }
    }));
  });

  it("marks a captured output as sensitive", () => {
    const onChange = vi.fn();
    const target = { referenceKey: "line", declaringScopeId: "workflow" };
    const container = render(panel({ ...readLineNode, Result: { target } }, onChange));

    chooseFieldAction(container.querySelector(".wf-output-row")!, "Mark as sensitive");

    expect(onChange).toHaveBeenCalledWith(expect.objectContaining({ Result: { target, argumentExtras: { isSensitive: true } } }));
  });

  it("renders no capture picker when the activity exposes no outputs", () => {
    const container = render(panel(readLineNode, vi.fn(), { selectedDescriptor: descriptor({ outputs: [] }) }));
    expect(container.querySelector(".wf-outputs")).toBeNull();
  });
});
