import React from "react";
import { flushSync } from "react-dom";
import { createRoot, type Root } from "react-dom/client";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import type { StudioActivityInputDescriptor, StudioActivityPropertyEditorContribution } from "@elsa-workflows/studio-sdk";
import { setNotifications } from "../../shared/notifications";
import { DictionaryValueEditor } from "../DictionaryValueEditor";
import { InputDrafts, InputDraftsProvider } from "../inputDrafts";

let root: Root;
let container: HTMLDivElement;
let testId = 0;
let drafts: InputDrafts;
const notifications = { notify: vi.fn(() => ({ id: "copy", update() {}, dismiss() {} })), track: <T,>(work: Promise<T>) => work };
const clipboardDescriptor = Object.getOwnPropertyDescriptor(navigator, "clipboard");

beforeEach(() => {
  notifications.notify.mockClear(); setNotifications(notifications);
  testId++;
  drafts = new InputDrafts();
  container = document.createElement("div");
  document.body.appendChild(container);
  root = createRoot(container);
});

afterEach(() => {
  flushSync(() => root.unmount());
  container.remove();
  vi.restoreAllMocks();
  setNotifications(undefined);
  if (clipboardDescriptor) Object.defineProperty(navigator, "clipboard", clipboardDescriptor);
  else Reflect.deleteProperty(navigator, "clipboard");
});

const textAreaEditor: StudioActivityPropertyEditorContribution = {
  id: "test.text-area",
  supports: () => true,
  component: ({ value }) => <textarea value={String(value)} readOnly onKeyDown={event => { if (event.key === "Enter") event.preventDefault(); }} />
};

