import { useState, type ComponentProps } from "react";
import { flushSync } from "react-dom";
import { createRoot, type Root } from "react-dom/client";
import { afterEach, describe, expect, it, vi } from "vitest";
import { VariableScopeContext, type VariableScope } from "../../variables/variableScopeContext";
import type { Declaration } from "../declarations";
import { DeclarationsEditor } from "../DeclarationsEditor";
import { clickOn, edit, field, options, press } from "./declarationHarness";

let root: Root | null = null;
let container: HTMLElement;
let latest: Declaration[];

afterEach(() => {
  flushSync(() => root?.unmount());
  root = null;
  document.body.replaceChildren();
});

const host = options({ String: "text", Boolean: "checkbox", Int32: "number" });
const count: Declaration = { referenceKey: "count", name: "Count", type: { alias: "Int32", collectionKind: "Single" }, storageDriverType: null, default: { value: "3", expressionType: "Literal" } };
const title: Declaration = { referenceKey: "title", name: "Title", type: { alias: "String", collectionKind: "Single" }, storageDriverType: null, default: null };

type Props = Partial<ComponentProps<typeof DeclarationsEditor>>;

function render(initial: Declaration[], props: Props = {}, scope: VariableScope | null = null) {
  function Host() {
    const [items, setItems] = useState(initial);
    latest = items;
    return <VariableScopeContext.Provider value={scope}>
      <DeclarationsEditor noun="variable" description="Values." options={host} {...props} items={items} onChange={setItems} />
    </VariableScopeContext.Provider>;
  }
  container = document.createElement("div");
  document.body.appendChild(container);
  root = createRoot(container);
  flushSync(() => root!.render(<Host />));
}

const names = () => latest.map(item => item.name);
const row = (key: string) => container.querySelector<HTMLElement>(`[data-declaration-key="${key}"]`)!;
const panel = () => container.querySelector<HTMLElement>(".wf-declaration-panel");
const open = (key: string) => press(row(key), "Enter");
const submit = () => flushSync(() => panel()!.querySelector("form")!.requestSubmit());
const blur = (control: HTMLElement) => flushSync(() => { control.focus(); control.blur(); });
const scope = (more: Partial<VariableScope> = {}): VariableScope => ({ scopeId: "box", onVariableRenamed: vi.fn(), findUses: async () => [], ...more });

describe("the list of declarations", () => {
  it("shows values as text and edits nothing in place", () => {
    render([count, title]);
    expect(container.querySelectorAll("input, select, textarea")).toHaveLength(0);
    expect(row("count").textContent).toBe("CountInt323");
    expect(row("title").querySelector("[data-muted]")?.textContent).toBe("—");
  });

  it("names a storage only when it isn't the default", () => {
    render([{ ...count, storageDriverType: "elsa.memory" }, { ...title, storageDriverType: "elsa.json" }]);
    expect(row("count").textContent).toContain("Memory only");
    expect(row("title").textContent).toBe("TitleString—");
  });

  it("shows the advice about a shadowed name", () => {
    render([count], { warnings: new Map([["count", "Shadows another Count."]]) });
    expect(row("count").textContent).toContain("Shadows another Count.");
  });
});

describe("adding", () => {
  it("adds several in a row, and stores nothing before that", () => {
    render([]);
    clickOn(container, "Add variable");
    expect(document.activeElement).toBe(field(container, "Name"));
    edit(field(container, "Name"), "First");
    expect(latest).toEqual([]);
    submit();
    expect(document.activeElement).toBe(field(container, "Name"));
    expect(field(container, "Name").value).toBe("");
    edit(field(container, "Name"), " Second ");
    submit();
    expect(names()).toEqual(["First", "Second"]);
    expect(latest[1]).toMatchObject({ type: { alias: "String", collectionKind: "Single" }, storageDriverType: null, default: null });
    expect(latest[0].referenceKey).not.toBe(latest[1].referenceKey);
  });

  it.each([["", "Enter a name."], ["count", "There is already a variable with this name."]])("refuses the name %j", (name, error) => {
    render([count]);
    clickOn(container, "Add variable");
    edit(field(container, "Name"), name);
    submit();
    expect(names()).toEqual(["Count"]);
    expect(panel()!.querySelector("[role='alert']")?.textContent).toBe(error);
  });

  it("keeps what was typed while the author looks at another one", () => {
    render([count]);
    clickOn(container, "Add variable");
    edit(field(container, "Name"), "Half");
    open("count");
    clickOn(container, "Add variable");
    expect(field(container, "Name").value).toBe("Half");
  });
});

