import React from "react";
import { flushSync } from "react-dom";
import { createRoot, type Root } from "react-dom/client";
import { afterEach, describe, expect, it, vi } from "vitest";
import type {
  StudioActivityInputDescriptor,
  StudioActivityPropertyEditorContribution,
  StudioExpressionEditorContext
} from "@elsa-workflows/studio-sdk";
import { createObjectExpressionEditorContribution } from "../objectExpressionEditor";

let active: { root: Root; container: HTMLElement } | null = null;

afterEach(() => {
  if (!active) return;
  flushSync(() => active!.root.unmount());
  active.container.remove();
  active = null;
});

describe("Object Expression Editor Contribution", () => {
  it("owns Object inline and expanded surfaces and creates type-aware defaults", () => {
    const contribution = createObjectExpressionEditorContribution(() => []);

    expect(contribution.supports(context(descriptor("Payload", "System.Object")))).toBe(true);
    expect(contribution.supports({ ...context(descriptor("Payload", "System.Object")), syntax: "Record" })).toBe(false);
    expect(contribution.surfaces.inline).toBeDefined();
    expect(contribution.surfaces.expanded).toBeDefined();
    expect(contribution.createDefaultValue?.(context(descriptor("Payload", "System.Object")))).toEqual({});
    expect(contribution.createDefaultValue?.(context(descriptor(
      "Items",
      "System.Collections.Generic.ICollection`1[System.String]"
    )))).toEqual([]);
  });

  it("uses the existing collection-scoped Activity Property Editor Contribution", () => {
    const collectionEditor: StudioActivityPropertyEditorContribution = {
      id: "test.collection-options",
      supports: (_descriptor, editorContext) => editorContext.scope === "collection",
      component: ({ value, onChange }) => (
        <button type="button" onClick={() => onChange([...(value as unknown[]), "selected"])}>
          Select collection option
        </button>
      )
    };
    const contribution = createObjectExpressionEditorContribution(() => [collectionEditor]);
    const Inline = contribution.surfaces.inline!;
    const onChange = vi.fn();
    const input = descriptor("Items", "System.Collections.Generic.ICollection`1[System.String]");
    const container = render(
      <Inline
        descriptor={input}
        syntax="Object"
        value={["existing"]}
        context={context(input)}
        onChange={onChange}
      />
    );

    flushSync(() => container.querySelector<HTMLButtonElement>("button")?.click());

    expect(onChange).toHaveBeenCalledWith(["existing", "selected"]);
    expect(container.querySelector(".wf-collection-editor")).toBeNull();
  });

  // Under elsa-foundation#945 a collection input's `typeName` is the ELEMENT alias ("System.String") with
  // the shape in `collectionKind`, so the old `describeCollectionType(typeName)` check saw a scalar, skipped
  // the repeater, and stranded the input on the "Open the expanded editor to edit JSON." summary.
  it("detects an element-alias collection descriptor via collectionKind, not just a full type name", () => {
    const collectionEditor: StudioActivityPropertyEditorContribution = {
      id: "test.collection-options",
      supports: (_descriptor, editorContext) => editorContext.scope === "collection",
      component: ({ value }) => <div className="test-checklist">{(value as unknown[]).join(",")}</div>
    };
    const contribution = createObjectExpressionEditorContribution(() => [collectionEditor]);
    const Inline = contribution.surfaces.inline!;
    const input = { ...descriptor("SupportedMethods", "System.String"), collectionKind: "List" };
    const container = render(
      <Inline descriptor={input} syntax="Object" value={["GET"]} context={context(input)} onChange={vi.fn()} />
    );

    expect(container.querySelector(".test-checklist")?.textContent).toBe("GET");
    expect(container.textContent).not.toContain("Open the expanded editor to edit JSON.");
  });

  // The structured editors coerce on sight, so a shape-mismatched value must stay in the JSON editor:
  // routing it through would rewrite the authored value the moment the row rendered.
  it("keeps an array-valued dictionary input in the JSON editor rather than the dictionary editor", () => {
    const contribution = createObjectExpressionEditorContribution(() => []);
    const Inline = contribution.surfaces.inline!;
    const input = descriptor("Headers", "System.Collections.Generic.IDictionary`2[System.String,System.String]");
    const container = render(
      <Inline descriptor={input} syntax="Object" value="[]" context={context(input)} onChange={vi.fn()} />
    );

    expect(container.textContent).toContain("Open the expanded editor to edit JSON.");
    expect(container.querySelector(".wf-dictionary-editor")).toBeNull();
  });

  it("keeps an object-valued collection input in the JSON editor rather than the repeater", () => {
    const collectionEditor: StudioActivityPropertyEditorContribution = {
      id: "test.collection-options",
      supports: (_descriptor, editorContext) => editorContext.scope === "collection",
      component: ({ value }) => <div className="test-checklist">{String(value)}</div>
    };
    const contribution = createObjectExpressionEditorContribution(() => [collectionEditor]);
    const Inline = contribution.surfaces.inline!;
    const input = { ...descriptor("SupportedMethods", "System.String"), collectionKind: "List" };
    const container = render(
      <Inline descriptor={input} syntax="Object" value='{"a":1}' context={context(input)} onChange={vi.fn()} />
    );

    expect(container.textContent).toContain("Open the expanded editor to edit JSON.");
    expect(container.querySelector(".test-checklist")).toBeNull();
  });

  it("creates an array default for an element-alias collection descriptor", () => {
    const contribution = createObjectExpressionEditorContribution(() => []);
    const input = { ...descriptor("SupportedMethods", "System.String"), collectionKind: "List" };

    expect(contribution.createDefaultValue?.(context(input))).toEqual([]);
  });

  it("uses the dictionary editor for string-keyed Object expressions", async () => {
    const contribution = createObjectExpressionEditorContribution(() => []);
    const Inline = contribution.surfaces.inline!;
    const input = descriptor(
      "Headers",
      "System.Collections.Generic.IDictionary`2[System.String,System.String]"
    );
    const container = render(
      <Inline
        descriptor={input}
        syntax="Object"
        value={{ Accept: "application/json" }}
        context={context(input)}
        onChange={() => {}}
      />
    );

    await vi.waitFor(() => expect(container.querySelector(".wf-dictionary-editor.inline:not(.wf-dictionary-editor-loading)")).not.toBeNull());
    expect(container.querySelector<HTMLInputElement>(".wf-dictionary-cell.key input")?.value).toBe("Accept");
  });

  it("shows a status fallback while the dictionary editor chunk loads", async () => {
    vi.resetModules();
    vi.doMock("../../activity-properties/DictionaryValueEditor", () => new Promise(() => undefined));
    const { createObjectExpressionEditorContribution: createContribution } = await import("../objectExpressionEditor");
    const Inline = createContribution(() => []).surfaces.inline!;
    const input = descriptor(
      "Headers",
      "System.Collections.Generic.IDictionary`2[System.String,System.String]"
    );
    const container = render(
      <Inline
        descriptor={input}
        syntax="Object"
        value={{ Accept: "application/json" }}
        context={context(input)}
        onChange={() => {}}
      />
    );

    const loading = container.querySelector("[role='status']");
    expect(loading?.className).toContain("wf-dictionary-editor-loading");
    expect(loading?.getAttribute("aria-busy")).toBe("true");
    expect(loading?.textContent).toBe("Loading dictionary editor…");
    expect(container.querySelector(".wf-dictionary-editor.inline:not(.wf-dictionary-editor-loading)")).toBeNull();
    vi.doUnmock("../../activity-properties/DictionaryValueEditor");
  });

  it("preserves collection repeater editing, add, reorder, and remove behavior", () => {
    const textEditor: StudioActivityPropertyEditorContribution = {
      id: "test.text",
      supports: (_descriptor, editorContext) => editorContext.scope === "element",
      component: ({ value, onChange }) => (
        <input aria-label="Collection item value" value={String(value ?? "")} onChange={event => onChange(event.target.value)} />
      )
    };
    const contribution = createObjectExpressionEditorContribution(() => [textEditor]);
    const Inline = contribution.surfaces.inline!;
    const input = descriptor("Items", "System.Collections.Generic.ICollection`1[System.String]");
    const changes: unknown[][] = [];

    function Harness() {
      const [value, setValue] = React.useState<unknown[]>(["A", "B"]);
      return (
        <Inline
          descriptor={input}
          syntax="Object"
          value={value}
          context={context(input)}
          onChange={next => {
            changes.push(next as unknown[]);
            setValue(next as unknown[]);
          }}
        />
      );
    }

    const container = render(<Harness />);
    flushSync(() => buttonByText(container, "Add item")?.click());
    flushSync(() => container.querySelector<HTMLButtonElement>("button[aria-label='Move Items item 3 up']")?.click());
    flushSync(() => container.querySelector<HTMLButtonElement>("button[aria-label='Remove Items item 2']")?.click());
    changeInput(container.querySelector<HTMLInputElement>("input[aria-label='Collection item value']")!, "Edited");

    expect(changes).toEqual([
      ["A", "B", ""],
      ["A", "", "B"],
      ["A", "B"],
      ["Edited", "B"]
    ]);
  });

  it("keeps invalid JSON visible with diagnostics and preserves the last valid structured value", async () => {
    const contribution = createObjectExpressionEditorContribution(() => []);
    const Expanded = contribution.surfaces.expanded!;
    const onChange = vi.fn();
    const input = descriptor("Payload", "System.Object");
    const container = render(
      <Expanded
        descriptor={input}
        syntax="Object"
        value={{ enabled: true }}
        context={{ ...context(input), surface: "expanded" }}
        onChange={onChange}
      />
    );
    const editor = await jsonEditor(container);

    change(editor, '{"enabled":');

    expect(editor.value).toBe('{"enabled":');
    expect(container.querySelector("[role='status']")?.textContent).toContain("Invalid JSON");
    expect(onChange).not.toHaveBeenCalled();

    change(editor, '{"enabled":false,"count":2}');

    expect(onChange).toHaveBeenCalledTimes(1);
    expect(onChange).toHaveBeenCalledWith({ enabled: false, count: 2 });
    expect(container.querySelector("[role='status']")).toBeNull();
  });

  it("rejects primitive JSON roots that cannot satisfy the backend Object wire contract", async () => {
    const contribution = createObjectExpressionEditorContribution(() => []);
    const Expanded = contribution.surfaces.expanded!;
    const onChange = vi.fn();
    const input = descriptor("Payload", "System.Object");
    const container = render(
      <Expanded
        descriptor={input}
        syntax="Object"
        value={{}}
        context={{ ...context(input), surface: "expanded" }}
        onChange={onChange}
      />
    );
    const editor = await jsonEditor(container);

    change(editor, '"hello"');
    expect(container.querySelector("[role='status']")?.textContent).toContain("Top-level JSON must be an object or array");
    expect(onChange).not.toHaveBeenCalled();

    change(editor, "null");
    expect(container.querySelector("[role='status']")?.textContent).toContain("Top-level JSON must be an object or array");
    expect(onChange).not.toHaveBeenCalled();
  });

  it("decodes backend Object JSON strings and keeps malformed stored JSON editable", async () => {
    const contribution = createObjectExpressionEditorContribution(() => []);
    const Expanded = contribution.surfaces.expanded!;
    const input = descriptor("Payload", "System.Object");
    const container = render(
      <Expanded
        descriptor={input}
        syntax="Object"
        value={'{"enabled":true}'}
        context={{ ...context(input), surface: "expanded" }}
        onChange={() => {}}
      />
    );

    expect((await jsonEditor(container)).value).toContain('"enabled": true');

    flushSync(() => active!.root.render(
      <Expanded
        descriptor={input}
        syntax="Object"
        value={'{"enabled":'}
        context={{ ...context(input), surface: "expanded" }}
        onChange={() => {}}
      />
    ));
    await new Promise<void>(resolve => requestAnimationFrame(() => resolve()));

    expect(container.querySelector<HTMLTextAreaElement>("textarea")?.value).toBe('{"enabled":');
    expect(container.querySelector("[role='status']")?.textContent).toContain("Invalid JSON");
  });
});

