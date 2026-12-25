import React, { createRef, useState } from "react";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { flushSync } from "react-dom";
import { createRoot, type Root } from "react-dom/client";
import type { Node } from "@xyflow/react";
import { activityDragDataType } from "../../editor/constants";
import type { WorkflowNodeAvailabilityLookup } from "../../editor/editorTypes";
import { SequenceDesigner, sequenceNodeDragDataType } from "../SequenceDesigner";
import { sequencePreviewPreferenceStorageKey, setSequenceActivityPreviewEnabled } from "../sequencePreviewPreference";
import { buildCanvas, createActivityNode, getChildSlots } from "../../workflow-model/workflowAdapter";
import type { ChildSlot, WorkflowNodeData, WorkflowRuntimeNodeOverlay } from "../../workflow-model/workflowAdapter";
import { ifActivity, ifNode, leafNode, sequenceActivity, sequenceNode, writeLine } from "../../__tests__/fixtures";

let container: HTMLDivElement;
let root: Root;

beforeEach(() => {
  setSequenceActivityPreviewEnabled(false);
  container = document.createElement("div");
  document.body.appendChild(container);
  root = createRoot(container);
});

afterEach(() => {
  flushSync(() => root.unmount());
  container.remove();
});

describe("SequenceDesigner", () => {
  it.each([
    { previous: "four", restored: ["one", "two"], primary: "two", key: "ArrowDown", expected: ["one", "two", "three"] },
    { previous: "one", restored: ["two", "three"], primary: "two", key: "ArrowUp", expected: ["one", "two", "three"] }
  ])("extends the host-restored range from $primary using $key instead of the abandoned pointer anchor", ({ previous, restored, primary, key, expected }) => {
    const host = mountRangeHost();
    flushSync(() => stepButton(previous).click());
    flushSync(() => host.restore(restored, primary));
    flushSync(() => stepButton(primary).dispatchEvent(new KeyboardEvent("keydown", { key, shiftKey: true, bubbles: true })));
    expect(host.selected()).toEqual(expected);
  });
  it("retains a modifier-click anchor while extending its own range", () => {
    const host = mountRangeHost();
    flushSync(() => stepButton("one").click());
    flushSync(() => stepButton("three").dispatchEvent(new MouseEvent("click", { ctrlKey: true, bubbles: true })));
    flushSync(() => stepButton("four").dispatchEvent(new MouseEvent("click", { shiftKey: true, bubbles: true })));
    expect(host.selected()).toEqual(["three", "four"]);
  });
  it("offers a workflow-start toggle only on editable trigger steps", () => {
    const onSetWorkflowStart = vi.fn();
    const trigger = workflowNode("endpoint", "Http Endpoint", { workflowStartEnabled: true });
    const { render } = mount([trigger], { selectedNodeId: "endpoint", onSetWorkflowStart });
    const toggle = container.querySelector<HTMLButtonElement>("button[aria-label='Start new workflows from Http Endpoint']")!;
    expect(toggle).toBeTruthy();
    expect(toggle.getAttribute("aria-pressed")).toBe("true");
    click(toggle);
    expect(onSetWorkflowStart).toHaveBeenCalledWith("endpoint", false);
    render([{ ...trigger, data: { ...trigger.data, workflowStartEnabled: false } }]);
    const disabledToggle = container.querySelector<HTMLButtonElement>("button[aria-label='Start new workflows from Http Endpoint']")!;
    expect(disabledToggle.getAttribute("aria-pressed")).toBe("false");
    click(disabledToggle);
    expect(onSetWorkflowStart).toHaveBeenLastCalledWith("endpoint", true);
    render([trigger], { readOnly: true });
    expect(container.querySelector("button[aria-label='Start new workflows from Http Endpoint']")).toBeNull();
    render([workflowNode("endpoint", "Write Line")]);
    expect(container.querySelector("button[title='Enable workflow start']")).toBeNull();
  });
  it("renders readable cards with accessible step positions and implicit connectors", () => {
    const { ref } = mount([
      workflowNode("first", "Start", { summary: "Runs first" }),
      workflowNode("second", "Write Line"),
      workflowNode("third", "Finish")
    ]);

    expect(cardLabels()).toEqual(["Start", "Write Line", "Finish"]);
    expect([...container.querySelectorAll(".wf-sequence-step")].map(item => item.getAttribute("aria-label"))).toEqual(["1. Start", "2. Write Line", "3. Finish"]);
    expect(container.querySelectorAll(".wf-sequence-connector")).toHaveLength(2);
    expect(container.querySelector(".wf-sequence-summary")?.textContent).toBe("Runs first");
    expect(container.querySelector(".wf-sequence-step[data-id='second']")?.getAttribute("data-graph-node-id")).toBe("second");
    expect(ref.current).toBe(container.querySelector(".wf-sequence-designer"));
  });

  it("renders empty If branches from the catalog as sequence child slots", () => {
    const activity = createActivityNode(ifActivity, "if");
    mount([workflowNode("if", "If", { childSlots: getChildSlots(activity, ifActivity) })]);

    expect([...container.querySelectorAll<HTMLButtonElement>(".wf-sequence-slot")].map(slot => slot.getAttribute("aria-label")))
      .toEqual(["Open Then, Empty", "Open Else, Empty"]);
  });

  it("previews If children inside their owner without navigating or changing the outer sequence", () => {
    const owner = sequenceNode("root", [ifNode("if", leafNode("notify")), leafNode("next")]);
    const { nodes } = buildCanvas({ owner, slot: getChildSlots(owner, sequenceActivity)[0] },
      [ifActivity, writeLine], [], activity => activity.nodeId === "notify" ? "Welcome back" : undefined,
      [{ nodeId: "notify", displayName: "Greet customer" }]);
    const { callbacks } = mount(nodes);
    const card = stepButton("if").closest("article")!;
    const toggle = container.querySelector<HTMLButtonElement>(".wf-sequence-preview-setting")!;
    const then = card.querySelector<HTMLButtonElement>("button[aria-label='Open Then, 1 activity']")!;
    const otherwise = card.querySelector<HTMLButtonElement>("button[aria-label='Open Else, Empty']")!;

    expect(toggle.getAttribute("aria-pressed")).toBe("false");
    expect(then.textContent).not.toContain("Greet customer");
    click(toggle);
    expect(toggle.getAttribute("aria-pressed")).toBe("true");
    expect(then.textContent).toContain("Greet customer");
    expect(then.textContent).toContain("Welcome back");
    expect(otherwise.textContent).toContain("Empty");
    expect(cardLabels()).toEqual(["If", "Write Line"]);
    expect(container.querySelectorAll(".wf-sequence-connector")).toHaveLength(1);
    expect(callbacks.onSelect).not.toHaveBeenCalled();
    expect(callbacks.onOpenSlot).not.toHaveBeenCalled();
    click(otherwise);
    expect(callbacks.onOpenSlot).toHaveBeenCalledWith("if", "If", nodes[0].data.childSlots[1]);
    click(toggle);
    expect(then.textContent).not.toContain("Greet customer");
  });

  it("shares the preview setting across mounted sequence canvases", () => {
    const owner = sequenceNode("root", [ifNode("if", leafNode("notify"))]);
    const { nodes } = buildCanvas({ owner, slot: getChildSlots(owner, sequenceActivity)[0] },
      [ifActivity, writeLine], [], undefined, [{ nodeId: "notify", displayName: "Greet customer" }]);
    const firstRef = createRef<HTMLDivElement>();
    const secondRef = createRef<HTMLDivElement>();
    const designer = (canvasRef: typeof firstRef) => <SequenceDesigner nodes={nodes} selectedNodeId={null} readOnly
      canvasRef={canvasRef} onSelect={() => {}} onOpenSlot={() => {}} />;
    flushSync(() => root.render(<>{designer(firstRef)}{designer(secondRef)}</>));

    const toggles = [...container.querySelectorAll<HTMLButtonElement>(".wf-sequence-preview-setting")];
    expect(toggles.map(toggle => toggle.getAttribute("aria-pressed"))).toEqual(["false", "false"]);
    click(toggles[0]);
    expect([...container.querySelectorAll<HTMLButtonElement>(".wf-sequence-preview-setting")].map(toggle => toggle.getAttribute("aria-pressed")))
      .toEqual(["true", "true"]);
    expect(container.querySelectorAll(".wf-sequence-child")).toHaveLength(2);
  });

  it("responds to another tab changing the stored preference", () => {
    mount([workflowNode("if", "If", { childSlots: [childSlot("then", "Then", [workflowNodeActivity("child")])] })], { readOnly: true });

    flushSync(() => window.dispatchEvent(new StorageEvent("storage", { key: sequencePreviewPreferenceStorageKey, newValue: "true" })));

    expect(container.querySelector<HTMLButtonElement>(".wf-sequence-preview-setting")?.getAttribute("aria-pressed")).toBe("true");
    expect(container.querySelector(".wf-sequence-child")).not.toBeNull();
  });

  it("loads a stored preview preference when a sequence canvas mounts", () => {
    window.localStorage.setItem(sequencePreviewPreferenceStorageKey, "true");
    mount([workflowNode("if", "If")], { readOnly: true });

    expect(container.querySelector<HTMLButtonElement>(".wf-sequence-preview-setting")?.getAttribute("aria-pressed")).toBe("true");
  });

  it("keeps the preview toggle usable when browser storage is blocked", () => {
    const setItem = vi.spyOn(Storage.prototype, "setItem").mockImplementation(() => { throw new DOMException("Blocked"); });
    mount([workflowNode("if", "If", { childSlots: [childSlot("then", "Then", [workflowNodeActivity("child")])] })], { readOnly: true });

    click(container.querySelector<HTMLButtonElement>(".wf-sequence-preview-setting")!);

    expect(container.querySelector<HTMLButtonElement>(".wf-sequence-preview-setting")?.getAttribute("aria-pressed")).toBe("true");
    expect(container.querySelector(".wf-sequence-child")).not.toBeNull();
    setItem.mockRestore();
  });

  it("previews a non-conditional body in order and offers no preview for outcome ports alone", () => {
    const body = sequenceNode("body", [leafNode("one"), leafNode("two")]);
    const owner = sequenceNode("root", [body]);
    const { nodes } = buildCanvas({ owner, slot: getChildSlots(owner, sequenceActivity)[0] },
      [sequenceActivity, writeLine], [], undefined, [{ nodeId: "two", displayName: "Notify buyer" }]);
    const leaf = workflowNode("result", "Decision", { sourcePorts: ["Yes", "No"].map(name => ({ name, displayName: name })) });
    const { callbacks } = mount([...nodes, leaf], { readOnly: true });

    click(container.querySelector<HTMLButtonElement>(".wf-sequence-preview-setting")!);
    expect(stepButton("result").closest("article")!.querySelector(".wf-sequence-slot-list")).toBeNull();
    const open = container.querySelector<HTMLButtonElement>("button[aria-label='Open Activities, 2 steps']")!;
    expect(open.textContent).toMatch(/Write Line.*Notify buyer/);
    expect(container.querySelector(".wf-sequence-insert, .wf-sequence-actions")).toBeNull();
    click(open);
    expect(callbacks.onOpenSlot).toHaveBeenCalledWith("body", "Sequence", nodes[0].data.childSlots[0]);
  });

  it("hides a version-hash type caption and keeps the catalog name as the card title", () => {
    mount([workflowNode("event", "Event", {
      activityTypeKey: undefined,
      activityVersionId: "1.0.0+e26c11bd94bc7a99d6cd0c522ada89961ef72aa5",
      summary: '"ux-qa-wait-2"'
    })]);

    expect(container.querySelector(".wf-sequence-title")?.textContent).toBe("Event");
    expect(container.querySelector(".wf-sequence-type")).toBeNull();
    expect(container.querySelector(".wf-sequence-summary")?.textContent).toBe('"ux-qa-wait-2"');
    expect(container.textContent).not.toContain("0+e26c11bd");
  });

  it("replaces a GUID card title with the catalog type name", () => {
    mount([workflowNode("event", "0+e26c11bd94bc7a99d6cd0c522ada89961ef72aa5", {
      activityTypeKey: "Elsa.Event",
      activityVersionId: "1.0.0+e26c11bd94bc7a99d6cd0c522ada89961ef72aa5"
    })]);

    expect(container.querySelector(".wf-sequence-title")?.textContent).toBe("Event");
    expect(container.querySelector(".wf-sequence-type")).toBeNull();
    expect(container.textContent).not.toContain("0+e26c11bd");
  });

  it.each(["3fa85f64-5717-4562-b3fc-2c963f66afa6", "deadbeefdeadbeef", "2026111400000001"])("keeps the explicitly authored card title %s", label => {
    mount([workflowNode("named", label, { activityTypeKey: "Elsa.Sequence", hasAuthoredLabel: true })]);
    expect(container.querySelector(".wf-sequence-title")?.textContent).toBe(label);
  });

  it("keeps insertion boundaries and connectors in place when a card is selected", () => {
    const nodes = [workflowNode("first", "Start"), workflowNode("second", "Work"), workflowNode("third", "Finish")];
    const { render } = mount(nodes);
    const structure = () => ({
      boundaries: [...container.querySelectorAll<HTMLButtonElement>(".wf-sequence-insert")].map(button => button.dataset.sequenceInsertIndex),
      groups: [...container.querySelectorAll(".wf-sequence-group")].map(group => group.className),
      connectors: container.querySelectorAll(".wf-sequence-connector").length
    });
    const before = structure();

    render(nodes, { selectedNodeId: "second" });

    expect(structure()).toEqual(before);
    expect(container.querySelector(".wf-sequence-item.is-selected .wf-sequence-actions")).not.toBeNull();
  });

  it("shows an empty state and inserts the first step at boundary zero", () => {
    const { callbacks } = mount([]);

    expect(container.textContent).toContain("No steps yet");
    click(container.querySelector<HTMLButtonElement>("button[aria-label='Add the first step']")!);
    expect(callbacks.onInsert).toHaveBeenCalledWith(0, { clientX: 0, clientY: 0 });
    expect(container.querySelector(".wf-sequence-list")).toBeNull();
  });

  it("renders runtime status, faults, and active, historical, and contained incident actions", () => {
    const onIncidentClick = vi.fn();
    const node = workflowNode("runtime-step", "Write Line", {
      runtimeNodeId: "runtime-write-line",
      runtime: runtimeOverlay({
        status: "Running",
        subStatus: "Retrying",
        faultCount: 2,
        incidentCount: 1,
        primaryIncidentId: "active-incident",
        hasBlockingIncident: true,
        containedIncidentCount: 2,
        containedAffectedActivityCount: 1,
        containedPrimaryIncidentId: "contained-incident",
        containsBlockingIncident: true
      }),
      onIncidentClick
    });
    const historyNode = workflowNode("history-step", "Timer", {
      runtime: runtimeOverlay({
        status: "Completed",
        incidentCount: 0,
        historicalIncidentCount: 3,
        primaryIncidentId: "historical-incident"
      }),
      onIncidentClick
    });
    const { callbacks } = mount([node, historyNode], { readOnly: true, selectedNodeId: "runtime-step" });

    expect(stepButton("runtime-step").querySelector(".wf-sequence-status")?.textContent).toBe("Running · Retrying");
    expect(container.querySelector(".wf-node-runtime-count")?.textContent).toBe("2 faults");
    expect(container.querySelector(".wf-node-runtime-count")?.getAttribute("data-health")).toBe("blocking");
    expect(container.querySelector(".wf-sequence-item")?.classList.contains("faulted")).toBe(true);
    expect(stepButton("runtime-step").dataset.runtimeNodeId).toBe("runtime-write-line");

    const activeAction = container.querySelector<HTMLButtonElement>("button[data-health='blocking']")!;
    expect(activeAction.getAttribute("aria-label")).toContain("1 active, needs intervention");
    click(activeAction);
    const containedAction = container.querySelector<HTMLButtonElement>(".wf-node-contained-incident-action")!;
    expect(containedAction.getAttribute("aria-label")).toContain("2 incidents inside Write Line");
    click(containedAction);
    const historyAction = container.querySelector<HTMLButtonElement>("button[data-health='history']")!;
    expect(historyAction.textContent).toContain("3 history");
    expect(historyAction.getAttribute("aria-label")).toContain("3 resolved or suppressed incidents");
    click(historyAction);

    expect(onIncidentClick.mock.calls).toEqual([["active-incident"], ["contained-incident", null], ["historical-incident"]]);
    expect(callbacks.onSelect).not.toHaveBeenCalled();
  });

  it("tracks parent selection for runtime cards and keeps the runtime view read-only", () => {
    const node = workflowNode("runtime-step", "Write Line", {
      runtime: runtimeOverlay({ status: "Completed" })
    });
    const { callbacks, render } = mount([node], { readOnly: true, selectedNodeId: "runtime-step" });

    expect(stepButton("runtime-step").getAttribute("aria-pressed")).toBe("true");
    expect(stepButton("runtime-step").draggable).toBe(false);
    expect(stepButton("runtime-step").querySelector(".wf-sequence-status")?.textContent).toBe("Completed");
    expect(container.querySelector(".wf-sequence-runtime-strip")).toBeNull();
    expect(container.querySelectorAll(".wf-sequence-insert")).toHaveLength(0);
    expect(container.querySelectorAll(".wf-sequence-actions")).toHaveLength(0);

    render([node], { readOnly: true, selectedNodeId: null });
    expect(stepButton("runtime-step").getAttribute("aria-pressed")).toBe("false");
    click(stepButton("runtime-step"));
    pressKey(stepButton("runtime-step"), "Delete");
    pressKey(stepButton("runtime-step"), "Backspace");

    expect(callbacks.onSelect).toHaveBeenCalledWith("runtime-step");
    expect(callbacks.onDelete).not.toHaveBeenCalled();
    expect(callbacks.onMove).not.toHaveBeenCalled();
    expect(callbacks.onDuplicate).not.toHaveBeenCalled();
    expect(callbacks.onInsert).not.toHaveBeenCalled();
    expect(callbacks.onDropActivity).not.toHaveBeenCalled();
  });

  it("does not invite edits from an empty read-only sequence", () => {
    mount([], { readOnly: true });

    expect(container.querySelector(".wf-sequence-empty")?.textContent).toContain("No steps yet");
    expect(container.querySelector(".wf-sequence-empty")?.textContent).not.toContain("Add an activity");
    expect(container.querySelectorAll(".wf-sequence-insert")).toHaveLength(0);
  });

  it("exposes every insertion boundary and accepts palette and sequence drags", () => {
    const { callbacks } = mount([
      workflowNode("first", "Start"),
      workflowNode("second", "Work"),
      workflowNode("third", "Finish")
    ]);

    const boundaries = [...container.querySelectorAll<HTMLButtonElement>(".wf-sequence-insert")];
    expect(boundaries).toHaveLength(4);
    expect(boundaries.map(button => button.dataset.sequenceInsertIndex)).toEqual(["0", "1", "2", "3"]);
    expect(boundaries[3]?.textContent).toContain("Add step");
    click(container.querySelector<HTMLButtonElement>("button[aria-label='Insert step between Start and Work']")!);
    expect(callbacks.onInsert).toHaveBeenCalledWith(1, { clientX: 0, clientY: 0 });

    drop(boundaries[3]!, transfer({ [activityDragDataType]: "write-line-v1" }));
    expect(callbacks.onDropActivity).toHaveBeenCalledWith("write-line-v1", 3);

    drop(boundaries[1]!, transfer({ [sequenceNodeDragDataType]: "second", "text/plain": "second" }));
    expect(callbacks.onMove).toHaveBeenCalledWith("second", 1);
    expect(callbacks.onDropActivity).toHaveBeenCalledTimes(1);
  });

  it("uses original-list insertion boundaries for the selected step's move controls", () => {
    const { callbacks } = mount([
      workflowNode("first", "Start"),
      workflowNode("middle", "Work"),
      workflowNode("last", "Finish")
    ], { selectedNodeId: "middle" });

    pressKey(stepButton("middle"), "Delete");
    pressKey(stepButton("middle"), "Backspace");
    click(container.querySelector<HTMLButtonElement>("button[aria-label='Move Work up']")!);
    click(container.querySelector<HTMLButtonElement>("button[aria-label='Move Work down']")!);
    click(container.querySelector<HTMLButtonElement>("button[aria-label='Delete Work']")!);
    click(container.querySelector<HTMLButtonElement>("button[aria-label='Duplicate Work']")!);

    expect(callbacks.onMove.mock.calls).toEqual([["middle", 0], ["middle", 3]]);
    expect(callbacks.onDelete.mock.calls).toEqual([["middle"], ["middle"], ["middle"]]);
    expect(callbacks.onDuplicate).toHaveBeenCalledWith("middle");
  });

  it("moves focus through the ordered cards and selects with Enter or Space", () => {
    const { callbacks } = mount([
      workflowNode("first", "Start"),
      workflowNode("middle", "Work"),
      workflowNode("last", "Finish")
    ]);

    const first = stepButton("first");
    first.focus();
    pressKey(first, "ArrowDown");
    expect(document.activeElement).toBe(stepButton("middle"));
    expect(stepButton("middle").tabIndex).toBe(0);
    expect(first.tabIndex).toBe(-1);
    pressKey(stepButton("middle"), "ArrowUp");
    expect(document.activeElement).toBe(first);
    pressKey(first, "ArrowDown");
    pressKey(stepButton("middle"), "End");
    expect(document.activeElement).toBe(stepButton("last"));
    pressKey(stepButton("last"), "Enter");
    expect(callbacks.onSelect).toHaveBeenCalledWith("last");
    pressKey(stepButton("last"), "ArrowUp");
    expect(document.activeElement).toBe(stepButton("middle"));
    pressKey(stepButton("middle"), "Home");
    expect(document.activeElement).toBe(first);
    pressKey(first, " ");
    expect(callbacks.onSelect).toHaveBeenLastCalledWith("first");
  });

  it("keeps slots navigable in read-only mode while removing mutation affordances", () => {
    const body = childSlot("body", "Body", [workflowNodeActivity("nested-a"), workflowNodeActivity("nested-b")]);
    const { callbacks } = mount([workflowNode("container", "For Each", { childSlots: [body] })], {
      selectedNodeId: "container",
      readOnly: true
    });

    expect(container.querySelectorAll(".wf-sequence-insert")).toHaveLength(0);
    expect(container.querySelectorAll(".wf-sequence-actions")).toHaveLength(0);
    expect(stepButton("container").draggable).toBe(false);
    expect(container.querySelector(".wf-sequence-designer")?.getAttribute("aria-label")).toBe("Sequence canvas");
    expect((container.querySelector(".wf-sequence-designer") as HTMLDivElement).tabIndex).toBe(-1);
    const openSlot = container.querySelector<HTMLButtonElement>("button[aria-label='Open Body, 2 steps']")!;
    expect(openSlot.disabled).toBe(false);
    click(openSlot);
    expect(callbacks.onOpenSlot).toHaveBeenCalledWith("container", "For Each", body);
    click(stepButton("container"));
    expect(callbacks.onSelect).toHaveBeenCalledWith("container");
    pressKey(stepButton("container"), "Delete");
    pressKey(stepButton("container"), "Backspace");
    expect(callbacks.onDelete).not.toHaveBeenCalled();
    expect(callbacks.onMove).not.toHaveBeenCalled();
  });

  it("shows the existing authored-activity unavailable state", () => {
    const availabilityLookup = vi.fn<WorkflowNodeAvailabilityLookup>(() => ({
      state: "RemovedFromCatalog",
      layer: "Catalog",
      referenceKind: "ActivityType",
      reason: "This activity is no longer in the catalog."
    }));
    mount([workflowNode("removed", "Old Activity")], { availabilityLookup });

    expect(availabilityLookup).toHaveBeenCalledWith({
      activityVersionId: "removed-v1",
      activityTypeKey: "Elsa.OldActivity"
    });
    expect(container.querySelector(".wf-sequence-availability")?.getAttribute("aria-label"))
      .toBe("No longer available for new use · No longer installed");
    expect(stepButton("removed").getAttribute("aria-label"))
      .toContain("No longer available for new use · No longer installed");
  });
});