describe("editing", () => {
  it("saves the name when the author leaves the field, and reports the rename once", () => {
    const outer = scope();
    render([count], {}, outer);
    open("count");
    const name = field(container, "Name");
    edit(name, "Total");
    expect(names()).toEqual(["Count"]);
    blur(name);
    expect(names()).toEqual(["Total"]);
    expect(outer.onVariableRenamed).toHaveBeenCalledOnce();
    expect(outer.onVariableRenamed).toHaveBeenCalledWith("box", "count", "Count", "Total");
  });

  it("saves a name that is still being typed when the view closes", () => {
    const outer = scope();
    render([count], {}, outer);
    open("count");
    edit(field(container, "Name"), "Total");
    flushSync(() => root!.render(null));
    expect(outer.onVariableRenamed).toHaveBeenCalledOnce();
  });

  it("doesn't save a duplicate name, and Escape brings the old one back before it closes the panel", () => {
    render([count, title]);
    open("count");
    const name = field(container, "Name");
    edit(name, "TITLE");
    blur(name);
    expect(names()).toEqual(["Count", "Title"]);
    expect(panel()!.querySelector("[role='alert']")).not.toBeNull();
    press(name, "Escape");
    expect(name.value).toBe("Count");
    press(name, "Escape");
    expect(panel()).toBeNull();
  });

  it("clears a default that doesn't fit the new type, says so and can undo it", () => {
    render([count]);
    open("count");
    flushSync(() => panel()!.querySelector<HTMLElement>("[aria-haspopup='dialog']")!.click());
    clickOn(document.body, "Boolean");
    expect(latest[0]).toMatchObject({ type: { alias: "Boolean" }, default: null });
    expect(container.textContent).toContain("Cleared the default of Count");
    clickOn(container, "Undo");
    expect(latest[0]).toEqual(count);
  });

  it("chooses a type by keyboard", () => {
    render([title]);
    open("title");
    flushSync(() => panel()!.querySelector<HTMLElement>("[aria-haspopup='dialog']")!.click());
    const search = document.querySelector<HTMLInputElement>("[role='combobox']")!;
    edit(search, "boo");
    press(search, "Enter");
    expect(latest[0].type).toEqual({ alias: "Boolean", collectionKind: "Single" });
    expect(document.querySelector("[role='listbox']")).toBeNull();
  });

  it("offers only the collections that the type supports", () => {
    render([title], { options: { ...host, collectionKindsFor: () => ["Single", "List"] } });
    open("title");
    flushSync(() => panel()!.querySelector<HTMLElement>("[aria-haspopup='dialog']")!.click());
    expect([...document.querySelectorAll("[role='radiogroup'] label")].map(label => label.textContent)).toEqual(["One value", "List"]);
  });

  it("opens the declaration that a problem names", async () => {
    render([count, title], { reveal: { index: 1 } });
    await vi.waitFor(() => expect(field(container, "Name").value).toBe("Title"));
  });

  it("says what memory-only storage does", () => {
    render([{ ...count, storageDriverType: "elsa.memory" }]);
    open("count");
    expect(panel()!.textContent).toContain("After the workflow waits, the value starts from its default again.");
  });

  it("marks an input as required and sensitive", () => {
    const input = { referenceKey: "pin", name: "Pin", displayName: "Pin", type: { alias: "String", collectionKind: "Single" } };
    render([input], { noun: "input" });
    open("pin");
    flushSync(() => field(container, "Required").click());
    flushSync(() => field(container, "Sensitive").click());
    expect(latest[0]).toMatchObject({ isRequired: true, isSensitive: true });
    expect(row("pin").textContent).toContain("Sensitive");
  });
});

describe("deleting", () => {
  it("names the steps that still use the variable, and can undo it", async () => {
    render([count, title], {}, scope({ findUses: async () => ["Write Line (Text)"] }));
    open("count");
    await vi.waitFor(() => expect(panel()!.textContent).toContain("Used inWrite Line (Text)"));
    clickOn(container, "Delete variable");
    expect(names()).toEqual(["Title"]);
    await vi.waitFor(() => expect(container.querySelector("[role='status']")!.textContent).toContain("Deleted Count. Still used in: Write Line (Text)."));
    clickOn(container, "Undo");
    expect(latest).toEqual([count, title]);
  });
});

describe("a snapshot that can't be changed", () => {
  it("opens and closes a declaration, without anything to change it", () => {
    render([count], { readOnly: true });
    expect(container.querySelector("[data-add-declaration]")).toBeNull();
    open("count");
    expect(field(container, "Name").matches(":disabled")).toBe(true);
    expect(panel()!.textContent).not.toContain("Delete");
    clickOn(container, "Close");
    expect(panel()).toBeNull();
  });
});