function descriptor(name: string, typeName: string): StudioActivityInputDescriptor {
  return { name, displayName: name, typeName, isWrapped: true };
}

function context(input: StudioActivityInputDescriptor): StudioExpressionEditorContext {
  return {
    syntax: "Object",
    surface: "inline",
    descriptor: input,
    activity: {},
    expressionDescriptors: [],
    readOnly: false
  };
}

function render(node: React.ReactNode) {
  const container = document.createElement("div");
  document.body.appendChild(container);
  const root = createRoot(container);
  flushSync(() => root.render(node));
  active = { root, container };
  return container;
}

/** The JSON editor loads when it is opened. */
function jsonEditor(container: HTMLElement) {
  return vi.waitFor(() => {
    const editor = container.querySelector<HTMLTextAreaElement>("textarea[aria-label='Payload JSON value']");
    if (!editor) throw new Error("The JSON editor is still loading.");
    return editor;
  });
}

function change(input: HTMLTextAreaElement, value: string) {
  flushSync(() => {
    Object.getOwnPropertyDescriptor(HTMLTextAreaElement.prototype, "value")?.set?.call(input, value);
    input.dispatchEvent(new Event("input", { bubbles: true }));
  });
}

function changeInput(input: HTMLInputElement, value: string) {
  flushSync(() => {
    Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, "value")?.set?.call(input, value);
    input.dispatchEvent(new Event("input", { bubbles: true }));
  });
}

function buttonByText(container: HTMLElement, label: string) {
  return [...container.querySelectorAll<HTMLButtonElement>("button")].find(button => button.textContent?.includes(label));
}