describe("DictionaryValueEditor", () => {
  it("shows no error on a new row until the author leaves it with a value but no key", async () => {
    const onChange = vi.fn();
    renderEditor({ value: {}, variant: "expanded", onChange });

    click(button("Add entry"));
    await new Promise(resolve => requestAnimationFrame(() => setTimeout(resolve)));
    expect(document.activeElement).toBe(keyInputs()[0]);
    fill(valueInputs()[0], "text/plain");
    expect(keyInputs()[0].hasAttribute("aria-invalid")).toBe(false);

    keyInputs()[0].blur();
    expect(keyInputs()[0].hasAttribute("aria-invalid")).toBe(false);
    click(tab("JSON"));
    expect(keyInputs()[0].getAttribute("aria-invalid")).toBe("true");
    expect(container.querySelector("[role='status']")?.textContent).toContain("Headers are not saved");
    expect(onChange).not.toHaveBeenCalled();
  });

  it("saves the other entries while a row is still empty", () => {
    const onChange = vi.fn();
    renderEditor({ value: { Accept: "text/plain" }, onChange });
    click(button("Add entry"));

    fill(valueInputs()[0], "application/json");

    expect(onChange).toHaveBeenLastCalledWith({ Accept: "application/json" });
    expect(container.querySelector("[aria-invalid='true']")).toBeNull();
  });

  it.each([["System.Int32", 0], ["System.String", ""]])("keeps a saved %s entry when its key is cleared", (valueTypeName, value) => {
    const onChange = vi.fn();
    renderEditor({ value: { a: value, b: value }, valueTypeName, onChange });

    fill(keyInputs()[0], "");

    expect(onChange).not.toHaveBeenCalled();
    expect(keyInputs()[0].getAttribute("aria-invalid")).toBe("true");
  });

  it("holds back every change while one value has invalid JSON, until that row is removed", () => {
    const onChange = vi.fn();
    renderEditor({ value: { payload: { count: 1 }, other: { count: 2 } }, valueTypeName: "Company.Payload", variant: "expanded", onChange });
    click(button("Edit value JSON"));
    fill(container.querySelector<HTMLTextAreaElement>("textarea[aria-label='Value 1 JSON']")!, "not json");
    fill(keyInputs()[1], "renamed");
    expect(onChange).not.toHaveBeenCalled();

    click(container.querySelector<HTMLButtonElement>("button[aria-label='Remove payload']")!);

    expect(onChange).toHaveBeenLastCalledWith({ renamed: { count: 2 } });
    expect(tab("Table").textContent).toBe("Table");
  });

  it("edits a text value of an unknown type as text", () => {
    const onChange = vi.fn();
    renderEditor({ value: { a: "Red" }, valueTypeName: "Contoso.Color", onChange });

    fill(valueInputs()[0], "Blue");

    expect(onChange).toHaveBeenLastCalledWith({ a: "Blue" });
  });

  it("describes a value input by its error", () => {
    renderEditor({ value: { a: 5 } });

    const description = document.getElementById(valueInputs()[0].getAttribute("aria-describedby")!);
    expect(description?.textContent).toBe("Value must be a string.");
    expect(valueInputs()[0].getAttribute("aria-invalid")).toBe("true");
  });

  it("edits an object as JSON instead of overwriting it through the text fallback", () => {
    const textFallback: StudioActivityPropertyEditorContribution = {
      id: "studio.property.text-fallback",
      supports: () => true,
      component: ({ value }) => <input readOnly value={String(value)} />
    };
    renderEditor({ value: { text: "a", payload: { count: 1 } }, valueTypeName: "System.Object", editors: [textFallback], variant: "expanded" });

    expect(valueInputs().map(input => input.value)).toEqual(["a"]);
    expect(button("Edit value JSON").textContent).toContain("1 property");
  });

  it("emits a plain object when a string row is completed", () => {
    const onChange = vi.fn();
    renderEditor({ value: {}, onChange });
    click(button("Add entry"));

    fill(keyInputs()[0], "Content-Type");
    fill(valueInputs()[0], "application/json");

    expect(onChange).toHaveBeenLastCalledWith({ "Content-Type": "application/json" });
  });

  it("moves from the key to a single-line text area with Enter, and from there to a new entry", () => {
    renderEditor({ value: { Accept: "text/plain" }, editors: [textAreaEditor] });

    flushSync(() => { keyInputs()[0].dispatchEvent(new KeyboardEvent("keydown", { key: "Enter", bubbles: true })); });

    const value = container.querySelector(".wf-dictionary-cell.value textarea")!;
    expect(document.activeElement).toBe(value);

    flushSync(() => { value.dispatchEvent(new KeyboardEvent("keydown", { key: "Enter", bubbles: true, cancelable: true })); });
    expect(keyInputs()).toHaveLength(2);
  });

  it("does not emit a case-insensitive duplicate-key edit", () => {
    const onChange = vi.fn();
    renderEditor({
      value: { "Content-Type": "application/json", Accept: "text/plain" },
      keyComparison: "ordinalIgnoreCase",
      onChange
    });

    fill(keyInputs()[1], "content-type");

    expect(onChange).not.toHaveBeenCalled();
    expect(container.querySelectorAll("[aria-invalid='true']")).toHaveLength(2);
  });

  it("limits committed inline rows to five and reports the remainder", () => {
    renderEditor({ value: { one: "1", two: "2", three: "3", four: "4", five: "5", six: "6" } });

    expect(container.querySelectorAll(".wf-dictionary-row")).toHaveLength(5);
    expect(container.querySelector(".wf-dictionary-more")?.textContent).toBe("1 more entry");
  });

  it("removes an entry and Undo restores its value and position", () => {
    const onChange = vi.fn();
    renderEditor({ value: { first: "1", second: "2" }, onChange });

    click(container.querySelector<HTMLButtonElement>("button[aria-label='Remove first']")!);
    expect(onChange).toHaveBeenLastCalledWith({ second: "2" });
    click(button("Undo"));

    expect(onChange).toHaveBeenLastCalledWith({ first: "1", second: "2" });
    expect(keyInputs().map(input => input.value)).toEqual(["first", "second"]);
  });

  it("filters expanded rows by key or displayed scalar value", () => {
    renderEditor({ value: { Alpha: "first", Beta: "second" }, variant: "expanded" });
    const filter = container.querySelector<HTMLInputElement>("input[aria-label='Filter Headers entries']")!;

    fill(filter, "second");

    expect(keyInputs().map(input => input.value)).toEqual(["Beta"]);
  });

  it("commits valid JSON but preserves the last valid value for malformed or duplicate JSON", () => {
    const onChange = vi.fn();
    renderEditor({ value: { initial: "value" }, variant: "expanded", onChange });
    click(tab("JSON"));
    const editor = jsonEditor();

    fill(editor, '{"updated":"yes"}');
    expect(onChange).toHaveBeenLastCalledWith({ updated: "yes" });
    const validCallCount = onChange.mock.calls.length;

    fill(editor, '{"updated":');
    expect(onChange).toHaveBeenCalledTimes(validCallCount);
    expect(container.querySelector(".studio-code-editor-diagnostics")?.textContent).toContain("Invalid JSON");

    fill(editor, '{"same":"first","same":"second"}');
    expect(onChange).toHaveBeenCalledTimes(validCallCount);
    expect(container.querySelector(".studio-code-editor-diagnostics")?.textContent).toContain("duplicated");
  });

  it("dismisses a stale removal Undo when raw JSON editing begins", () => {
    renderEditor({ value: { first: "1", second: "2" }, variant: "expanded" });
    click(container.querySelector<HTMLButtonElement>("button[aria-label='Remove first']")!);
    expect(button("Undo")).toBeDefined();
    click(tab("JSON"));
    fill(jsonEditor(), '{"replacement":"value"}');
    expect([...container.querySelectorAll("button")].some(candidate => candidate.textContent === "Undo")).toBe(false);
  });

  it("formats valid JSON explicitly and keeps read-only mutation controls disabled", () => {
    renderEditor({ value: { first: "1" }, variant: "expanded" });
    click(tab("JSON"));
    fill(jsonEditor(), '{"first":"1","second":"2"}');
    click(button("Format JSON"));
    expect(jsonEditor().value).toBe('{\n  "first": "1",\n  "second": "2"\n}');

    unmountAndRemount();
    renderEditor({ value: { first: "1" }, variant: "expanded", disabled: true });
    expect(button("Add entry").disabled).toBe(true);
    expect(container.querySelector<HTMLButtonElement>("button[aria-label='Remove first']")?.disabled).toBe(true);
    expect(keyInputs()[0].disabled).toBe(true);
    click(tab("JSON"));
    expect(jsonEditor().readOnly).toBe(true);
    expect(button("Copy JSON").disabled).toBe(false);
  });

  it("retains incomplete table and invalid JSON drafts across editor surfaces", () => {
    const onChange = vi.fn();
    renderEditor({ value: { Existing: "value" }, onChange });
    click(button("Add entry"));
    fill(keyInputs()[1], "Existing");
    unmountAndRemount(false);

    renderEditor({ value: { Existing: "value" }, variant: "expanded", onChange });
    expect(keyInputs().map(input => input.value)).toEqual(["Existing", "Existing"]);
    click(tab("JSON"));
    click(button("Discard draft"));
    fill(jsonEditor(), '{"invalid":');
    unmountAndRemount(false);

    renderEditor({ value: { Existing: "value" }, variant: "expanded", onChange });
    expect(tab("JSON").getAttribute("aria-selected")).toBe("true");
    expect(jsonEditor().value).toBe('{"invalid":');
    expect(onChange).not.toHaveBeenCalled();
  });

  it("delegates typed values and expands complex values without a nested dialog", () => {
    const onChange = vi.fn();
    const booleanEditor: StudioActivityPropertyEditorContribution = {
      id: "test.boolean",
      supports: (descriptor, context) => descriptor.typeName === "System.Boolean" && context.scope === "element",
      component: ({ value, onChange: change }) => (
        <button type="button" onClick={() => change(!value)}>Toggle typed value</button>
      )
    };
    renderEditor({ value: { enabled: true }, valueTypeName: "System.Boolean", editors: [booleanEditor], onChange });
    click(button("Toggle typed value"));
    expect(onChange).toHaveBeenLastCalledWith({ enabled: false });

    unmountAndRemount();
    renderEditor({ value: { payload: { count: 1 } }, valueTypeName: "Company.Payload", variant: "expanded", onChange });
    click(button("Edit value JSON"));
    let complexEditor = container.querySelector<HTMLTextAreaElement>("textarea[aria-label='Value 1 JSON']")!;
    expect(complexEditor).not.toBeNull();
    fill(complexEditor, "not json");
    expect(container.querySelector(".studio-code-editor-diagnostics")?.textContent).toContain("INVALID_VALUE_JSON");
    click(tab("JSON"));
    expect(container.querySelector(".wf-dictionary-tab-guard")).not.toBeNull();
    expect(tab("Table").getAttribute("aria-selected")).toBe("true");

    unmountAndRemount(false);
    renderEditor({ value: { payload: { count: 1 } }, valueTypeName: "Company.Payload", variant: "expanded", onChange });
    click(button("Edit value JSON"));
    complexEditor = container.querySelector<HTMLTextAreaElement>("textarea[aria-label='Value 1 JSON']")!;
    expect(complexEditor.value).toBe("not json");
    fill(complexEditor, '{"count":2}');
    expect(onChange).toHaveBeenLastCalledWith({ payload: { count: 2 } });
    expect(container.querySelectorAll("[role='dialog']")).toHaveLength(0);
  });

  it("keeps a JSON-copy failure inline and clears it after a successful retry", async () => {
    const writeText = vi.fn().mockRejectedValueOnce(new Error("Clipboard unavailable")).mockResolvedValue(undefined);
    Object.defineProperty(navigator, "clipboard", { configurable: true, value: { writeText } });
    renderEditor({ value: { first: "one" }, variant: "expanded" });
    click(tab("JSON")); click(button("Copy JSON"));
    await vi.waitFor(() => expect(container.querySelector('[role="alert"]')?.textContent).toBe("Could not copy JSON."));
    expect(notifications.notify).not.toHaveBeenCalled();
    click(button("Copy JSON"));
    await vi.waitFor(() => expect(notifications.notify).toHaveBeenCalledTimes(1));
    expect(container.querySelector('[role="alert"]')).toBeNull();
  });

  it.each(["disposal", "value replacement"])("suppresses delayed JSON-copy feedback after %s", async change => {
    let finish!: () => void;
    const work = new Promise<void>(resolve => { finish = resolve; });
    Object.defineProperty(navigator, "clipboard", { configurable: true, value: { writeText: vi.fn(() => work) } });
    renderEditor({ value: { first: "one" }, variant: "expanded" });
    click(tab("JSON")); click(button("Copy JSON"));
    if (change === "disposal") flushSync(() => root.render(<p>Another page</p>));
    else renderEditor({ value: { second: "two" }, variant: "expanded" });
    finish(); await work; await Promise.resolve();
    expect(notifications.notify).not.toHaveBeenCalled();
    expect(container.querySelector('[role="alert"]')).toBeNull();
  });

  it("drops an unsaved entry when the stored value changes elsewhere, such as with Undo", () => {
    renderEditor({ value: { a: "1" } });
    click(button("Add entry"));
    fill(keyInputs()[1], "a");
    expect(drafts.getSnapshot()).toHaveLength(1);
    unmountAndRemount(false);

    renderEditor({ value: { b: "2" } });
    expect(keyInputs().map(input => input.value)).toEqual(["b"]);
    expect(drafts.getSnapshot()).toHaveLength(0);
  });

  it("keeps an unfinished row when a save returns the same value as a new object", () => {
    renderEditor({ value: { a: "1" } });
    click(button("Add entry"));
    fill(valueInputs()[1], "2");
    renderEditor({ value: { a: "1" } });
    expect(valueInputs().map(input => input.value)).toEqual(["1", "2"]);
    expect(drafts.getSnapshot()).toHaveLength(1);
  });

  it("has nothing unsaved after adding an empty row or showing a stored value that is invalid", () => {
    renderEditor({ value: { count: 5 } });
    expect(drafts.getSnapshot()).toHaveLength(0);
    unmountAndRemount();
    renderEditor({ value: {} });
    click(button("Add entry"));
    expect(drafts.getSnapshot()).toHaveLength(0);
  });

  it("keeps what the author typed while a read-only view shows another version", () => {
    renderEditor({ value: { a: "1" } });
    click(button("Add entry"));
    fill(valueInputs()[1], "2");
    renderEditor({ value: { a: "1" }, disabled: true });
    expect(valueInputs().map(input => input.value)).toEqual(["1"]);
    renderEditor({ value: { old: "0" }, disabled: true });
    renderEditor({ value: { a: "1" } });
    expect(valueInputs().map(input => input.value)).toEqual(["1", "2"]);
  });

  it("says below the inline table that the JSON of the expanded editor is not saved", () => {
    renderEditor({ value: { a: "1" }, variant: "expanded" });
    click(tab("JSON"));
    fill(jsonEditor(), "{");
    unmountAndRemount(false);

    renderEditor({ value: { a: "1" } });
    expect(container.querySelector(".wf-dictionary-unsaved")?.textContent).toContain("The JSON you typed for Headers is not saved yet.");
    expect(valueInputs()[0].disabled).toBe(true);
    expect(button("Add entry").disabled).toBe(true);
    expect(drafts.getSnapshot()).toHaveLength(1);
  });
});