function mount(nodes: Node<WorkflowNodeData>[], overrides: Partial<{
  selectedNodeId: string | null;
  readOnly: boolean;
  availabilityLookup: WorkflowNodeAvailabilityLookup;
  onSetWorkflowStart: (nodeId: string, enabled: boolean) => void;
}> = {}) {
  const ref = createRef<HTMLDivElement>();
  const callbacks = {
    onSelect: vi.fn(),
    onInsert: vi.fn(),
    onDropActivity: vi.fn(),
    onMove: vi.fn(),
    onDelete: vi.fn(),
    onDuplicate: vi.fn(),
    onOpenSlot: vi.fn()
  };
  flushSync(() => root.render(
    <SequenceDesigner
      nodes={nodes}
      selectedNodeId={null}
      readOnly={false}
      canvasRef={ref}
      {...callbacks}
      {...overrides}
    />
  ));
  const render = (nextNodes = nodes, nextOverrides: typeof overrides = {}) => flushSync(() => root.render(
    <SequenceDesigner
      nodes={nextNodes}
      selectedNodeId={null}
      readOnly={false}
      canvasRef={ref}
      {...callbacks}
      {...overrides}
      {...nextOverrides}
    />
  ));
  return { callbacks, ref, render };
}

function workflowNode(id: string, label: string, overrides: Partial<WorkflowNodeData> = {}): Node<WorkflowNodeData> {
  return {
    id,
    type: "workflowActivity",
    position: { x: 0, y: 0 },
    data: {
      label,
      activityVersionId: `${id}-v1`,
      activityTypeKey: `Elsa.${label.replaceAll(" ", "")}`,
      childSlots: [],
      acceptsInbound: true,
      sourcePorts: [],
      ...overrides
    }
  };
}

