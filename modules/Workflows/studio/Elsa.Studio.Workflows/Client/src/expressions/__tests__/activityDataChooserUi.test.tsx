import React from "react";
import { flushSync } from "react-dom";
import { createRoot, type Root } from "react-dom/client";
import { afterEach, describe, expect, it, vi } from "vitest";
import { authSessionEndedEvent } from "@elsa-workflows/studio-sdk";
import { StudioField } from "@elsa-workflows/studio-ui";
import type {
  StudioActivityDescriptor,
  StudioActivityInputDescriptor,
  StudioActivityPropertyEditorContribution,
  StudioExpressionDescriptor
} from "@elsa-workflows/studio-sdk";
import { ActivityPropertiesPanel } from "../../activity-properties/ActivityPropertiesPanel";
import { ActivityDataBrowser } from "../ActivityDataChooser";
import { activityDataMemberReferenceContribution, activityResultReferenceContribution } from "../activityResultReferenceContribution";
import { offersActivityData, type ActivityDataSelectionHost, type ActivityDataInputFinding } from "../activityDataSelection";
import type { ActivityDataContextResult, ActivityDataShape, ActivityDataSourceFacts, ActivityDataSourceQuery, ActivityDataTarget } from "../activityDataSelectionApi";
import type { ActivityNode } from "../../workflow-model/workflowTypes";
import { chooseFieldAction, fieldAction } from "../../__tests__/fieldMenu";
import { fieldMenuTrigger } from "../../activity-properties/FieldMenu";

// Choose data at an ordinary activity input (spec 1215 T020/T021/T023, whole outputs): the panel stores the server's
// binding unchanged as one edit, explains what cannot be chosen and keeps every protected input's own contract.

const descriptors: StudioExpressionDescriptor[] = [
  { type: "Literal", displayName: "Literal", editingMode: "literal" },
  { type: "JavaScript", displayName: "JavaScript", editingMode: "text" },
  { type: "Variable", displayName: "Variable", editingMode: "reference" }
];

const textEditor: StudioActivityPropertyEditorContribution = {
  // The host's general single-line editor identity: an input it edits offers Choose data.
  id: "studio.property.singleline",
  supports: descriptor => descriptor.uiHint !== "multiline" && !descriptor.uiHint?.startsWith("module-"),
  component: ({ descriptor, value, disabled, onChange }) => (
    <input aria-label={descriptor.name} value={String(value ?? "")} disabled={disabled} onChange={event => onChange(event.target.value)} />
  )
};

const multilineEditor: StudioActivityPropertyEditorContribution = {
  id: "studio.property.multiline",
  presentsField: true,
  supports: descriptor => descriptor.uiHint === "multiline",
  component: ({ descriptor, value, disabled, onChange }) => (
    <StudioField label={descriptor.displayName || descriptor.name}>
      <textarea value={String(value ?? "")} disabled={disabled} onChange={event => onChange(event.target.value)} />
    </StudioField>
  )
};

// A module-owned control, such as a compensation target or user-task assignee picker, keeps its own source contract.
const moduleEditor: StudioActivityPropertyEditorContribution = {
  id: "test.module-assignee",
  supports: descriptor => descriptor.uiHint === "module-assignee",
  component: ({ descriptor }) => <select aria-label={descriptor.name} />
};

const customerBinding = { expressionType: "ActivityResult", value: { producerNodeId: "get-customer", projectionKey: "$result", isOptional: false } };
const orderBinding = { expressionType: "ActivityResult", value: { producerNodeId: "get-order", projectionKey: "$result", isOptional: false } };

const sources: ActivityDataSourceFacts[] = [
  source("activity:get-customer:$result", customerBinding, null, "Customer"),
  source("activity:get-order:$result", orderBinding, null, null),
  source("activity:loop-step:$result", null, "EarlierProducerRun", null),
  // Another role the server reports: the activity-output chooser leaves it to its own reference editor.
  { id: "input:order-id", displayName: "Order ID", binding: { expressionType: "Input", value: { referenceKey: "order-id" } },
    reasonCode: null, availability: "definite", activityResultSource: null, type: null }
];

function source(id: string, binding: ActivityDataSourceFacts["binding"], reasonCode: string | null, alias: string | null): ActivityDataSourceFacts {
  const producerNodeId = id.split(":")[1]!;
  return {
    id,
    displayName: producerNodeId,
    binding,
    reasonCode,
    availability: reasonCode ? "definite" : "definite",
    activityResultSource: { producerNodeId, projectionKey: "$result" },
    type: alias ? { alias, collectionKind: "Single" } : null
  };
}

function answer(state: ActivityDataContextResult["state"], overrides: Partial<ActivityDataContextResult> = {}): ActivityDataContextResult {
  return { state, code: null, documentRevision: "rev-1", baseRevision: "base-1", target: null, sources: [], hasMoreSources: false, ...overrides };
}

const labels: Record<string, string> = { "get-customer": "Get customer", "get-order": "Get order", "loop-step": "Loop step" };

function host(overrides: Partial<ActivityDataSelectionHost> = {}): ActivityDataSelectionHost & { requests: ActivityDataTarget[] } {
  const requests: ActivityDataTarget[] = [];
  return {
    documentRevision: "rev-1",
    baseRevision: "base-1",
    requests,
    saving: false,
    requestSources: vi.fn(async (target: ActivityDataTarget, _signal: AbortSignal, _skip: number) => {
      requests.push(target);
      return answer("supported", { sources });
    }),
    describeActivity: nodeId => labels[nodeId] ? { label: labels[nodeId], outputLabels: {} } : null,
    revealActivity: vi.fn(),
    findingsFor: () => [],
    ...overrides
  };
}

let mounted: { root: Root; container: HTMLElement } | null = null;
let setHost: (next: ActivityDataSelectionHost | null) => void = () => undefined;
let setActivity: (next: ActivityNode) => void = () => undefined;
let setReadOnly: (next: boolean) => void = () => undefined;

afterEach(() => {
  if (mounted) {
    const current = mounted;
    flushSync(() => current.root.unmount());
    current.container.remove();
    mounted = null;
  }
  vi.unstubAllGlobals();
});

function input(name: string, overrides: Partial<StudioActivityInputDescriptor> = {}): StudioActivityInputDescriptor {
  return { name, displayName: name, referenceKey: name.charAt(0).toLowerCase() + name.slice(1), typeName: "System.String", isWrapped: true, ...overrides };
}

function render(options: {
  inputs?: StudioActivityInputDescriptor[];
  activity?: ActivityNode;
  dataHost?: ActivityDataSelectionHost | null;
  readOnly?: boolean;
  onChange?(activity: ActivityNode): void;
} = {}) {
  const container = document.createElement("div");
  container.className = "wf-tokens";
  document.body.appendChild(container);
  const root = createRoot(container);
  const descriptor: StudioActivityDescriptor = {
    typeName: "CreateInvoice",
    inputs: options.inputs ?? [input("CustomerId", { displayName: "Customer ID" })],
    outputs: [],
    ports: []
  };
  function Harness() {
    const [current, setCurrent] = React.useState<ActivityNode>(options.activity ?? { nodeId: "node-1", activityVersionId: "invoice-1", inputs: [], outputs: [] });
    const [dataHost, setDataHost] = React.useState<ActivityDataSelectionHost | null>(options.dataHost === undefined ? host() : options.dataHost);
    const [readOnly, updateReadOnly] = React.useState(options.readOnly ?? false);
    setReadOnly = updateReadOnly;
    setHost = setDataHost;
    setActivity = setCurrent;
    return (
      <ActivityPropertiesPanel
        activity={current}
        descriptor={descriptor}
        editors={[textEditor, multilineEditor, moduleEditor]}
        expressionEditors={[activityResultReferenceContribution, activityDataMemberReferenceContribution]}
        expressionDescriptors={descriptors}
        expressionDescriptorStatus="ready"
        descriptorStatus="ready"
        visibleVariables={[]}
        scopeStatus="ready"
        readOnly={readOnly}
        activityDataSelection={dataHost}
        onChange={next => {
          options.onChange?.(next);
          setCurrent(next);
        }}
      />
    );
  }
  flushSync(() => root.render(<Harness />));
  mounted = { root, container };
  return container;
}

async function settle() {
  await new Promise<void>(resolve => requestAnimationFrame(() => resolve()));
  await Promise.resolve();
}

const chooseData = (container: HTMLElement) => fieldAction(container, "Choose data");

function options() {
  return [...document.querySelectorAll<HTMLButtonElement>(".wf-data-chooser [role='option']")];
}

function option(label: string, group: string) {
  return options().find(candidate =>
    candidate.closest("[role='group']")?.querySelector(".wf-data-chooser-group-label")?.textContent === group &&
    candidate.querySelector(".wf-data-chooser-option-label")?.textContent === label);
}

async function openChooser(container: HTMLElement) {
  chooseFieldAction(container, "Choose data");
  await vi.waitFor(() => expect(document.querySelector(".wf-data-chooser")).not.toBeNull());
}

function chooser() {
  return document.querySelector<HTMLElement>(".wf-data-chooser-panel");
}