function renderEditor({
  value,
  variant = "inline",
  disabled = false,
  keyComparison = "ordinal",
  valueTypeName = "System.String",
  editors = [],
  onChange = vi.fn()
}: {
  value: unknown;
  variant?: "inline" | "expanded";
  disabled?: boolean;
  keyComparison?: "ordinal" | "ordinalIgnoreCase";
  valueTypeName?: string;
  editors?: StudioActivityPropertyEditorContribution[];
  onChange?: (value: unknown) => void;
}) {
  const nodeId = `dictionary-test-${testId}`;
  const input: StudioActivityInputDescriptor = {
    name: "Headers",
    displayName: "Headers",
    typeName: `System.Collections.Generic.IDictionary\`2[System.String,${valueTypeName}]`,
    uiSpecifications: { dictionary: { keyComparison } }
  };
  flushSync(() => root.render(
    <InputDraftsProvider value={drafts}><DictionaryValueEditor
      input={input}
      valueTypeName={valueTypeName}
      value={value}
      editors={editors}
      context={{ activity: { nodeId, headers: value }, expressionDescriptors: [], readOnly: disabled }}
      disabled={disabled}
      variant={variant}
      onChange={onChange}
    /></InputDraftsProvider>
  ));
}

function unmountAndRemount(clearDrafts = true) {
  flushSync(() => root.unmount());
  if (clearDrafts) drafts = new InputDrafts();
  container.remove();
  container = document.createElement("div");
  document.body.appendChild(container);
  root = createRoot(container);
}

function keyInputs() {
  return [...container.querySelectorAll<HTMLInputElement>(".wf-dictionary-cell.key input")];
}

function valueInputs() {
  return [...container.querySelectorAll<HTMLInputElement>(".wf-dictionary-cell.value input")];
}

function jsonEditor() {
  return container.querySelector<HTMLTextAreaElement>("textarea[aria-label='Headers dictionary JSON']")!;
}

function button(label: string) {
  return [...container.querySelectorAll<HTMLButtonElement>("button")]
    .find(candidate => candidate.textContent?.includes(label))!;
}

function tab(label: string) {
  return [...container.querySelectorAll<HTMLButtonElement>("[role='tab']")]
    .find(candidate => candidate.textContent?.startsWith(label))!;
}

function click(element: HTMLElement) {
  flushSync(() => element.click());
}

function fill(element: HTMLInputElement | HTMLTextAreaElement, value: string) {
  flushSync(() => {
    const prototype = element instanceof HTMLTextAreaElement ? HTMLTextAreaElement.prototype : HTMLInputElement.prototype;
    Object.getOwnPropertyDescriptor(prototype, "value")?.set?.call(element, value);
    element.dispatchEvent(new Event("input", { bubbles: true }));
  });
}