function workflowNodeActivity(id: string) {
  return { nodeId: id, activityVersionId: `${id}-v1`, inputs: [], outputs: [] };
}

function runtimeOverlay(overrides: Partial<WorkflowRuntimeNodeOverlay> = {}): WorkflowRuntimeNodeOverlay {
  return {
    faultCount: 0,
    incidentCount: 0,
    hasBlockingIncident: false,
    selected: false,
    ...overrides
  };
}

function childSlot(id: string, label: string, activities: ChildSlot["activities"]): ChildSlot {
  return { id, label, property: id, cardinality: "many", mode: "sequence", activities };
}

function cardLabels() {
  return [...container.querySelectorAll(".wf-sequence-title")].map(item => item.textContent);
}

function stepButton(id: string) {
  return container.querySelector<HTMLButtonElement>(`.wf-sequence-step[data-id='${id}']`)!;
}

function click(button: HTMLButtonElement) {
  flushSync(() => button.click());
}

function pressKey(button: HTMLButtonElement, key: string) {
  const event = new KeyboardEvent("keydown", { key, bubbles: true, cancelable: true });
  flushSync(() => button.dispatchEvent(event));
}

function transfer(entries: Record<string, string>): DataTransfer {
  const data = new Map(Object.entries(entries));
  return {
    types: [...data.keys()],
    effectAllowed: "none",
    dropEffect: "none",
    setData(type: string, value: string) { data.set(type, value); },
    getData(type: string) { return data.get(type) ?? ""; },
    clearData(type?: string) { if (type) data.delete(type); else data.clear(); },
    files: [] as unknown as FileList,
    items: [] as unknown as DataTransferItemList
  } as unknown as DataTransfer;
}