describe("Choose data for an activity input", () => {
  it("closes when the menu of its field is pressed", async () => {
    const container = render();
    await openChooser(container);
    flushSync(() => fieldMenuTrigger(container)!.dispatchEvent(new MouseEvent("pointerdown", { bubbles: true })));
    expect(document.querySelector(".wf-data-chooser")).toBeNull();
  });

  it("stores the server's binding unchanged as one edit on an untouched input", async () => {
    const changes: ActivityNode[] = [];
    const dataHost = host();
    const container = render({ dataHost, onChange: next => changes.push(next) });

    expect(fieldMenuTrigger(container)?.getAttribute("aria-label")).toBe("Options for Customer ID");
    await openChooser(container);
    await vi.waitFor(() => expect(option("Whole output", "Get customer")).toBeDefined());
    expect(dataHost.requests).toEqual([{ nodeId: "node-1", inputKey: "customerId" }]);
    // Only activity outputs are offered; the reported workflow input keeps its own editor.
    expect(chooser()?.textContent).not.toContain("Order ID");

    flushSync(() => option("Whole output", "Get customer")!.click());

    expect(changes).toHaveLength(1);
    const stored = changes[0]!.customerId as { expression: { type: string; value: unknown } };
    expect(stored.expression.type).toBe("ActivityResult");
    expect(stored.expression.value).toBe(customerBinding.value);
    expect(stored.expression.value).toEqual({ producerNodeId: "get-customer", projectionKey: "$result", isOptional: false });
    expect(document.querySelector(".wf-data-chooser")).toBeNull();
    await settle();
    expect(container.querySelector(".wf-data-reference-source")?.textContent).toBe("Source: Get customer › , Whole output");
    expect(document.activeElement).toBe(container.querySelector(".wf-data-reference-replace"));
    // The stored binding asks for its own conversion preview without saving or listing sources again.
    expect(dataHost.requestSources).toHaveBeenLastCalledWith(
      { nodeId: "node-1", inputKey: "customerId" }, expect.any(AbortSignal), 0, { previewBindingConversion: true });
  });

  it("keeps BPMN element identity out of the selected activity output and Go to request", async () => {
    const binding = { expressionType: "ActivityResult", value: { producerNodeId: "producer-activity", projectionKey: "$result", isOptional: false } };
    const offered = source("activity:producer-activity:$result", binding, null, "Customer");
    const dataHost = host({
      describeActivity: nodeId => nodeId === "producer-activity" ? { label: "Load customer", outputLabels: {} } : null
    });
    dataHost.requestSources = vi.fn(async (target: ActivityDataTarget) => {
      dataHost.requests.push(target);
      return answer("supported", { sources: [offered] });
    });
    const changes: ActivityNode[] = [];
    const container = render({
      activity: { nodeId: "consumer-activity", activityVersionId: "invoice-1", inputs: [], outputs: [] },
      dataHost,
      onChange: next => changes.push(next)
    });

    await openChooser(container);
    await vi.waitFor(() => expect(option("Whole output", "Load customer")).toBeDefined());
    expect(dataHost.requests[0]).toEqual({ nodeId: "consumer-activity", inputKey: "customerId" });
    flushSync(() => option("Whole output", "Load customer")!.click());

    const stored = changes[0]!.customerId as { expression: { type: string; value: unknown } };
    expect(stored.expression.value).toEqual(binding.value);
    expect(JSON.stringify(stored.expression.value)).not.toContain("producer-element");
    await settle();
    const goTo = [...container.querySelectorAll<HTMLButtonElement>(".wf-data-reference-actions button")]
      .find(button => button.textContent?.includes("Go to"))!;
    flushSync(() => goTo.click());
    expect(dataHost.revealActivity).toHaveBeenCalledWith("producer-activity");
  });

  it("says a reason shared by all of a producer's outputs once, and keeps differing reasons on their rows", async () => {
    const loop = (projectionKey: string, reasonCode: string): ActivityDataSourceFacts => ({
      ...source(`activity:loop-step:${projectionKey}`, null, reasonCode, null),
      activityResultSource: { producerNodeId: "loop-step", projectionKey }
    });
    const mixed = (projectionKey: string, reasonCode: string): ActivityDataSourceFacts => ({
      ...source(`activity:get-order:${projectionKey}`, null, reasonCode, null),
      activityResultSource: { producerNodeId: "get-order", projectionKey }
    });
    const container = render({ dataHost: host({ requestSources: vi.fn(async () => answer("supported", { sources: [
      loop("Line", "EarlierProducerRun"), loop("Count", "EarlierProducerRun"),
      mixed("$result", "NoTypedResult"), mixed("Total", "ConditionalOccurrence")
    ] })) }) });
    await openChooser(container);
    await vi.waitFor(() => expect(option("Line", "Loop step")).toBeDefined());

    const loopGroup = option("Line", "Loop step")!.closest("[role='group']")!;
    const shared = loopGroup.querySelector<HTMLElement>(".wf-data-chooser-group-reason")!;
    expect(shared.textContent).toContain("more than once");
    expect(loopGroup.querySelectorAll("[role='option'] small")).toHaveLength(0);
    for (const blocked of loopGroup.querySelectorAll("[role='option']")) {
      expect(blocked.getAttribute("aria-disabled")).toBe("true");
      expect(blocked.getAttribute("aria-describedby")).toBe(shared.id);
    }

    const orderGroup = option("Whole output", "Get order")!.closest("[role='group']")!;
    expect(orderGroup.querySelector(".wf-data-chooser-group-reason")).toBeNull();
    const rowReasons = [...orderGroup.querySelectorAll("[role='option']")].map(row =>
      document.getElementById(row.getAttribute("aria-describedby")!)?.textContent);
    expect(rowReasons).toHaveLength(2);
    expect(rowReasons[0]).toContain("doesn't produce a whole output");
    expect(rowReasons[1]).toContain("runs on only some paths");
  });

  it("shows sources that can't be chosen with their reason and never selects them", async () => {
    const changes: ActivityNode[] = [];
    const container = render({ onChange: next => changes.push(next) });
    await openChooser(container);
    await vi.waitFor(() => expect(option("Whole output", "Loop step")).toBeDefined());

    const blocked = option("Whole output", "Loop step")!;
    expect(blocked.getAttribute("aria-disabled")).toBe("true");
    const reason = document.getElementById(blocked.getAttribute("aria-describedby")!);
    expect(reason?.textContent).toContain("more than once");
    flushSync(() => blocked.click());
    flushSync(() => blocked.dispatchEvent(new KeyboardEvent("keydown", { key: "Enter", bubbles: true })));
    expect(changes).toHaveLength(0);
    expect(document.querySelector(".wf-data-chooser")).not.toBeNull();
  });

  it("keeps two activities with the same name distinguishable by their identity", async () => {
    const changes: ActivityNode[] = [];
    const container = render({
      onChange: next => changes.push(next),
      dataHost: host({ describeActivity: nodeId => labels[nodeId] ? { label: "Timer", outputLabels: {} } : null })
    });
    await openChooser(container);
    await vi.waitFor(() => expect(document.querySelectorAll(".wf-data-chooser-group-label")).toHaveLength(3));
    expect([...document.querySelectorAll(".wf-data-chooser-group-label")].map(label => label.textContent))
      .toEqual(["Timer · get-customer", "Timer · get-order", "Timer · loop-step"]);
    const order = document.querySelector<HTMLElement>("[role='group'][aria-labelledby]:nth-child(2) [role='option']")!;
    flushSync(() => order.click());
    expect((changes[0]!.customerId as { expression: { value: unknown } }).expression.value).toBe(orderBinding.value);
  });

  it("operates by keyboard and returns focus to Choose data when cancelled", async () => {
    const changes: ActivityNode[] = [];
    const container = render({ onChange: next => changes.push(next) });
    await openChooser(container);
    await vi.waitFor(() => expect(document.activeElement).toBe(option("Whole output", "Get customer")));

    flushSync(() => document.activeElement!.dispatchEvent(new KeyboardEvent("keydown", { key: "ArrowDown", bubbles: true })));
    expect(document.activeElement).toBe(option("Whole output", "Get order"));
    flushSync(() => document.activeElement!.dispatchEvent(new KeyboardEvent("keydown", { key: "End", bubbles: true })));
    expect(document.activeElement).toBe(option("Whole output", "Loop step"));
    flushSync(() => document.activeElement!.dispatchEvent(new KeyboardEvent("keydown", { key: "Escape", bubbles: true })));

    expect(document.querySelector(".wf-data-chooser")).toBeNull();
    expect(document.activeElement).toBe(fieldMenuTrigger(container));
    expect(changes).toHaveLength(0);

    // Tab leaves the browser the same way, so focus never falls to the end of the document.
    await openChooser(container);
    await vi.waitFor(() => expect(document.activeElement).toBe(option("Whole output", "Get customer")));
    flushSync(() => document.activeElement!.dispatchEvent(new KeyboardEvent("keydown", { key: "Tab", bubbles: true })));
    expect(document.querySelector(".wf-data-chooser")).toBeNull();
    expect(document.activeElement).toBe(fieldMenuTrigger(container));

    await openChooser(container);
    await vi.waitFor(() => expect(document.activeElement).toBe(option("Whole output", "Get customer")));
    flushSync(() => document.activeElement!.dispatchEvent(new KeyboardEvent("keydown", { key: "ArrowDown", bubbles: true })));
    flushSync(() => document.activeElement!.dispatchEvent(new KeyboardEvent("keydown", { key: "Enter", bubbles: true })));
    expect(changes).toHaveLength(1);
    expect((changes[0]!.customerId as { expression: { value: unknown } }).expression.value).toBe(orderBinding.value);
  });

  it.each([
    ["denied", answer("denied", { code: "activity-data.denied" }), "don't have permission", false],
    ["policy-unavailable", answer("unavailable", { code: "activity-data.metadata-policy-unavailable" }), "restricts browsing outputs", false],
    ["analysis-unavailable", answer("unavailable", { code: "activity-data.analysis-unavailable" }), "aren't available right now", true],
    ["stale elsewhere", answer("stale", { code: "activity-data.base-changed" }), "changed somewhere else", false],
    ["incompatible", answer("incompatible", { code: "activity-data.response-unreadable" }), "update Studio", false],
    ["invalid target", answer("invalid", { code: "activity-data.invalid-source-or-target" }), "until its problems are fixed", true],
    ["empty", answer("empty"), "No earlier activity has an output for this input", false],
    ["only other roles", answer("supported", { sources: [sources[3]!] }), "No earlier activity has an output for this input", false],
    ["constrained", answer("supported", { sources, target: { displayName: "Customer ID", constraint: {
      owner: "Credential", allowedExpressionTypes: ["Secret"], message: "A credential input accepts only a secret reference." } } }), "accepts only a secret reference", false]
  ])("explains the %s state without offering a source", async (_name, result, text, retry) => {
    const container = render({ dataHost: host({ requestSources: vi.fn(async () => result) }) });
    await openChooser(container);
    await vi.waitFor(() => expect(chooser()?.textContent).toContain(text));
    expect(options()).toHaveLength(0);
    expect([...chooser()!.querySelectorAll("button")].some(button => button.textContent === "Retry")).toBe(retry);
  });

  it("shows loading, then a failure with Retry that asks again", async () => {
    let fail = true;
    let release!: () => void;
    const requestSources = vi.fn(() => new Promise<ActivityDataContextResult>((resolve, reject) => {
      release = () => (fail ? reject(new Error("offline")) : resolve(answer("supported", { sources })));
    }));
    const container = render({ dataHost: host({ requestSources }) });
    await openChooser(container);
    expect(chooser()?.querySelector("[aria-label='Loading outputs']")).not.toBeNull();

    release();
    await vi.waitFor(() => expect(chooser()?.textContent).toContain("couldn't load the outputs"));
    const retry = [...chooser()!.querySelectorAll<HTMLButtonElement>("button")].find(button => button.textContent === "Retry")!;
    fail = false;
    flushSync(() => retry.click());
    expect(requestSources).toHaveBeenCalledTimes(2);
    release();
    await vi.waitFor(() => expect(option("Whole output", "Get customer")).toBeDefined());
  });

  it("drops an answer for an older document and asks again for the current one", async () => {
    const pending: Array<{ signal: AbortSignal; resolve(result: ActivityDataContextResult): void }> = [];
    const requestSources = vi.fn((_target: ActivityDataTarget, signal: AbortSignal) =>
      new Promise<ActivityDataContextResult>(resolve => pending.push({ signal, resolve })));
    const first = host({ requestSources });
    const container = render({ dataHost: first });
    await openChooser(container);
    expect(pending).toHaveLength(1);

    // An edit elsewhere in the document changes its revision while the first request is in flight.
    flushSync(() => setHost({ ...first, documentRevision: "rev-2" }));
    expect(pending).toHaveLength(2);
    expect(pending[0]!.signal.aborted).toBe(true);
    pending[0]!.resolve(answer("supported", { sources }));
    await settle();
    expect(options()).toHaveLength(0);

    pending[1]!.resolve(answer("empty", { documentRevision: "rev-2" }));
    await vi.waitFor(() => expect(chooser()?.textContent).toContain("No earlier activity has an output for this input"));
  });

  it("keeps the list in place while a newer revision is asked about, storing a choice made meanwhile from the new answer", async () => {
    const changes: ActivityNode[] = [];
    const pending: Array<(result: ActivityDataContextResult) => void> = [];
    const requestSources = vi.fn(() => new Promise<ActivityDataContextResult>(resolve => pending.push(resolve)));
    const first = host({ requestSources });
    const container = render({ dataHost: first, onChange: next => changes.push(next) });
    await openChooser(container);
    pending[0]!(answer("supported", { sources }));
    await vi.waitFor(() => expect(document.activeElement).toBe(option("Whole output", "Get customer")));
    flushSync(() => document.activeElement!.dispatchEvent(new KeyboardEvent("keydown", { key: "ArrowDown", bubbles: true })));
    const focused = document.activeElement;

    // A save that only normalized the document changes its revision while the author is choosing.
    flushSync(() => setHost({ ...first, documentRevision: "rev-2" }));
    expect(pending).toHaveLength(2);
    await vi.waitFor(() => expect(chooser()?.querySelector("[role='listbox']")?.getAttribute("aria-busy")).toBe("true"));
    expect(document.activeElement).toBe(focused);
    expect(chooser()?.textContent).toContain("Updating for your latest changes");
    flushSync(() => document.activeElement!.dispatchEvent(new KeyboardEvent("keydown", { key: "Enter", bubbles: true })));
    expect(changes).toHaveLength(0);
    expect(option("Whole output", "Get order")?.getAttribute("aria-busy")).toBe("true");

    // The newer answer carries a newer binding for the same source; that one is stored, never the older one.
    const fresh = { expressionType: "ActivityResult", value: { producerNodeId: "get-order", projectionKey: "$result", isOptional: false } };
    pending[1]!(answer("supported", { documentRevision: "rev-2", sources: [sources[0]!, { ...sources[1]!, binding: fresh }] }));
    await vi.waitFor(() => expect(changes).toHaveLength(1));
    expect((changes[0]!.customerId as { expression: { value: unknown } }).expression.value).toBe(fresh.value);
    expect(document.querySelector(".wf-data-chooser")).toBeNull();
  });

  it("does not store a choice made meanwhile when the newer answer no longer offers it", async () => {
    const changes: ActivityNode[] = [];
    const pending: Array<(result: ActivityDataContextResult) => void> = [];
    const first = host({ requestSources: vi.fn(() => new Promise<ActivityDataContextResult>(resolve => pending.push(resolve))) });
    const container = render({ dataHost: first, onChange: next => changes.push(next) });
    await openChooser(container);
    pending[0]!(answer("supported", { sources }));
    await vi.waitFor(() => expect(option("Whole output", "Get order")).toBeDefined());
    flushSync(() => setHost({ ...first, documentRevision: "rev-2" }));
    await vi.waitFor(() => expect(chooser()?.querySelector("[role='listbox']")?.getAttribute("aria-busy")).toBe("true"));
    flushSync(() => option("Whole output", "Get order")!.click());

    pending[1]!(answer("supported", { documentRevision: "rev-2", sources: [sources[0]!, { ...sources[1]!, binding: null, reasonCode: "ConditionalOccurrence" }] }));
    await vi.waitFor(() => expect(option("Whole output", "Get order")?.getAttribute("aria-disabled")).toBe("true"));
    await settle();
    expect(changes).toHaveLength(0);
    expect(document.querySelector(".wf-data-chooser")).not.toBeNull();
  });

  it("asks again once the workflow has a newer saved revision", async () => {
    const requestSources = vi.fn()
      .mockResolvedValueOnce(answer("stale", { code: "activity-data.base-changed" }))
      .mockResolvedValueOnce(answer("supported", { sources }));
    const first = host({ requestSources });
    const container = render({ dataHost: first });
    await openChooser(container);
    await vi.waitFor(() => expect(chooser()?.textContent).toContain("changed somewhere else"));

    flushSync(() => setHost({ ...first, baseRevision: "base-2" }));
    await vi.waitFor(() => expect(option("Whole output", "Get customer")).toBeDefined());
    expect(requestSources).toHaveBeenCalledTimes(2);
  });

  it("closes and forgets sources when the sign-in session ends", async () => {
    const container = render();
    await openChooser(container);
    await vi.waitFor(() => expect(option("Whole output", "Get customer")).toBeDefined());
    flushSync(() => window.dispatchEvent(new CustomEvent(authSessionEndedEvent)));
    expect(document.querySelector(".wf-data-chooser")).toBeNull();
  });

  it("asks before replacing an authored value and keeps it on cancel", async () => {
    const changes: ActivityNode[] = [];
    const container = render({
      onChange: next => changes.push(next),
      activity: { nodeId: "node-1", activityVersionId: "invoice-1", inputs: [], outputs: [],
        customerId: { typeName: "System.String", expression: { type: "Literal", value: "C-42" } } }
    });
    await openChooser(container);
    await vi.waitFor(() => expect(option("Whole output", "Get customer")).toBeDefined());
    flushSync(() => option("Whole output", "Get customer")!.click());

    expect(changes).toHaveLength(0);
    const confirmation = container.querySelector<HTMLElement>("[role='alertdialog']")!;
    expect(confirmation.textContent).toContain("Activity output will replace the current value");
    const cancel = [...confirmation.querySelectorAll<HTMLButtonElement>("button")].find(button => button.textContent === "Cancel")!;
    flushSync(() => cancel.click());
    expect(changes).toHaveLength(0);

    await openChooser(container);
    await vi.waitFor(() => expect(option("Whole output", "Get customer")).toBeDefined());
    flushSync(() => option("Whole output", "Get customer")!.click());
    const replace = [...container.querySelectorAll<HTMLButtonElement>("[role='alertdialog'] button")].find(button => button.textContent === "Replace value")!;
    flushSync(() => replace.click());
    expect(changes).toHaveLength(1);
    expect((changes[0]!.customerId as { expression: { type: string; value: unknown } }).expression).toEqual({
      type: "ActivityResult", value: customerBinding.value
    });
  });

  it.each([
    ["a secret-only input", input("ApiKey", { isCredential: true, isSensitive: true })],
    ["a sensitive input", input("Token", { isSensitive: true })],
    ["a password input", input("Password", { uiHint: "password" })],
    ["a connection input", input("Connection", { connectionType: "Smtp" })],
    ["an options-provider input", input("Field", { uiSpecifications: { optionsProvider: { key: "catalog.fields", dependsOn: [] } } })],
    ["a read-only input", input("Fixed", { isReadOnly: true })],
    ["an unwrapped input", input("Literal", { isWrapped: false })],
    ["an input a module edits with its own control", input("Assignee", { uiHint: "module-assignee" })]
  ])("does not offer Choose data on %s", (_name, protectedInput) => {
    const container = render({ inputs: [protectedInput] });
    expect(chooseData(container)).toBeNull();
  });

  it("offers Choose data on a combo box, which takes any text", () => {
    expect(offersActivityData(input("ContentType", { uiHint: "combobox" }), false, "studio.property.combobox")).toBe(true);
  });

  it("offers nothing on a read-only document or without the owner's source analysis", () => {
    expect(chooseData(render({ readOnly: true }))).toBeNull();
    afterEachUnmount();
    expect(chooseData(render({ dataHost: null }))).toBeNull();
  });
});

describe("a stored activity output", () => {
  const legacyValue = { producerNodeId: "get-customer", projectionKey: "$result", producerScopeId: "scope:root", isOptional: false };

  function storedActivity(value: unknown): ActivityNode {
    return {
      nodeId: "node-1", activityVersionId: "invoice-1", inputs: [], outputs: [],
      customerId: { typeName: "System.String", expression: { type: "ActivityResult", value } }
    };
  }

  it("renders a legacy scoped binding as a readable reference without rewriting it", async () => {
    const changes: ActivityNode[] = [];
    const activity = storedActivity(legacyValue);
    const dataHost = host();
    const container = render({ activity, dataHost, onChange: next => changes.push(next) });
    await settle();

    expect(container.querySelector(".wf-data-reference-source")?.textContent).toContain("Get customer");
    expect(container.querySelector(".wf-syntax-picker-trigger")?.getAttribute("aria-label")).toBe("Customer ID expression syntax: Activity output");
    // A stored reference offers Replace and requests only its bound conversion.
    expect(chooseData(container)).toBeNull();
    expect(dataHost.requestSources).toHaveBeenCalledTimes(1);
    expect(dataHost.requestSources).toHaveBeenCalledWith(
      { nodeId: "node-1", inputKey: "customerId" }, expect.any(AbortSignal), 0, { previewBindingConversion: true });
    expect(changes).toHaveLength(0);
    expect((activity.customerId as { expression: { value: unknown } }).expression.value).toBe(legacyValue);

    const goTo = [...container.querySelectorAll<HTMLButtonElement>(".wf-data-reference-actions button")].find(button => button.textContent?.includes("Go to"))!;
    expect(goTo.getAttribute("aria-label")).toBe("Go to Get customer");
    flushSync(() => goTo.click());
    expect(dataHost.revealActivity).toHaveBeenCalledWith("get-customer");
    expect(changes).toHaveLength(0);
  });

  it("shows the server's conversion and hides it immediately when the draft changes", async () => {
    const target = { nodeId: "node-1", inputKey: "customerId" };
    const conversion = {
      sourceType: { alias: "Double", collectionKind: "single" }, targetType: { alias: "String", collectionKind: "single" },
      operation: "NumericToString", rejection: null
    };
    const result = { target: { target, displayName: "Customer ID", constraint: null }, bindingConversion: conversion };
    const first = host({ requestSources: vi.fn(async () => answer("empty", result)) });
    const container = render({ dataHost: first, activity: storedActivity(legacyValue) });
    await vi.waitFor(() => expect(container.textContent).toContain("Double → String · automatic"));
    flushSync(() => setHost({ ...first, documentRevision: "rev-2", requestSources: async () => answer("empty", {
      ...result, documentRevision: "rev-2", bindingConversion: { ...conversion, operation: null,
        rejection: "Mode None requires identical contracts." }
    }) }));
    expect(container.textContent).not.toContain("Double → String · automatic");
    await vi.waitFor(() => expect(container.querySelector(".wf-data-reference-problem")?.textContent)
      .toContain("Mode None requires identical contracts."));
  });

  it("opens conversion for an eligible result binding and preserves the source and mode through eligibility changes", async () => {
    const target = { nodeId: "node-1", inputKey: "text" };
    const conversion = {
      sourceType: { alias: "User", collectionKind: "single" },
      targetType: { alias: "String", collectionKind: "single" },
      operation: null,
      rejection: "No automatic conversion is available.",
      canSerializeJsonString: true
    };
    const result = {
      target: { target, displayName: "Text", constraint: null },
      bindingConversion: conversion
    };
    const dataHost = host({ requestSources: vi.fn(async () => answer("empty", result)) });
    const activity = {
      nodeId: "node-1", activityVersionId: "invoice-1", inputs: [], outputs: [],
      text: { typeName: "System.String", expression: { type: "ActivityResult", value: { producerNodeId: "get-customer", projectionKey: "$result", isOptional: false } } }
    } as ActivityNode;
    const changes: ActivityNode[] = [];
    const container = render({ activity, inputs: [input("Text")], dataHost, onChange: next => changes.push(next) });
    await vi.waitFor(() => expect(container.querySelector(".wf-data-reference-problem")?.textContent).toContain("No automatic conversion"));

    const chooseConversion = [...container.querySelectorAll<HTMLButtonElement>(".wf-data-reference-problem button")]
      .find(button => button.textContent === "Choose conversion");
    expect(chooseConversion).toBeDefined();
    flushSync(() => chooseConversion!.click());
    const conversionModeTrigger = container.querySelector<HTMLButtonElement>(".wf-conversion-region .wf-syntax-picker-trigger");
    expect(conversionModeTrigger).toBeDefined();
    flushSync(() => conversionModeTrigger!.click());
    await vi.waitFor(() => expect([...document.querySelectorAll("[role='option']")]
      .some(option => option.textContent?.startsWith("Serialize to JSON"))).toBe(true));
    const serialize = [...document.querySelectorAll<HTMLButtonElement>("[role='option']")]
      .find(option => option.textContent?.startsWith("Serialize to JSON"))!;
    flushSync(() => serialize.click());

    expect(changes).toHaveLength(1);
    expect(changes[0]!.text).toMatchObject({
      expression: { type: "ActivityResult", value: { producerNodeId: "get-customer", projectionKey: "$result", isOptional: false } },
      conversion: { mode: "jsonString" }
    });

    flushSync(() => setHost({ ...dataHost, documentRevision: "rev-2", requestSources: vi.fn(async () => answer("empty", {
      ...result, documentRevision: "rev-2", bindingConversion: { ...conversion, canSerializeJsonString: false }
    })) }));
    await vi.waitFor(() => expect(container.querySelector(".wf-data-reference-problem button")).toBeNull());
    expect(fieldAction(container, "Hide conversion")?.textContent).toContain("Serialize to JSON");

    flushSync(() => setHost({ ...dataHost, documentRevision: "rev-3", requestSources: vi.fn(async () => answer("empty", {
      ...result, documentRevision: "rev-3", bindingConversion: { ...conversion, canSerializeJsonString: true }
    })) }));
    await vi.waitFor(() => expect([...container.querySelectorAll<HTMLButtonElement>(".wf-data-reference-problem button")]
      .some(button => button.textContent === "Choose conversion")).toBe(true));
  });

  it("does not offer JSON serialization for a read-only activity input", async () => {
    const target = { nodeId: "node-1", inputKey: "text" };
    const conversion = {
      sourceType: { alias: "User", collectionKind: "single" },
      targetType: { alias: "String", collectionKind: "single" },
      operation: null,
      rejection: "No automatic conversion is available.",
      canSerializeJsonString: true
    };
    const dataHost = host({ requestSources: vi.fn(async () => answer("empty", {
      target: { target, displayName: "Text", constraint: null }, bindingConversion: conversion
    })) });
    const activity = {
      nodeId: "node-1", activityVersionId: "invoice-1", inputs: [], outputs: [],
      text: { typeName: "System.String", expression: { type: "ActivityResult", value: { producerNodeId: "get-customer", projectionKey: "$result", isOptional: false } } }
    } as ActivityNode;
    const container = render({ activity, inputs: [input("Text")], dataHost, readOnly: true });

    await vi.waitFor(() => expect(container.querySelector(".wf-data-reference-source")).not.toBeNull());
    expect(container.querySelector(".wf-data-reference-problem button")).toBeNull();
  });

  it("replaces it with the newly chosen binding, marking the current source", async () => {
    const changes: ActivityNode[] = [];
    const container = render({ activity: storedActivity(legacyValue), onChange: next => changes.push(next) });
    await settle();
    const replace = container.querySelector<HTMLButtonElement>(".wf-data-reference-replace")!;
    flushSync(() => replace.click());
    await vi.waitFor(() => expect(option("Whole output", "Get customer")?.getAttribute("aria-selected")).toBe("true"));
    await vi.waitFor(() => expect(document.activeElement).toBe(option("Whole output", "Get customer")));

    flushSync(() => option("Whole output", "Get order")!.click());
    expect(changes).toHaveLength(1);
    expect((changes[0]!.customerId as { expression: { type: string; value: unknown } }).expression).toEqual({
      type: "ActivityResult", value: orderBinding.value
    });
    await settle();
    expect(document.activeElement).toBe(container.querySelector(".wf-data-reference-replace"));
  });

  it.each([undefined, "multiline"])("clears the %s input in one edit and returns focus to Choose data", async uiHint => {
    const changes: ActivityNode[] = [];
    const container = render({
      activity: storedActivity(legacyValue),
      inputs: [input("CustomerId", { displayName: "Customer ID", uiHint })],
      onChange: next => changes.push(next)
    });
    await settle();
    const clear = [...container.querySelectorAll<HTMLButtonElement>(".wf-data-reference-actions button")].find(button => button.textContent === "Clear")!;
    clear.focus();
    flushSync(() => clear.click());

    expect(changes).toHaveLength(1);
    expect(Object.prototype.hasOwnProperty.call(changes[0], "customerId")).toBe(false);
    await settle();
    expect(container.querySelector(".wf-data-reference")).toBeNull();
    expect(document.activeElement).toBe(fieldMenuTrigger(container));
  });

  it("explains a missing source activity and keeps replace and clear working", async () => {
    const container = render({ activity: storedActivity({ producerNodeId: "deleted-step", projectionKey: "$result", isOptional: false }) });
    await settle();
    const reference = container.querySelector(".wf-data-reference")!;
    expect(reference.textContent).toContain("no longer in this workflow");
    expect(reference.textContent).toContain("deleted-step");
    expect([...reference.querySelectorAll("button")].map(button => button.textContent)).toEqual(["Replace", "Clear"]);
  });

  it("shows the server's finding for the input it describes", async () => {
    const findings: ActivityDataInputFinding[] = [{ type: "ValueFlow/EarlierProducerRun", message: "server text" }];
    const findingsFor = vi.fn(() => findings);
    const container = render({ activity: storedActivity(legacyValue), dataHost: host({ findingsFor }) });
    await settle();
    expect(findingsFor).toHaveBeenCalledWith({ nodeId: "node-1", inputKey: "customerId" });
    expect(container.querySelector(".wf-data-reference-problem")?.textContent).toContain("can run more than once");
  });

  it("stays readable and preserved where no source analysis is offered", async () => {
    const changes: ActivityNode[] = [];
    const container = render({ activity: storedActivity(legacyValue), dataHost: null, readOnly: true, onChange: next => changes.push(next) });
    await settle();
    const reference = container.querySelector(".wf-data-reference")!;
    expect(reference.textContent).toContain("get-customer");
    expect(reference.querySelectorAll("button")).toHaveLength(0);
    expect(changes).toHaveLength(0);
  });
});

function afterEachUnmount() {
  if (!mounted) return;
  const current = mounted;
  flushSync(() => current.root.unmount());
  current.container.remove();
  mounted = null;
}