function drop(target: HTMLButtonElement, dataTransfer: DataTransfer) {
  const event = new Event("drop", { bubbles: true, cancelable: true });
  Object.defineProperty(event, "dataTransfer", { value: dataTransfer });
  flushSync(() => target.dispatchEvent(event));
}

function mountRangeHost() {
  let restore!: (ids: string[], primary: string) => void;
  let selected: string[] = [];
  const canvasRef = createRef<HTMLDivElement>();
  const initial = ["one", "two", "three", "four"].map(id => workflowNode(id, id));
  function Host() {
    const [selection, setSelection] = useState({ ids: [] as string[], primary: null as string | null });
    selected = selection.ids;
    restore = (ids, primary) => setSelection({ ids, primary });
    return <SequenceDesigner nodes={initial.map(node => ({ ...node, selected: selection.ids.includes(node.id) }))}
      selectedNodeId={selection.primary} canvasRef={canvasRef} onSelect={() => {}}
      onSelectMany={(ids, primary) => setSelection({ ids, primary: ids.includes(primary) ? primary : ids.at(-1) ?? null })}
      readOnly onOpenSlot={() => {}} />;
  }
  flushSync(() => root.render(<Host />));
  return { restore: (ids: string[], primary: string) => restore(ids, primary), selected: () => selected };
}