describe("Choose data after review round 1", () => {
  it("lists Activity output… in the syntax picker, which opens the chooser and changes nothing until an output is chosen", async () => {
    const changes: ActivityNode[] = [];
    const container = render({ onChange: next => changes.push(next) });
    const picker = container.querySelector<HTMLButtonElement>(".wf-syntax-picker-trigger")!;
    flushSync(() => picker.click());
    const entry = [...document.querySelectorAll<HTMLButtonElement>("[role='option']")].find(item => item.textContent === "Activity output…")!;
    expect(entry.disabled).toBe(false);
    flushSync(() => entry.click());
    await vi.waitFor(() => expect(option("Whole output", "Get customer")).toBeDefined());
    expect(changes).toHaveLength(0);
    flushSync(() => document.activeElement!.dispatchEvent(new KeyboardEvent("keydown", { key: "Escape", bubbles: true })));
    expect(document.querySelector(".wf-data-chooser")).toBeNull();
    expect(changes).toHaveLength(0);
    expect(document.activeElement).toBe(picker);

    flushSync(() => picker.click());
    flushSync(() => [...document.querySelectorAll<HTMLButtonElement>("[role='option']")].find(item => item.textContent === "Activity output…")!.click());
    await vi.waitFor(() => expect(option("Whole output", "Get customer")).toBeDefined());
    flushSync(() => option("Whole output", "Get customer")!.click());
    expect(changes).toHaveLength(1);
    expect((changes[0]!.customerId as { expression: { type: string } }).expression.type).toBe("ActivityResult");
  });

  it("tells a stored reference to one of two same-named activities apart by its identity", async () => {
    const container = render({
      activity: { nodeId: "node-1", activityVersionId: "invoice-1", inputs: [], outputs: [],
        customerId: { typeName: "System.String", expression: { type: "ActivityResult", value: customerBinding.value } } },
      dataHost: host({ describeActivity: nodeId => labels[nodeId] ? { label: "Timer", outputLabels: {}, sharesLabel: true } : null })
    });
    await settle();
    expect(container.querySelector(".wf-data-reference-source")?.textContent).toBe("Source: Timer · get-customer › , Whole output");
  });

  it("marks an output that can't be chosen without relying on colour, in its accessible name", async () => {
    const container = render();
    await openChooser(container);
    await vi.waitFor(() => expect(option("Whole output", "Loop step")).toBeDefined());
    const blocked = option("Whole output", "Loop step")!;
    expect(blocked.querySelector(".wf-data-chooser-option-tag")?.textContent).toBe("Not available");
    expect(blocked.textContent).toContain(", Not available");
    expect(option("Whole output", "Get customer")!.textContent).toBe("Whole output, Customer");
    // Group headings and shared reasons name and describe the options; they are not listbox content of their own.
    for (const label of document.querySelectorAll(".wf-data-chooser-group-label")) expect(label.getAttribute("aria-hidden")).toBe("true");
  });

  it("asks nothing while the editor's own save is in flight, and stores a choice made meanwhile", async () => {
    const changes: ActivityNode[] = [];
    const requestSources = vi.fn(async () => answer("supported", { sources }));
    const first = host({ requestSources });
    const container = render({ dataHost: first, onChange: next => changes.push(next) });
    await openChooser(container);
    await vi.waitFor(() => expect(option("Whole output", "Get customer")).toBeDefined());
    flushSync(() => setHost({ ...first, saving: true }));
    await vi.waitFor(() => expect(chooser()?.textContent).toContain("Updating for your latest changes"));
    flushSync(() => option("Whole output", "Get customer")!.click());
    await settle();
    expect(requestSources).toHaveBeenCalledTimes(1);
    expect(changes).toHaveLength(0);

    flushSync(() => setHost({ ...first, saving: false, baseRevision: "base-2" }));
    await vi.waitFor(() => expect(changes).toHaveLength(1));
  });

  it("offers a reload when the workflow changed somewhere else", async () => {
    const container = render({ dataHost: host({ requestSources: vi.fn(async () => answer("stale", { code: "activity-data.base-changed" })) }) });
    await openChooser(container);
    await vi.waitFor(() => expect(chooser()?.textContent).toContain("changed somewhere else"));
    expect([...chooser()!.querySelectorAll("button")].map(button => button.textContent)).toEqual(["Reload this workflow"]);
  });

  it("says so when a choice made while updating can no longer be used", async () => {
    const changes: ActivityNode[] = [];
    const pending: Array<(result: ActivityDataContextResult) => void> = [];
    const first = host({ requestSources: vi.fn(() => new Promise<ActivityDataContextResult>(resolve => pending.push(resolve))) });
    const container = render({ dataHost: first, onChange: next => changes.push(next) });
    await openChooser(container);
    pending[0]!(answer("supported", { sources }));
    await vi.waitFor(() => expect(option("Whole output", "Get order")).toBeDefined());
    flushSync(() => setHost({ ...first, documentRevision: "rev-2" }));
    await vi.waitFor(() => expect(chooser()?.querySelector("[role='listbox']")?.getAttribute("aria-busy")).toBe("true"));
    flushSync(() => option("Whole output", "Get order")!.click());
    pending[1]!(answer("supported", { documentRevision: "rev-2", sources: [sources[0]!, { ...sources[1]!, binding: null, reasonCode: "ConditionalOccurrence" }] }));
    await vi.waitFor(() => expect(chooser()?.querySelector(".wf-data-chooser-lost")?.textContent).toContain("can no longer be used"));
    expect(changes).toHaveLength(0);
  });

  it("reads outputs listed after the first page and says where it stopped", async () => {
    const inputsOnly = Array.from({ length: 100 }, (_, index) => ({ ...sources[3]!, id: `input:${index}` }));
    const pages: number[] = [];
    const container = render({ dataHost: host({ requestSources: vi.fn(async (_target: ActivityDataTarget, _signal: AbortSignal, skip: number) => {
      pages.push(skip);
      return skip === 0 ? answer("supported", { sources: inputsOnly, hasMoreSources: true }) : answer("supported", { sources: [sources[0]!] });
    }) }) });
    await openChooser(container);
    await vi.waitFor(() => expect(option("Whole output", "Get customer")).toBeDefined());
    expect(pages).toEqual([0, 100]);
    expect(chooser()?.textContent).not.toContain("first 1,000");
    afterEachUnmount();

    const endless = render({ dataHost: host({ requestSources: vi.fn(async (_target: ActivityDataTarget, _signal: AbortSignal, skip: number) =>
      answer("supported", { sources: skip === 0 ? [sources[0]!, ...inputsOnly.slice(1)] : inputsOnly, hasMoreSources: true })) }) });
    await openChooser(endless);
    await vi.waitFor(() => expect(chooser()?.textContent).toContain("Showing the activity outputs among the first 1,000"));
    expect(option("Whole output", "Get customer")).toBeDefined();
  });

  it("never stores a pending choice in another activity shown in the same row", async () => {
    const changes: ActivityNode[] = [];
    let resolve!: (result: ActivityDataContextResult) => void;
    const container = render({
      onChange: next => changes.push(next),
      dataHost: host({ requestSources: vi.fn(() => new Promise<ActivityDataContextResult>(done => { resolve = done; })) })
    });
    await openChooser(container);
    flushSync(() => setActivity({ nodeId: "node-2", activityVersionId: "invoice-1", inputs: [], outputs: [] }));
    expect(document.querySelector(".wf-data-chooser")).toBeNull();
    resolve(answer("supported", { sources }));
    await settle();
    expect(changes).toHaveLength(0);
    expect(document.querySelector(".wf-data-chooser")).toBeNull();
  });

  it("does not offer Choose data on an input typed as a connection reference", () => {
    const container = render({ inputs: [input("Connection", { typeName: "Elsa.Activities.ConnectionReference, Elsa.Activities.Core" })] });
    expect(chooseData(container)).toBeNull();
  });

  it("closes on Tab and keeps focus in the row", async () => {
    const container = render();
    await openChooser(container);
    await vi.waitFor(() => expect(document.activeElement).toBe(option("Whole output", "Get customer")));
    flushSync(() => document.activeElement!.dispatchEvent(new KeyboardEvent("keydown", { key: "Tab", shiftKey: true, bubbles: true })));
    expect(document.querySelector(".wf-data-chooser")).toBeNull();
    expect(container.contains(document.activeElement)).toBe(true);
  });
});

describe("Choose data after review round 2", () => {
  const lostNote = () => document.querySelector(".wf-data-chooser-lost");

  // Opens the chooser on a first listing, starts a refresh for rev-2 and chooses Get order while it runs.
  async function chooseWhileRefreshing(changes: ActivityNode[]) {
    const pending: Array<(result: ActivityDataContextResult) => void> = [];
    const failures: Array<(error: Error) => void> = [];
    const first = host({ requestSources: vi.fn(() => new Promise<ActivityDataContextResult>((resolve, reject) => {
      pending.push(resolve);
      failures.push(reject);
    })) });
    const container = render({ dataHost: first, onChange: next => changes.push(next) });
    await openChooser(container);
    pending[0]!(answer("supported", { sources }));
    await vi.waitFor(() => expect(option("Whole output", "Get order")).toBeDefined());
    flushSync(() => setHost({ ...first, documentRevision: "rev-2" }));
    await vi.waitFor(() => expect(chooser()?.querySelector("[role='listbox']")?.getAttribute("aria-busy")).toBe("true"));
    flushSync(() => option("Whole output", "Get order")!.click());
    return { pending, failures, first };
  }

  it("names the producer when a choice made while updating can no longer be used, and clears that on the next listing", async () => {
    const changes: ActivityNode[] = [];
    const { pending, first } = await chooseWhileRefreshing(changes);
    pending[1]!(answer("supported", { documentRevision: "rev-2", sources: [sources[0]!, { ...sources[1]!, binding: null, reasonCode: "ConditionalOccurrence" }] }));
    await vi.waitFor(() => expect(lostNote()?.textContent).toBe(
      "Get order › Whole output can no longer be used for this input after your latest changes. Choose another output."));
    expect(changes).toHaveLength(0);

    flushSync(() => setHost({ ...first, documentRevision: "rev-3" }));
    pending[2]!(answer("supported", { documentRevision: "rev-3", sources }));
    await vi.waitFor(() => expect(lostNote()).toBeNull());
    expect(changes).toHaveLength(0);
  });

  it.each([
    ["fails", null],
    ["is refused", answer("denied", { documentRevision: "rev-2", code: "activity-data.denied" })]
  ])("drops a pending choice silently when the refresh %s", async (_name, outcome) => {
    const changes: ActivityNode[] = [];
    const { pending, failures } = await chooseWhileRefreshing(changes);
    if (outcome) pending[1]!(outcome);
    else failures[1]!(new Error("offline"));
    await vi.waitFor(() => expect(chooser()?.querySelector("[role='listbox']")).toBeNull());
    expect(lostNote()).toBeNull();
    expect(changes).toHaveLength(0);
  });

  it("never stores from a list shown for an older revision than the one on screen", async () => {
    const changes: ActivityNode[] = [];
    // The list answers rev-1 while the document on screen is already rev-2 and its refresh has not answered yet.
    const container = render({
      onChange: next => changes.push(next),
      dataHost: host({ documentRevision: "rev-2", requestSources: vi.fn(async () => answer("supported", { documentRevision: "rev-1", sources })) })
    });
    await openChooser(container);
    await vi.waitFor(() => expect(option("Whole output", "Get customer")).toBeDefined());
    flushSync(() => option("Whole output", "Get customer")!.click());
    await settle();
    expect(changes).toHaveLength(0);
  });

  it("advises a variable only for declared outputs of a looping producer", async () => {
    const looped = (projectionKey: string): ActivityDataSourceFacts => ({
      ...source(`activity:loop-step:${projectionKey}`, null, "EarlierProducerRun", null),
      activityResultSource: { producerNodeId: "loop-step", projectionKey }
    });
    const container = render({ dataHost: host({ requestSources: vi.fn(async () => answer("supported", { sources: [looped("$result"), looped("Line")] })) }) });
    await openChooser(container);
    await vi.waitFor(() => expect(option("Whole output", "Loop step")).toBeDefined());
    const reasonOf = (row: Element) => document.getElementById(row.getAttribute("aria-describedby")!)?.textContent ?? "";
    expect(reasonOf(option("Whole output", "Loop step")!)).toContain("Use an expression for this input instead.");
    expect(reasonOf(option("Whole output", "Loop step")!)).not.toContain("Outputs tab");
    expect(reasonOf(option("Line", "Loop step")!)).toContain("Outputs tab");
  });

  it("includes the node id in Go to when the activity's name is shared", async () => {
    const container = render({
      activity: { nodeId: "node-1", activityVersionId: "invoice-1", inputs: [], outputs: [],
        customerId: { typeName: "System.String", expression: { type: "ActivityResult", value: customerBinding.value } } },
      dataHost: host({ describeActivity: nodeId => labels[nodeId] ? { label: "Timer", outputLabels: {}, sharesLabel: true } : null })
    });
    await settle();
    expect(container.querySelector(".wf-data-reference-actions button")?.getAttribute("aria-label")).toBe("Go to Timer · get-customer");
  });
});

function memberShape(overrides: Partial<ActivityDataShape> = {}): ActivityDataShape {
  return { state: "known", kind: "object", type: { alias: "Customer", collectionKind: "Single" }, members: [],
    sourceContractRevision: "c", profileRevision: "p", metadataRevision: "m", isNullable: false, presence: "required",
    representation: "StructuredValue", isSensitive: false, isCredential: false, reasonCode: null, element: null, mapValue: null, ...overrides };
}
function nestedHost(overrides: Partial<ActivityDataSelectionHost> = {}) {
  const leaf = memberShape({ kind: "scalar", type: { alias: "String", collectionKind: "Single" } });
  const root = { ...sources[0]!, shape: memberShape({ members: [{ serializedName: "customerId", displayName: "Customer ID", shape: leaf }] }) };
  const memberBinding = { expressionType: "ActivityResultMember", value: { ...customerBinding.value, memberPath: ["customerId"] } };
  const answerFor = (query?: ActivityDataSourceQuery) => answer("supported", { memberReadsEnabled: true,
    target: { displayName: "Customer ID", constraint: null, type: { alias: "String", collectionKind: "Single" } },
    sources: query?.memberPath?.length ? [{ ...root, binding: memberBinding, shape: leaf }] : [root] });
  return { root, memberBinding, answerFor, dataHost: host({ requestSources: vi.fn(async (_target, _signal, _skip, query) => answerFor(query)), ...overrides }) };
}
function dataOption(text: string) {
  return [...document.querySelectorAll<HTMLButtonElement>(".wf-data-members [role='option']")].find(option =>
    option.textContent?.includes(text) || option.closest("[role='group']")?.getAttribute("aria-label")?.includes(text));
}

describe("Choose data with member capability", () => {
  function holdFocusFrames() {
    const frames = new Map<number, FrameRequestCallback>();
    let nextFrame = 0;
    vi.stubGlobal("requestAnimationFrame", (callback: FrameRequestCallback) => {
      const id = ++nextFrame; frames.set(id, callback); return id;
    });
    vi.stubGlobal("cancelAnimationFrame", (id: number) => frames.delete(id));
    return () => {
      const pending = [...frames.values()]; frames.clear();
      flushSync(() => pending.forEach(callback => callback(performance.now())));
    };
  }

  it("initializes member browsing focus when the author has not chosen a source", async () => {
    const flushFrames = holdFocusFrames();
    const { dataHost } = nestedHost();
    const changes = vi.fn();
    const container = render({ dataHost, onChange: changes });
    await openChooser(container);
    await vi.waitFor(() => expect(dataOption("Get customer")).toBeDefined());
    flushFrames();
    expect(document.activeElement).toBe(dataOption("Get customer"));
    expect(changes).not.toHaveBeenCalled();
  });

  it("filters a long list, and moves from the search field to the results", async () => {
    const type = { alias: "String", collectionKind: "Single" };
    const listing = Array.from({ length: 9 }, (_, index): ActivityDataSourceFacts => ({ id: `variable:root:v${index}`, displayName: `Value ${index}`,
      binding: { expressionType: "Variable", value: { referenceKey: `v${index}`, declaringScopeId: "root" } },
      reasonCode: null, availability: "definite", activityResultSource: null, type, shape: memberShape({ kind: "scalar", type }) }));
    const container = render({ dataHost: host({ requestSources: vi.fn(async () => answer("supported", { memberReadsEnabled: true, target: { displayName: "Customer ID", constraint: null }, sources: listing })) }) });
    const search = () => chooser()?.querySelector<HTMLInputElement>("[aria-label='Search data']");
    await openChooser(container);
    await vi.waitFor(() => expect(options()).toHaveLength(9));
    flushSync(() => {
      Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, "value")!.set!.call(search(), "value 7");
      search()!.dispatchEvent(new Event("input", { bubbles: true }));
    });
    expect(options().map(candidate => candidate.querySelector(".wf-data-chooser-option-label")?.textContent)).toEqual(["Value 7"]);
    search()!.focus();
    flushSync(() => search()!.dispatchEvent(new KeyboardEvent("keydown", { key: "ArrowDown", bubbles: true })));
    expect(document.activeElement).toBe(options()[0]);
  });

  it("keeps outer-variable focus across the deferred source frame and Enter with its exact binding", async () => {
    const flushFrames = holdFocusFrames();
    const requestBinding = { expressionType: "WorkflowRequest", value: { memberKey: "payload", path: null } };
    const innerBinding = { expressionType: "Variable", value: { referenceKey: "inner-payload", declaringScopeId: "root" } };
    const outerBinding = { expressionType: "Variable", value: { referenceKey: "outer-payload", declaringScopeId: "workflow" } };
    const leaf = memberShape({ kind: "scalar", type: { alias: "String", collectionKind: "Single" } });
    const shape = memberShape({ members: [{ serializedName: "customerId", displayName: "Customer ID", shape: leaf }] });
    const listing: ActivityDataSourceFacts[] = [
      { id: "input:payload", displayName: "Request payload", binding: requestBinding },
      { id: "variable:root:inner-payload", displayName: "Payload", binding: innerBinding },
      { id: "variable:workflow:outer-payload", displayName: "Payload", binding: outerBinding }
    ].map(source => ({ ...source, reasonCode: null, availability: "definite", activityResultSource: null, type: shape.type, shape }));
    const memberBinding = { expressionType: "VariableMember", value: { ...outerBinding.value, memberPath: ["customerId"] } };
    // Isolated metadata responses exercise the real panel/chooser/member browser and its canonical checks.
    const requestSources = vi.fn(async (_target: ActivityDataTarget, _signal: AbortSignal, _skip: number, query?: ActivityDataSourceQuery) => {
      const focused = listing.filter(source => JSON.stringify(source.binding) === JSON.stringify(query?.source));
      return answer("supported", { memberReadsEnabled: true, target: { displayName: "Customer ID", constraint: null }, sources: query?.source
        ? focused.map(source => query.memberPath?.length ? { ...source, binding: memberBinding, shape: leaf } : source)
        : listing });
    });
    const dataHost = host({ requestSources, describeActivity: id => ({ label: id === "root" ? "Sequence" : "Workflow", outputLabels: {} }) });
    const changes = vi.fn();
    const container = render({ dataHost, onChange: changes });
    await openChooser(container);
    await vi.waitFor(() => expect(option("Payload · Workflow (outer scope)", "Variables")).toBeDefined());
    const outer = option("Payload · Workflow (outer scope)", "Variables")!;
    expect(outer.getAttribute("aria-disabled")).not.toBe("true");
    expect(outer).not.toBe(document.querySelector(".wf-data-members [role='option']"));
    outer.focus();
    flushFrames();
    expect(document.activeElement).toBe(outer);
    flushSync(() => document.activeElement!.dispatchEvent(new KeyboardEvent("keydown", { key: "Enter", bubbles: true })));
    await vi.waitFor(() => expect(dataOption("customerId")).toBeDefined());
    expect(requestSources.mock.calls[1]![3]).toEqual({ source: outerBinding, memberPath: [], includeMemberShapes: true });
    expect(changes).not.toHaveBeenCalled();
    flushFrames();
    expect(document.activeElement).toBe(dataOption("customerId"));
    const back = [...document.querySelectorAll<HTMLButtonElement>(".wf-data-members button")].find(button => button.textContent === "Back")!;
    flushSync(() => back.click());
    await vi.waitFor(() => expect(dataOption("Request payload")).toBeDefined());
    flushFrames();
    expect(document.activeElement).toBe(dataOption("Request payload"));
    expect(changes).not.toHaveBeenCalled();
    flushSync(() => { option("Payload · Workflow (outer scope)", "Variables")!.focus(); document.activeElement!.dispatchEvent(new KeyboardEvent("keydown", { key: "Enter", bubbles: true })); });
    await vi.waitFor(() => expect(dataOption("customerId")).toBeDefined());
    flushFrames();
    expect(document.activeElement).toBe(dataOption("customerId"));
    flushSync(() => document.activeElement!.dispatchEvent(new KeyboardEvent("keydown", { key: "Enter", bubbles: true })));
    await vi.waitFor(() => expect(changes).toHaveBeenCalledTimes(1));
    expect(requestSources.mock.calls[3]![3]).toEqual({ source: outerBinding, memberPath: ["customerId"], includeMemberShapes: true });
    expect(changes.mock.calls[0]![0].customerId.expression).toEqual({ type: memberBinding.expressionType, value: memberBinding.value });
  });

  it("keeps focus the author moves to Use whole value before the deferred detail-view frame, then stores it once", async () => {
    const flushFrames = holdFocusFrames();
    // An unknown shape lists no members, so the detail view offers the Member name input before Use whole value.
    const unknown = memberShape({ state: "unknown", kind: "unknown", type: { alias: "Acme.Customer", collectionKind: "Single" }, members: [],
      reasonCode: "activity.shape.serialization-profile-unbound" });
    const root = { ...sources[0]!, shape: unknown };
    const requestSources = vi.fn(async (_target: ActivityDataTarget, _signal: AbortSignal, _skip: number, _query?: ActivityDataSourceQuery) =>
      answer("supported", { memberReadsEnabled: true, target: { displayName: "Customer ID", constraint: null, type: { alias: "String", collectionKind: "Single" } }, sources: [root] }));
    const changes = vi.fn();
    const container = render({ dataHost: host({ requestSources }), onChange: changes });
    await openChooser(container);
    await vi.waitFor(() => expect(dataOption("Get customer")).toBeDefined());
    flushFrames();
    flushSync(() => document.activeElement!.dispatchEvent(new KeyboardEvent("keydown", { key: "Enter", bubbles: true })));
    const use = () => [...document.querySelectorAll<HTMLButtonElement>(".wf-data-members button")].find(button => button.textContent === "Use whole value");
    await vi.waitFor(() => expect(use()?.disabled).toBe(false));
    expect(document.querySelector<HTMLInputElement>("input[aria-label='Member name']")?.disabled).toBe(false);
    // The author focuses the action after the detail view commits and before its deferred focus frame runs.
    use()!.focus();
    flushFrames();
    expect(document.activeElement).toBe(use());
    // Enter on a focused button activates it.
    flushSync(() => (document.activeElement as HTMLElement).click());
    await vi.waitFor(() => expect(changes).toHaveBeenCalledTimes(1));
    expect(requestSources.mock.calls.map(call => call[3]).filter(query => query?.memberPath)).toEqual([
      { source: customerBinding, memberPath: [], includeMemberShapes: true },
      { source: customerBinding, memberPath: [], includeMemberShapes: true }
    ]);
    expect(changes.mock.calls[0]![0].customerId.expression).toEqual({ type: customerBinding.expressionType, value: customerBinding.value });
  });

  it.each([true, false])("keeps a whole value chosen while a save lands, and stores it only if the newer answer offers it (offered: %s)", async offered => {
    const root = { ...sources[0]!, shape: memberShape() };
    const pending: Array<(result: ActivityDataContextResult) => void> = [];
    let hold = false;
    const reply = (documentRevision: string, source = root) => answer("supported", { documentRevision, memberReadsEnabled: true,
      target: { displayName: "Customer ID", constraint: null, type: { alias: "String", collectionKind: "Single" } }, sources: [source] });
    const requestSources = vi.fn(async (_target: ActivityDataTarget, _signal: AbortSignal, _skip: number, _query?: ActivityDataSourceQuery) =>
      hold ? new Promise<ActivityDataContextResult>(resolve => pending.push(resolve)) : reply("rev-1"));
    const changes = vi.fn();
    const first = host({ requestSources });
    const container = render({ dataHost: first, onChange: changes });
    await openChooser(container);
    await vi.waitFor(() => expect(dataOption("Get customer")).toBeDefined());
    flushSync(() => dataOption("Get customer")!.click());
    const use = () => document.querySelector<HTMLButtonElement>(".wf-data-member-use");
    await vi.waitFor(() => expect(use()?.disabled).toBe(false));

    // The author presses Use whole value; the draft save that was under way lands before the answer does.
    hold = true;
    flushSync(() => use()!.click());
    await vi.waitFor(() => expect(pending).toHaveLength(1));
    flushSync(() => setHost({ ...first, documentRevision: "rev-2" }));
    await vi.waitFor(() => expect(pending.length).toBeGreaterThan(1));
    pending[0]!(reply("rev-1"));
    await settle();
    expect(changes).not.toHaveBeenCalled();

    hold = false;
    requestSources.mockImplementation(async () => reply("rev-2", offered ? root : { ...root, binding: null, reasonCode: "ConditionalOccurrence" }));
    for (const resolve of pending.splice(0)) resolve(reply("rev-2", offered ? root : { ...root, binding: null, reasonCode: "ConditionalOccurrence" }));
    if (offered) {
      await vi.waitFor(() => expect(changes).toHaveBeenCalledTimes(1));
      expect(changes.mock.calls[0]![0].customerId.expression).toEqual({ type: customerBinding.expressionType, value: customerBinding.value });
      return;
    }
    await settle();
    expect(changes).not.toHaveBeenCalled();
    // The choice is spent: a later answer that offers the source again stores nothing by itself.
    requestSources.mockImplementation(async () => reply("rev-3"));
    flushSync(() => setHost({ ...first, documentRevision: "rev-3" }));
    await settle();
    expect(changes).not.toHaveBeenCalled();
  });

  it("stores a source picked while the sources are updating, from the newer answer", async () => {
    const root = { ...sources[0]!, shape: memberShape({ kind: "scalar", type: { alias: "String", collectionKind: "Single" } }) };
    const reply = (documentRevision: string) => answer("supported", { documentRevision, memberReadsEnabled: true,
      target: { displayName: "Customer ID", constraint: null, type: { alias: "String", collectionKind: "Single" } }, sources: [root] });
    let release: () => void = () => undefined;
    const requestSources = vi.fn(async (_target: ActivityDataTarget, _signal: AbortSignal, _skip: number, _query?: ActivityDataSourceQuery) => reply("rev-1"));
    const changes = vi.fn();
    const first = host({ requestSources });
    const container = render({ dataHost: first, onChange: changes });
    await openChooser(container);
    await vi.waitFor(() => expect(dataOption("Get customer")).toBeDefined());

    requestSources.mockImplementation(() => new Promise(resolve => { release = () => resolve(reply("rev-2")); }));
    flushSync(() => setHost({ ...first, documentRevision: "rev-2" }));
    await vi.waitFor(() => expect(requestSources).toHaveBeenCalledTimes(2));
    flushSync(() => dataOption("Get customer")!.click());
    await settle();
    // Nothing is asked about the source until the sources of the saved document are here.
    expect(requestSources).toHaveBeenCalledTimes(2);
    expect(changes).not.toHaveBeenCalled();

    requestSources.mockImplementation(async () => reply("rev-2"));
    release();
    await vi.waitFor(() => expect(changes).toHaveBeenCalledTimes(1));
    expect(changes.mock.calls[0]![0].customerId.expression).toEqual({ type: customerBinding.expressionType, value: customerBinding.value });
  });

  it.each([
    ["a member", "ActivityResultMember", () => dataOption("customerId")!],
    ["the whole value", "ActivityResult", () => document.querySelector<HTMLButtonElement>(".wf-data-member-use")!]
  ])("stores %s picked during a save, once the save is done", async (_name, type, control) => {
    const { dataHost } = nestedHost();
    const changes = vi.fn();
    const container = render({ dataHost, onChange: changes });
    await openChooser(container);
    await vi.waitFor(() => expect(dataOption("Get customer")).toBeDefined());
    flushSync(() => dataOption("Get customer")!.click());
    await vi.waitFor(() => expect(dataOption("customerId")).toBeDefined());

    flushSync(() => setHost({ ...dataHost, saving: true }));
    await vi.waitFor(() => expect(chooser()?.textContent).toContain("Updating for your latest changes"));
    flushSync(() => control().click());
    await settle();
    expect(changes).not.toHaveBeenCalled();

    flushSync(() => setHost(dataHost));
    await vi.waitFor(() => expect(changes).toHaveBeenCalledTimes(1));
    expect(changes.mock.calls[0]![0].customerId.expression.type).toBe(type);
  });

  it("drops a chosen member when the author goes Back while a save lands", async () => {
    const leaf = memberShape({ kind: "scalar", type: { alias: "String", collectionKind: "Single" } });
    const root = { ...sources[0]!, shape: memberShape({ members: [{ serializedName: "customerId", displayName: "Customer ID", shape: leaf }] }) };
    const memberBinding = { expressionType: "ActivityResultMember", value: { ...customerBinding.value, memberPath: ["customerId"] } };
    const reply = (documentRevision: string, query?: ActivityDataSourceQuery) => answer("supported", { documentRevision, memberReadsEnabled: true,
      target: { displayName: "Customer ID", constraint: null, type: { alias: "String", collectionKind: "Single" } },
      sources: query?.memberPath?.length ? [{ ...root, binding: memberBinding, shape: leaf }] : [root] });
    const pending: Array<() => void> = [];
    let hold = false;
    const requestSources = vi.fn(async (_target: ActivityDataTarget, _signal: AbortSignal, _skip: number, query?: ActivityDataSourceQuery) =>
      hold ? new Promise<ActivityDataContextResult>(resolve => pending.push(() => resolve(reply("rev-2", query)))) : reply("rev-1", query));
    const changes = vi.fn();
    const first = host({ requestSources });
    const container = render({ dataHost: first, onChange: changes });
    await openChooser(container);
    await vi.waitFor(() => expect(dataOption("Get customer")).toBeDefined());
    flushSync(() => dataOption("Get customer")!.click());
    await vi.waitFor(() => expect(dataOption("customerId")).toBeDefined());

    hold = true;
    flushSync(() => dataOption("customerId")!.click());
    await vi.waitFor(() => expect(pending).toHaveLength(1));
    flushSync(() => setHost({ ...first, documentRevision: "rev-2" }));
    await vi.waitFor(() => expect(pending.length).toBeGreaterThan(1));
    flushSync(() => [...document.querySelectorAll<HTMLButtonElement>(".wf-data-member-heading button")].find(button => button.textContent === "Back")!.click());
    for (let round = 0; round < 3; round++) {
      for (const resolve of pending.splice(0)) resolve();
      await settle();
    }
    expect(changes).not.toHaveBeenCalled();
    expect(document.querySelector(".wf-data-members")).not.toBeNull();
  });

  it("browses Customer and stores the server's customerId member binding as one edit, then clears it", async () => {
    const changes = vi.fn();
    const { dataHost, memberBinding } = nestedHost();
    const container = render({ dataHost, onChange: changes });
    await openChooser(container);
    await vi.waitFor(() => expect(dataOption("Get customer")).toBeDefined());
    flushSync(() => dataOption("Get customer")!.click());
    await vi.waitFor(() => expect(dataOption("customerId")).toBeDefined());
    expect([...document.querySelectorAll("[role='option']")].every(option => !option.querySelector("button,input,select"))).toBe(true);
    expect(document.querySelector(".wf-data-member-use")?.textContent).toBe("Use whole value");
    expect(document.querySelector(".wf-data-chooser-heading")?.textContent).toContain("Input type: String");
    flushSync(() => dataOption("customerId")!.click());
    await vi.waitFor(() => expect(changes).toHaveBeenCalledTimes(1));
    expect(changes.mock.calls[0]![0].customerId.expression).toEqual({ type: memberBinding.expressionType, value: memberBinding.value });
    await vi.waitFor(() => expect(container.querySelector(".wf-data-reference-source")?.textContent).toContain("customerId"));
    expect(container.querySelector(".wf-data-reference-source")?.textContent).toContain("Get customer");
    const clear = [...container.querySelectorAll<HTMLButtonElement>("button")].find(button => button.getAttribute("aria-label") === "Clear data for Customer ID")!;
    flushSync(() => clear.click());
    expect(changes).toHaveBeenCalledTimes(2);
    expect(changes.mock.calls[1]![0]).not.toHaveProperty("customerId");
  });

  it.each([false, true])("aborts a focused choice on same-key/revision target switch (reference bridge:%s)", async viaReference => {
    const changes = vi.fn();
    const original = nestedHost();
    let finish: (() => void) | undefined;
    let signal: AbortSignal | undefined;
    const dataHost = host({ requestSources: vi.fn(async (_target, requestSignal, _skip, query) => {
      if (query?.memberPath?.length) return new Promise<ActivityDataContextResult>(resolve => { signal = requestSignal; finish = () => resolve(original.answerFor(query)); });
      return original.answerFor(query);
    }) });
    const activity = viaReference ? { nodeId: "node-1", activityVersionId: "invoice-1", inputs: [], outputs: [],
      customerId: { typeName: "System.String", expression: { type: "ActivityResult", value: customerBinding.value } } } : undefined;
    const container = render({ dataHost, activity, onChange: changes });
    if (viaReference) { await settle(); flushSync(() => container.querySelector<HTMLButtonElement>(".wf-data-reference-replace")!.click()); }
    else await openChooser(container);
    await vi.waitFor(() => expect(dataOption("Get customer")).toBeDefined());
    flushSync(() => dataOption("Get customer")!.click());
    await vi.waitFor(() => expect(dataOption("customerId")).toBeDefined());
    flushSync(() => dataOption("customerId")!.click());
    await vi.waitFor(() => expect(finish).toBeDefined());
    flushSync(() => setActivity({ nodeId: "node-2", activityVersionId: "invoice-1", inputs: [], outputs: [],
      customerId: { typeName: "System.String", expression: { type: "Literal", value: "preserved" } } }));
    expect(signal?.aborted).toBe(true);
    finish!();
    await settle();
    expect(changes).not.toHaveBeenCalled();
  });
  it("does not commit or queue a confirmation after the input becomes read-only", async () => {
    const changes = vi.fn();
    const original = nestedHost();
    let finish: (() => void) | undefined;
    let signal: AbortSignal | undefined;
    const dataHost = host({ requestSources: vi.fn(async (_target, requestSignal, _skip, query) => {
      if (query?.memberPath?.length) return new Promise<ActivityDataContextResult>(resolve => { signal = requestSignal; finish = () => resolve(original.answerFor(query)); });
      return original.answerFor(query);
    }) });
    const container = render({ dataHost, activity: { nodeId: "node-1", activityVersionId: "invoice-1", inputs: [], outputs: [],
      customerId: { typeName: "System.String", expression: { type: "Literal", value: "preserved" } } }, onChange: changes });
    await openChooser(container);
    await vi.waitFor(() => expect(dataOption("Get customer")).toBeDefined());
    flushSync(() => dataOption("Get customer")!.click());
    await vi.waitFor(() => expect(dataOption("customerId")).toBeDefined());
    flushSync(() => dataOption("customerId")!.click());
    await vi.waitFor(() => expect(finish).toBeDefined());
    flushSync(() => setReadOnly(true));
    expect(signal?.aborted).toBe(true);
    finish!(); await settle();
    expect(changes).not.toHaveBeenCalled();
    expect(document.querySelector(".wf-expression-transition-confirmation")).toBeNull();
  });

  it.each(["WorkflowRequest", "WorkflowRequestMember"])("preserves an undeclared %s until explicit clear", async kind => {
    const changes = vi.fn();
    const value = kind === "WorkflowRequest"
      ? { memberKey: "OldPayload", path: null, futureField: { preserved: true } }
      : { memberKey: "OldPayload", memberPath: ["a.b", ""], futureField: { preserved: true } };
    const dataHost = host({ findingsFor: () => [], requestSources: vi.fn(async () => answer("invalid", {
      findings: [{ path: "node-1/inputs/customerId", type: "ActivityData/UnknownInput", message: "Declare the input." }]
    })) });
    const activity = { nodeId: "node-1", activityVersionId: "invoice-1", inputs: [], outputs: [],
      customerId: { typeName: "System.String", expression: { type: kind, value } } };
    const before = JSON.stringify(activity);
    const container = render({ dataHost, activity, onChange: changes });
    await vi.waitFor(() => expect(container.querySelector(".wf-data-reference-problem")?.textContent).toContain("Declare it"));
    expect(JSON.stringify(activity)).toBe(before);
    expect(changes).not.toHaveBeenCalled();
    const replace = container.querySelector<HTMLButtonElement>("button[aria-label='Replace data for Customer ID']")!;
    expect(replace.disabled).toBe(false);
    flushSync(() => replace.click());
    await vi.waitFor(() => expect(document.querySelector(".wf-data-chooser")).not.toBeNull());
    flushSync(() => document.querySelector<HTMLElement>(".wf-data-chooser")!.dispatchEvent(new KeyboardEvent("keydown", { key: "Escape", bubbles: true })));
    expect(changes).not.toHaveBeenCalled();
    expect(JSON.stringify(activity)).toBe(before);
    flushSync(() => container.querySelector<HTMLButtonElement>("button[aria-label='Clear data for Customer ID']")!.click());
    expect(changes).toHaveBeenCalledTimes(1);
    expect(changes.mock.calls[0]![0]).not.toHaveProperty("customerId");
  });

  it("does not offer an undeclared request-name entry, including an obsolete host flag", async () => {
    const changes = vi.fn();
    const dataHost = Object.assign(host({ requestSources: vi.fn(async () => answer("supported", {
      memberReadsEnabled: true, target: { displayName: "Customer ID", constraint: null }, sources: [{ ...sources[0]!, shape: memberShape() }]
    })) }), { openWorkflowRequest: true });
    const container = render({ dataHost, onChange: changes });
    await openChooser(container);
    await vi.waitFor(() => expect(document.querySelector(".wf-data-members")).not.toBeNull());
    expect(document.querySelector("input[aria-label='Request member']")).toBeNull();
    expect(document.body.textContent).not.toContain("Open request member");
    expect(changes).not.toHaveBeenCalled();
  });

  it.each(["variable", "input"])("selects exact nested and empty keys from a %s using only server offers", async family => {
    const changes = vi.fn();
    const rootBinding = family === "variable" ? { expressionType: "Variable", value: { referenceKey: "stable-key", declaringScopeId: "scope" } }
      : { expressionType: "WorkflowRequest", value: { memberKey: "Payload", path: null } };
    const id = family === "variable" ? "variable:scope:stable-key" : "input:stable-key";
    const rootSource = { id, displayName: "Payload", binding: rootBinding, reasonCode: null, availability: "definite", activityResultSource: null,
      type: null, shape: memberShape({ state: "unknown", kind: "unknown", type: null }) };
    let commitOffer: NonNullable<ActivityDataSourceFacts["binding"]> | null = null;
    let choosing = false;
    const dataHost = host({ requestSources: vi.fn(async (_target, _signal, _skip, query) => {
      const path = [...query?.memberPath ?? []];
      const binding = path.length ? { expressionType: family === "variable" ? "VariableMember" : "WorkflowRequestMember",
        value: { ...(family === "variable" ? rootBinding.value : { memberKey: "Payload" }), memberPath: path } } : rootBinding;
      if (choosing && !commitOffer) commitOffer = binding;
      return answer("supported", { memberReadsEnabled: true, target: { displayName: "Customer ID", constraint: null },
        sources: [{ ...rootSource, binding }] });
    }) });
    const container = render({ dataHost, onChange: changes });
    await openChooser(container);
    await vi.waitFor(() => expect(dataOption("Payload")).toBeDefined());
    flushSync(() => dataOption("Payload")!.click());
    await vi.waitFor(() => expect(document.querySelector("input[aria-label='Member name']")).not.toBeNull());
    enterMemberText("Member name", "a.b");
    flushSync(() => [...document.querySelectorAll<HTMLButtonElement>("button")].find(button => button.textContent === "Open member")!.click());
    await vi.waitFor(() => expect(document.querySelector("[aria-label='Member path']")?.textContent).toContain('"a.b"'));
    await vi.waitFor(() => expect(document.querySelector<HTMLButtonElement>(".wf-data-member-use")?.disabled).toBe(false));
    flushSync(() => [...document.querySelectorAll<HTMLButtonElement>("button")].find(button => button.textContent === "Open empty member")!.click());
    await vi.waitFor(() => expect(document.querySelector("[aria-label='Member path']")?.textContent).toContain('""'));
    await vi.waitFor(() => expect(document.querySelector<HTMLButtonElement>(".wf-data-member-use")?.disabled).toBe(false));
    choosing = true;
    flushSync(() => document.querySelector<HTMLButtonElement>(".wf-data-member-use")!.click());
    await vi.waitFor(() => expect(changes).toHaveBeenCalledTimes(1));
    expect(changes.mock.calls[0]![0].customerId.expression).toMatchObject({ type: family === "variable" ? "VariableMember" : "WorkflowRequestMember",
      value: { memberPath: ["a.b", ""] } });
    expect(changes.mock.calls[0]![0].customerId.expression.value).toBe(commitOffer!.value);
  });

  // #6692: a host whose member paths split on '.' (the engine) cannot name a dotted or empty member; any other host can.
  function variableMemberHost(plainMemberNames: boolean, shape: ActivityDataShape) {
    const rootBinding = { expressionType: "Variable", value: { referenceKey: "stable-key", declaringScopeId: "scope" } };
    const rootSource = { id: "variable:scope:stable-key", displayName: "Payload", binding: rootBinding, reasonCode: null, availability: "definite",
      activityResultSource: null, type: null, shape };
    const requestSources = vi.fn(async (_target: ActivityDataTarget, _signal: AbortSignal, _skip: number, query?: ActivityDataSourceQuery) => {
      const path = [...query?.memberPath ?? []];
      const binding = path.length ? { expressionType: "VariableMember", value: { ...rootBinding.value, memberPath: path } } : rootBinding;
      return answer("supported", { memberReadsEnabled: true, target: { displayName: "Customer ID", constraint: null },
        sources: [{ ...rootSource, binding, shape: path.length ? memberShape({ state: "unknown", kind: "unknown", type: null }) : shape }] });
    });
    return { dataHost: host({ plainMemberNames, requestSources }), requestSources };
  }
  const button = (text: string) => [...document.querySelectorAll<HTMLButtonElement>("button")].find(candidate => candidate.textContent === text);

  it("refuses a dotted or empty member name while authoring on a host whose member paths split on '.'", async () => {
    const changes = vi.fn();
    const { dataHost, requestSources } = variableMemberHost(true, memberShape({ state: "unknown", kind: "unknown", type: null }));
    const container = render({ dataHost, onChange: changes });
    await openChooser(container);
    await vi.waitFor(() => expect(dataOption("Payload")).toBeDefined());
    flushSync(() => dataOption("Payload")!.click());
    await vi.waitFor(() => expect(document.querySelector("input[aria-label='Member name']")).not.toBeNull());
    // Empty: no "Open empty member", and neither the button nor Enter opens it.
    expect(button("Open empty member")).toBeUndefined();
    expect(button("Open member")!.disabled).toBe(true);
    const before = requestSources.mock.calls.length;
    flushSync(() => document.querySelector<HTMLInputElement>("input[aria-label='Member name']")!
      .dispatchEvent(new KeyboardEvent("keydown", { key: "Enter", bubbles: true })));
    expect(requestSources.mock.calls.length).toBe(before);
    enterMemberText("Member name", "a.b");
    const input = document.querySelector<HTMLInputElement>("input[aria-label='Member name']")!;
    expect(button("Open member")!.disabled).toBe(true);
    expect(input.getAttribute("aria-invalid")).toBe("true");
    const guidance = document.getElementById(input.getAttribute("aria-describedby")!)!;
    expect(guidance.textContent).toBe("This host can't name a member that contains a dot or is empty. Read the whole value and select the member in an expression.");
    const asked = requestSources.mock.calls.length;
    flushSync(() => input.dispatchEvent(new KeyboardEvent("keydown", { key: "Enter", bubbles: true })));
    expect(requestSources.mock.calls.length).toBe(asked);
    enterMemberText("Member name", "customer");
    expect(input.getAttribute("aria-invalid")).toBeNull();
    flushSync(() => button("Open member")!.click());
    await vi.waitFor(() => expect(document.querySelector("[aria-label='Member path']")?.textContent).toContain("customer"));
    expect(requestSources.mock.calls.at(-1)![3]?.memberPath).toEqual(["customer"]);
    expect(changes).not.toHaveBeenCalled();
  });

  it.each([true, false])("flags a saved dotted or empty member only where member paths split on '.' (%s)", async plainMemberNames => {
    const { dataHost } = variableMemberHost(plainMemberNames, memberShape({ state: "unknown", kind: "unknown", type: null }));
    const value = { referenceKey: "stable-key", declaringScopeId: "scope", memberPath: ["a.b", ""] };
    const activity: ActivityNode = { nodeId: "node-1", activityVersionId: "invoice-1", inputs: [], outputs: [],
      customerId: { typeName: "System.String", expression: { type: "VariableMember", value } } };
    const changes = vi.fn();
    const container = render({ activity, dataHost, onChange: changes });
    await vi.waitFor(() => expect(container.querySelector(".wf-data-reference")).not.toBeNull());
    const guidance = "This host can't name a member that contains a dot or is empty. Read the whole value and select the member in an expression.";
    const problems = () => [...container.querySelectorAll(".wf-data-reference-problem")].map(problem => problem.textContent);
    if (plainMemberNames) await vi.waitFor(() => expect(problems()).toContain(guidance));
    else { await settle(); expect(problems()).not.toContain(guidance); }
    expect(changes).not.toHaveBeenCalled();
  });

  it.each([true, false])("lists dotted and empty members as unavailable only where member paths split on '.' (%s)", async plainMemberNames => {
    const member = (serializedName: string) => ({ serializedName, displayName: serializedName,
      shape: memberShape({ kind: "scalar", type: { alias: "String", collectionKind: "Single" } }) });
    const { dataHost, requestSources } = variableMemberHost(plainMemberNames, memberShape({ members: [member("a.b"), member(""), member("customer")] }));
    const container = render({ dataHost, onChange: vi.fn() });
    await openChooser(container);
    await vi.waitFor(() => expect(dataOption("Payload")).toBeDefined());
    flushSync(() => dataOption("Payload")!.click());
    await vi.waitFor(() => expect(document.querySelectorAll("[role='listbox'][aria-label='Members'] [role='option']").length).toBe(3));
    const options = [...document.querySelectorAll<HTMLButtonElement>("[role='listbox'][aria-label='Members'] [role='option']")];
    const [dotted, empty, plain] = options;
    for (const refused of [dotted!, empty!]) {
      expect(refused.getAttribute("aria-disabled")).toBe(plainMemberNames ? "true" : null);
      expect(refused.textContent?.includes("Read the whole value and select the member in an expression.")).toBe(plainMemberNames);
    }
    expect(plain!.getAttribute("aria-disabled")).toBeNull();
    const asked = requestSources.mock.calls.length;
    flushSync(() => dotted!.click());
    if (plainMemberNames) expect(requestSources.mock.calls.length).toBe(asked);
    else await vi.waitFor(() => expect(requestSources.mock.calls.at(-1)![3]?.memberPath).toEqual(["a.b"]));
  });

  it.each(["ValueFlow/UnavailableProducer", "ActivityData/UnknownMember", "ActivityData/UnknownInput"])("shows current unsaved reference refusal %s without saved findings or an edit", async type => {
    const changes = vi.fn();
    const { memberBinding } = nestedHost();
    const dataHost = host({ documentRevision: "unsaved-2", findingsFor: () => [], requestSources: vi.fn(async () => answer("invalid", {
      documentRevision: "unsaved-2", memberReadsEnabled: true, target: { displayName: "LEAK", type: { alias: "LEAK", collectionKind: "Single" }, constraint: null },
      sources: [{ ...sources[0]!, displayName: "LEAK", binding: memberBinding, shape: memberShape({ type: { alias: "LEAK", collectionKind: "Single" } }) }],
      findings: [{ path: "node-1/inputs/customerId", type, message: "Raw server text is not presentation authority." }]
    })) });
    const container = render({ dataHost, onChange: changes, activity: {
      nodeId: "node-1", activityVersionId: "invoice-1", inputs: [], outputs: [],
      customerId: { typeName: "System.String", expression: { type: memberBinding.expressionType, value: memberBinding.value } }
    } });
    await vi.waitFor(() => expect(container.querySelector(".wf-data-reference-problem")?.textContent).toContain(type === "ActivityData/UnknownInput" ? "Declare it" : "Replace it or clear it"));
    expect(container.textContent).not.toContain("LEAK");
    expect(container.textContent).not.toContain("Raw server text");
    expect(changes).not.toHaveBeenCalled();
    expect(container.querySelector<HTMLButtonElement>("button[aria-label='Replace data for Customer ID']")?.disabled).toBe(false);
    const clear = container.querySelector<HTMLButtonElement>("button[aria-label='Clear data for Customer ID']")!;
    expect(clear.disabled).toBe(false);
    flushSync(() => clear.click());
    expect(changes).toHaveBeenCalledTimes(1);
    expect(changes.mock.calls[0]![0]).not.toHaveProperty("customerId");
  });

  it("does not present a refused finding belonging to another target or an older document", async () => {
    const { memberBinding } = nestedHost();
    const first = host({ requestSources: vi.fn(async () => answer("invalid", { findings: [
      { path: "other/inputs/customerId", type: "ValueFlow/UnavailableProducer", message: "Other target" }
    ] })) });
    const container = render({ dataHost: first, activity: { nodeId: "node-1", activityVersionId: "invoice-1", inputs: [], outputs: [],
      customerId: { typeName: "System.String", expression: { type: memberBinding.expressionType, value: memberBinding.value } } } });
    await settle();
    expect(container.querySelector(".wf-data-reference-problem")).toBeNull();
    let finish: (() => void) | undefined;
    let signal: AbortSignal | undefined;
    flushSync(() => setHost({ ...first, documentRevision: "rev-2", requestSources: async (_target, requestSignal) => new Promise<ActivityDataContextResult>(resolve => {
      signal = requestSignal; finish = () => resolve(answer("invalid", { documentRevision: "rev-2", findings: [
        { path: "node-1/inputs/customerId", type: "ActivityData/UnknownMember", message: "Old document" }
      ] }));
    }) }));
    await vi.waitFor(() => expect(finish).toBeDefined());
    flushSync(() => setHost({ ...first, documentRevision: "rev-3" }));
    expect(signal?.aborted).toBe(true);
    finish!(); await settle();
    expect(container.querySelector(".wf-data-reference-problem")).toBeNull();
  });

  it("keeps an out-of-scope stored member intact without replacement or clear actions", async () => {
    const changes = vi.fn();
    const { memberBinding } = nestedHost();
    const stored = { ...memberBinding.value, futureField: { retained: true } };
    const container = render({ dataHost: null, onChange: changes, activity: {
      nodeId: "node-1", activityVersionId: "invoice-1", inputs: [], outputs: [],
      customerId: { typeName: "System.String", expression: { type: "ActivityResultMember", value: stored } }
    } });
    await settle();
    expect(container.textContent).toContain("The reference is preserved");
    expect([...container.querySelectorAll("button")].some(button => /^(Replace|Clear)$/.test(button.textContent ?? ""))).toBe(false);
    expect(changes).not.toHaveBeenCalled();
    expect(stored.futureField).toEqual({ retained: true });
  });

  it("supports keyboard member selection, internal Tab and Escape without committing a browsed object", async () => {
    const changes = vi.fn();
    const container = render({ dataHost: nestedHost().dataHost, onChange: changes });
    await openChooser(container);
    await vi.waitFor(() => expect(dataOption("Get customer")).toBeDefined());
    flushSync(() => { dataOption("Get customer")!.focus(); dataOption("Get customer")!.dispatchEvent(new KeyboardEvent("keydown", { key: "Enter", bubbles: true })); });
    await vi.waitFor(() => expect(dataOption("customerId")).toBeDefined());
    await settle();
    flushSync(() => dataOption("customerId")!.focus());
    flushSync(() => dataOption("customerId")!.dispatchEvent(new KeyboardEvent("keydown", { key: "Tab", shiftKey: true, bubbles: true })));
    expect(document.activeElement).toBe(document.querySelector(".wf-data-member-use"));
    expect(changes).not.toHaveBeenCalled();
    flushSync(() => document.activeElement!.dispatchEvent(new KeyboardEvent("keydown", { key: "Escape", bubbles: true })));
    await vi.waitFor(() => expect(document.querySelector(".wf-data-members")).toBeNull());
    expect(document.activeElement).toBe(fieldMenuTrigger(container));
    expect(changes).not.toHaveBeenCalled();
  });

  it.each(["whole fallback", "wrong path", "legacy path"])("rejects a malformed focused %s offer without changing authored data", async malformed => {
    const changes = vi.fn();
    const original = nestedHost();
    const dataHost = host({ requestSources: vi.fn(async (_target, _signal, _skip, query) => {
      const result = original.answerFor(query);
      if (!query?.memberPath?.length) return result;
      const binding = malformed === "whole fallback" ? customerBinding : { ...original.memberBinding,
        value: { ...original.memberBinding.value, ...(malformed === "wrong path" ? { memberPath: ["wrong"] } : { path: null }) } };
      return { ...result, sources: [{ ...result.sources[0]!, binding }] };
    }) });
    const container = render({ dataHost, onChange: changes });
    await openChooser(container);
    await vi.waitFor(() => expect(dataOption("Get customer")).toBeDefined());
    flushSync(() => dataOption("Get customer")!.click());
    await vi.waitFor(() => expect(dataOption("customerId")).toBeDefined());
    flushSync(() => dataOption("customerId")!.click());
    await vi.waitFor(() => expect(changes.mock.calls.length > 0 || document.querySelector(".wf-data-members [role='alert'],.wf-data-members [role='status']") != null).toBe(true));
    expect(changes).not.toHaveBeenCalled();
    expect(document.querySelector<HTMLButtonElement>(".wf-data-member-use")?.disabled).toBe(true);
  });

  it("drops a late focused choice after Back and Escape, restoring focus without an edit", async () => {
    const changes = vi.fn();
    const original = nestedHost();
    let finish: (() => void) | undefined;
    let signal: AbortSignal | undefined;
    const dataHost = host({ requestSources: vi.fn(async (_target, requestSignal, _skip, query) => {
      if (query?.memberPath?.length) return new Promise<ActivityDataContextResult>(resolve => {
        signal = requestSignal; finish = () => resolve(original.answerFor(query));
      });
      return original.answerFor(query);
    }) });
    const container = render({ dataHost, onChange: changes });
    await openChooser(container);
    await vi.waitFor(() => expect(dataOption("Get customer")).toBeDefined());
    flushSync(() => dataOption("Get customer")!.click());
    await vi.waitFor(() => expect(dataOption("customerId")).toBeDefined());
    flushSync(() => dataOption("customerId")!.click());
    await vi.waitFor(() => expect(finish).toBeDefined());
    flushSync(() => [...document.querySelectorAll<HTMLButtonElement>(".wf-data-members button")].find(button => button.textContent === "Back")!.click());
    expect(signal?.aborted).toBe(true);
    finish!(); await settle();
    expect(changes).not.toHaveBeenCalled();
    await vi.waitFor(() => expect(document.activeElement).toBe(dataOption("customerId")));
    flushSync(() => [...document.querySelectorAll<HTMLButtonElement>(".wf-data-members button")].find(button => button.textContent === "Back")!.click());
    await vi.waitFor(() => expect(document.activeElement).toBe(dataOption("Get customer")));
    flushSync(() => document.querySelector(".wf-data-members")!.dispatchEvent(new KeyboardEvent("keydown", { key: "Escape", bubbles: true })));
    await vi.waitFor(() => expect(document.querySelector(".wf-data-members")).toBeNull());
    expect(document.activeElement?.getAttribute("aria-label")).toBe("Options for Customer ID");
  });

  it("retries a focused failure and falls back to whole-output browsing when capability is withdrawn", async () => {
    const changes = vi.fn();
    const original = nestedHost();
    let fail = true;
    let enabled = true;
    const dataHost = host({ requestSources: vi.fn(async (_target, _signal, _skip, query) => {
      if (query?.source && fail) { fail = false; throw new Error("temporary network failure"); }
      if (query?.memberPath?.length) enabled = false;
      return enabled ? original.answerFor(query) : answer("supported", { memberReadsEnabled: false, sources: [original.root] });
    }) });
    const container = render({ dataHost, onChange: changes });
    await openChooser(container);
    await vi.waitFor(() => expect(dataOption("Get customer")).toBeDefined());
    flushSync(() => dataOption("Get customer")!.click());
    await vi.waitFor(() => expect(document.querySelector(".wf-data-members [role='alert']")?.textContent).toContain("couldn't load"));
    expect(changes).not.toHaveBeenCalled();
    flushSync(() => [...document.querySelectorAll<HTMLButtonElement>(".wf-data-members button")].find(button => button.textContent === "Retry")!.click());
    await vi.waitFor(() => expect(dataOption("customerId")).toBeDefined());
    flushSync(() => dataOption("customerId")!.click());
    await vi.waitFor(() => expect(document.querySelector(".wf-data-members")).toBeNull());
    expect(option("Whole output", "Get customer")).toBeDefined();
    expect(changes).not.toHaveBeenCalled();
  });

  it("purges cached sources when a focused request loses access", async () => {
    const changes = vi.fn();
    const original = nestedHost();
    const dataHost = host({ requestSources: vi.fn(async (_target, _signal, _skip, query) => query?.memberPath?.length
      ? answer("denied") : original.answerFor(query)) });
    const container = render({ dataHost, onChange: changes });
    await openChooser(container);
    await vi.waitFor(() => expect(dataOption("Get customer")).toBeDefined());
    flushSync(() => dataOption("Get customer")!.click());
    await vi.waitFor(() => expect(dataOption("customerId")).toBeDefined());
    flushSync(() => dataOption("customerId")!.click());
    await vi.waitFor(() => expect(document.querySelector(".wf-data-members")).toBeNull());
    expect(document.querySelector("[role='option']")).toBeNull();
    expect(document.querySelector(".wf-data-chooser")?.textContent).toContain("permission");
    expect(changes).not.toHaveBeenCalled();
  });

});

function enterMemberText(label: string, value: string) {
  const input = document.querySelector<HTMLInputElement>(`input[aria-label="${label}"]`)!;
  flushSync(() => {
    Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, "value")!.set!.call(input, value);
    input.dispatchEvent(new Event("input", { bubbles: true }));
  });
}

describe("Expression insertion and member reads", () => {
  // Owner decision (17 Nov): with member reads off, expression insertion offers whole values only, as the native chooser does.
  const leaf = memberShape({ kind: "scalar", type: { alias: "String", collectionKind: "Single" } });
  const customerParameter = { kind: "ActivityResult" as const, producerNodeId: "get-customer", projectionKey: "$result", isOptional: false };
  const payloadParameter = { kind: "Variable" as const, declaringScopeNodeId: "workflow", variableKey: "payload" };
  const listing = (path: readonly string[]): ActivityDataSourceFacts[] => [
    { id: "activity:get-customer:$result", displayName: "get-customer", binding: null, reasonCode: null, availability: "definite",
      activityResultSource: { producerNodeId: "get-customer", projectionKey: "$result" }, parameterSource: customerParameter },
    { id: "variable:workflow:payload", displayName: "Payload", binding: null, reasonCode: null, availability: "definite",
      activityResultSource: null, parameterSource: payloadParameter }
  ].map(source => {
    const shape = path.length ? leaf : memberShape({ members: [{ serializedName: "customerId", displayName: "Customer ID", shape: leaf }] });
    return { ...source, parameterPath: [...path], type: shape.type, shape };
  });
  function expressionHost(memberReadsEnabled: boolean) {
    const requestSources = vi.fn(async (_target: ActivityDataTarget, _signal: AbortSignal, _skip: number, query?: ActivityDataSourceQuery) => {
      const path = query?.memberPath ?? [];
      const sources = listing(path).filter(source => !query?.parameterSource || JSON.stringify(source.parameterSource) === JSON.stringify(query.parameterSource));
      return answer("supported", { memberReadsEnabled, expressionParametersEnabled: true, expressionType: "JavaScript", snapshotHash: "hash", contextRevision: "context",
        target: { displayName: "Customer ID", target: { nodeId: "node-1", inputKey: "customerId" }, constraint: null, type: { alias: "String", collectionKind: "Single" } }, sources });
    });
    return { requestSources, dataHost: host({ requestSources }) };
  }
  function renderExpressionBrowser(dataHost: ActivityDataSelectionHost, onInsert: (result: ActivityDataContextResult, source: ActivityDataSourceFacts) => void) {
    const container = document.createElement("div");
    document.body.appendChild(container);
    const root = createRoot(container);
    function Harness() {
      const anchor = React.useRef<HTMLButtonElement>(null);
      const [open, setOpen] = React.useState(false);
      React.useEffect(() => setOpen(true), []);
      return <>
        <button ref={anchor} type="button">Insert data</button>
        {open ? <ActivityDataBrowser host={dataHost} target={{ nodeId: "node-1", inputKey: "customerId" }} inputLabel="Customer ID" anchorRef={anchor} open
          current={null} onSelect={() => undefined} onClose={() => setOpen(false)} expression={{ type: "JavaScript", onSelect: onInsert }} /> : null}
      </>;
    }
    flushSync(() => root.render(<Harness />));
    mounted = { root, container };
  }
  const memberNavigation = () => document.querySelector(".wf-data-chooser nav[aria-label='Member path'], .wf-data-chooser [role='listbox'][aria-label='Members'], .wf-data-chooser input[aria-label='Member name']");

  it("keeps dotted and empty member names in expression insertion on a host whose binding paths split on '.'", async () => {
    // The expression reads the whole value and selects the member itself, which is the engine's own guidance (#6692).
    const requestSources = vi.fn(async (_target: ActivityDataTarget, _signal: AbortSignal, _skip: number, query?: ActivityDataSourceQuery) => {
      const path = query?.memberPath ?? [];
      const open = memberShape({ state: "unknown", kind: "unknown", type: null });
      const shape = path.length ? open : memberShape({ members: [{ serializedName: "a.b", displayName: "a.b", shape: open }] });
      const sources = listing(path).map(source => ({ ...source, shape, type: shape.type }))
        .filter(source => !query?.parameterSource || JSON.stringify(source.parameterSource) === JSON.stringify(query.parameterSource));
      return answer("supported", { memberReadsEnabled: true, expressionParametersEnabled: true, expressionType: "JavaScript", snapshotHash: "hash", contextRevision: "context",
        target: { displayName: "Customer ID", target: { nodeId: "node-1", inputKey: "customerId" }, constraint: null, type: { alias: "String", collectionKind: "Single" } }, sources });
    });
    renderExpressionBrowser(host({ requestSources, plainMemberNames: true }), vi.fn());
    await vi.waitFor(() => expect(dataOption("Payload")).toBeDefined());
    flushSync(() => dataOption("Payload")!.click());
    await vi.waitFor(() => expect(dataOption("a.b")).toBeDefined());
    expect(dataOption("a.b")!.getAttribute("aria-disabled")).toBeNull();
    expect(document.body.textContent).not.toContain("Read the whole value and select the member in an expression.");
    flushSync(() => dataOption("a.b")!.click());
    await vi.waitFor(() => expect(requestSources.mock.calls.at(-1)![3]?.memberPath).toEqual(["a.b"]));
    await vi.waitFor(() => expect(document.querySelector("input[aria-label='Member name']")).not.toBeNull());
    await vi.waitFor(() => expect(document.querySelector<HTMLInputElement>("input[aria-label='Member name']")!.disabled).toBe(false));
    expect([...document.querySelectorAll("button")].some(candidate => candidate.textContent === "Open empty member")).toBe(true);

    // A second Enter, before the answer to the first is in, opens nothing else.
    enterMemberText("Member name", "address");
    const input = document.querySelector<HTMLInputElement>("input[aria-label='Member name']")!;
    for (let press = 0; press < 2; press++)
      flushSync(() => input.dispatchEvent(new KeyboardEvent("keydown", { key: "Enter", bubbles: true })));
    await settle();
    expect(requestSources.mock.calls.at(-1)![3]?.memberPath).toEqual(["a.b", "address"]);
  });

  it("with member reads off, lists whole outputs and variables without member navigation and inserts a whole object", async () => {
    const { dataHost, requestSources } = expressionHost(false);
    const onInsert = vi.fn();
    renderExpressionBrowser(dataHost, onInsert);
    await vi.waitFor(() => expect(dataOption("Payload")).toBeDefined());
    expect(document.querySelector(".wf-data-chooser")?.textContent).toContain("Input type: ");
    expect(dataOption("Get customer")!.getAttribute("aria-disabled")).not.toBe("true");
    expect.soft(document.querySelectorAll(".wf-data-members [role='option'] svg")).toHaveLength(0);
    flushSync(() => dataOption("Get customer")!.click());
    expect.soft(memberNavigation()).toBeNull();
    await vi.waitFor(() => expect(onInsert).toHaveBeenCalledTimes(1));
    expect(onInsert.mock.calls[0]![1]).toMatchObject({ parameterSource: customerParameter, parameterPath: [] });
    expect(memberNavigation()).toBeNull();
    expect(requestSources.mock.calls[1]![3]).toEqual({ expressionType: "JavaScript", parameterSource: customerParameter, expectedSnapshotHash: "hash", memberPath: [] });
    expect(requestSources.mock.calls.every(call => (call[3]?.memberPath ?? []).length === 0)).toBe(true);
  });

  it("returns to the sources once, without a request loop, when a member answer withdraws member reads", async () => {
    // The listing and the source root say member reads are on; the member answer says they are off.
    const requestSources = vi.fn(async (_target: ActivityDataTarget, _signal: AbortSignal, _skip: number, query?: ActivityDataSourceQuery) => {
      const path = query?.memberPath ?? [];
      const sources = listing(path).filter(source => !query?.parameterSource || JSON.stringify(source.parameterSource) === JSON.stringify(query.parameterSource));
      return answer("supported", { memberReadsEnabled: path.length === 0, expressionParametersEnabled: true, expressionType: "JavaScript", snapshotHash: "hash", contextRevision: "context",
        target: { displayName: "Customer ID", target: { nodeId: "node-1", inputKey: "customerId" }, constraint: null, type: { alias: "String", collectionKind: "Single" } }, sources });
    });
    const onInsert = vi.fn();
    renderExpressionBrowser(host({ requestSources }), onInsert);
    await vi.waitFor(() => expect(dataOption("Get customer")).toBeDefined());
    flushSync(() => dataOption("Get customer")!.click());
    await vi.waitFor(() => expect(dataOption("customerId")).toBeDefined());
    flushSync(() => dataOption("customerId")!.click());
    await new Promise(resolve => setTimeout(resolve, 500));
    // Listing, source root, member, and at most one refreshed listing.
    expect(requestSources.mock.calls.length).toBeLessThanOrEqual(4);
    await vi.waitFor(() => expect(dataOption("Get customer")).toBeDefined());
    expect(document.querySelector(".wf-data-chooser nav[aria-label='Member path']")).toBeNull();
    expect(onInsert).not.toHaveBeenCalled();
    // The panel stays usable: the source can be opened again.
    flushSync(() => dataOption("Get customer")!.click());
    await vi.waitFor(() => expect(dataOption("customerId")).toBeDefined());
    expect(onInsert).not.toHaveBeenCalled();
  });

  it("returns to the sources once when the server refuses an expression member path because member reads are off", async () => {
    // The listing still says member reads are on; the server refuses the member path itself (#4754).
    const requestSources = vi.fn(async (_target: ActivityDataTarget, _signal: AbortSignal, _skip: number, query?: ActivityDataSourceQuery) => {
      const path = query?.memberPath ?? [];
      if (path.length > 0) return answer("invalid", { findings: [{ path: "node-1/inputs/customerId", type: "ActivityData/UnsupportedMemberBinding",
        message: "Member reads are off on this server, so expression insertion cannot select a member of this source. Insert the whole value and write the member access in the expression." }] });
      const sources = listing(path).filter(source => !query?.parameterSource || JSON.stringify(source.parameterSource) === JSON.stringify(query.parameterSource));
      return answer("supported", { memberReadsEnabled: true, expressionParametersEnabled: true, expressionType: "JavaScript", snapshotHash: "hash", contextRevision: "context",
        target: { displayName: "Customer ID", target: { nodeId: "node-1", inputKey: "customerId" }, constraint: null, type: { alias: "String", collectionKind: "Single" } }, sources });
    });
    const onInsert = vi.fn();
    renderExpressionBrowser(host({ requestSources }), onInsert);
    await vi.waitFor(() => expect(dataOption("Get customer")).toBeDefined());
    flushSync(() => dataOption("Get customer")!.click());
    await vi.waitFor(() => expect(dataOption("customerId")).toBeDefined());
    flushSync(() => dataOption("customerId")!.click());
    await new Promise(resolve => setTimeout(resolve, 500));
    // Listing, source root, refused member, and exactly one refreshed listing.
    expect(requestSources.mock.calls).toHaveLength(4);
    expect(requestSources.mock.calls.filter(call => (call[3]?.memberPath ?? []).length > 0)).toHaveLength(1);
    expect(requestSources.mock.calls[3][3]?.parameterSource).toBeUndefined();
    expect(requestSources.mock.calls[3][3]?.memberPath ?? []).toEqual([]);
    await vi.waitFor(() => expect(dataOption("Get customer")).toBeDefined());
    expect(document.querySelector(".wf-data-chooser nav[aria-label='Member path']")).toBeNull();
    expect(document.querySelector(".wf-data-chooser [role='alert']")).toBeNull();
    expect(onInsert).not.toHaveBeenCalled();
  });

  it("with member reads on, keeps member navigation and inserts the chosen member", async () => {
    const { dataHost, requestSources } = expressionHost(true);
    const onInsert = vi.fn();
    renderExpressionBrowser(dataHost, onInsert);
    await vi.waitFor(() => expect(dataOption("Get customer")).toBeDefined());
    expect(dataOption("Get customer")!.querySelector("svg")).not.toBeNull();
    flushSync(() => dataOption("Get customer")!.click());
    await vi.waitFor(() => expect(dataOption("customerId")).toBeDefined());
    expect(memberNavigation()).not.toBeNull();
    expect(onInsert).not.toHaveBeenCalled();
    flushSync(() => dataOption("customerId")!.click());
    await vi.waitFor(() => expect(onInsert).toHaveBeenCalledTimes(1));
    expect(onInsert.mock.calls[0]![1]).toMatchObject({ parameterSource: customerParameter, parameterPath: ["customerId"] });
    expect(requestSources.mock.calls.at(-1)![3]).toEqual({ expressionType: "JavaScript", parameterSource: customerParameter, expectedSnapshotHash: "hash",
      memberPath: ["customerId"], includeMemberShapes: true });
  });
});
