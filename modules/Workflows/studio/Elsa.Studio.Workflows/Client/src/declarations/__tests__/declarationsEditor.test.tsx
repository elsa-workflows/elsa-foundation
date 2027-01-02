import { useState, type ComponentProps } from "react";
import { flushSync } from "react-dom";
import { createRoot, type Root } from "react-dom/client";
import { afterEach, describe, expect, it, vi } from "vitest";
import { VariableScopeContext, type VariableScope } from "../../variables/variableScopeContext";
import type { VariableUse, VariableUses } from "../../variables/variableUses";
import type { Declaration } from "../declarations";
import { DeclarationsEditor } from "../DeclarationsEditor";
import { clickOn, edit, field, options, press } from "./declarationHarness";

let root: Root | null = null;
let container: HTMLElement;
let latest: Declaration[];
let setItems: (items: Declaration[]) => void;
let setScope: (scope: VariableScope) => void;

afterEach(() => {
  flushSync(() => root?.unmount());
  root = null;
  document.body.replaceChildren();
});

const host = options({ String: "text", Boolean: "checkbox", Int32: "number" });
const count: Declaration = { referenceKey: "count", name: "Count", type: { alias: "Int32", collectionKind: "Single" }, storageDriverType: null, default: { value: "3", expressionType: "Literal" } };
const title: Declaration = { referenceKey: "title", name: "Title", type: { alias: "String", collectionKind: "Single" }, storageDriverType: null, default: null };

type Props = Partial<ComponentProps<typeof DeclarationsEditor>>;

function render(initial: Declaration[], props: Props = {}, initialScope: VariableScope | null = null) {
  function Host() {
    const [items, changeItems] = useState(initial);
    const [scope, changeScope] = useState(initialScope);
    latest = items;
    setItems = changeItems;
    setScope = changeScope;
    return <VariableScopeContext.Provider value={scope}>
      <DeclarationsEditor noun="variable" description="Values." options={host} {...props} items={items} onChange={changeItems} />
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
const uses = (bound: VariableUse[] = [], scripts: VariableUse[] | null = []): VariableUses => ({
  bound: () => bound,
  scripts: async () => scripts,
  describe: found => found.map(use => use.key)
});
const scope = (more: Partial<VariableScope> = {}): VariableScope => ({ scopeId: "box", onVariableRenamed: vi.fn(), uses: uses(), ...more });
const chooseType = (alias: string) => {
  flushSync(() => panel()!.querySelector<HTMLElement>("[aria-haspopup='dialog']")!.click());
  clickOn(document.body, alias);
};

describe("the list of declarations", () => {
  it("shows values as text and edits nothing in place", () => {
    render([count, title]);
    expect(container.querySelectorAll("input, select, textarea")).toHaveLength(0);
    expect(row("count").textContent).toBe("CountInt323");
    expect(row("title").querySelector("[data-muted]")?.textContent).toBe("—");
  });

  it("returns focus on close before the author moves to another row", () => {
    render([count, title]);
    open("count");
    clickOn(container, "Close");
    expect(document.activeElement).toBe(row("count"));
    open("title");
    expect(document.activeElement).toBe(field(container, "Name"));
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

  it("doesn't add an input while its default can't be read", () => {
    render([], { noun: "input" });
    clickOn(container, "Add input");
    edit(field(container, "Name"), "Total");
    chooseType("Int32");
    flushSync(() => field(container, "Has a default").click());
    field(container, "Default").focus();
    edit(field(container, "Default"), "99999999999");
    submit();
    expect(latest).toEqual([]);
    expect(document.activeElement).toBe(field(container, "Default"));
    edit(field(container, "Default"), "9");
    submit();
    expect(latest).toMatchObject([{ name: "Total", defaultValue: 9 }]);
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
    chooseType("Boolean");
    expect(latest[0]).toMatchObject({ type: { alias: "Boolean" }, default: null });
    expect(container.textContent).toContain("Cleared the default of Count");
    clickOn(container, "Undo");
    expect(latest[0]).toEqual(count);
  });

  it("offers the cleared default for as long as the message shows, also after another choice", () => {
    render([count]);
    open("count");
    chooseType("Boolean");
    chooseType("String");
    clickOn(container, "Undo");
    expect(latest[0]).toEqual(count);
  });

  it("clears a default of a variable that is not added yet in the same way", () => {
    render([]);
    clickOn(container, "Add variable");
    edit(field(container, "Default"), "hello");
    chooseType("Int32");
    expect(field(container, "Default").value).toBe("");
    clickOn(container, "Undo");
    expect(field(container, "Default").value).toBe("hello");
  });

  it("doesn't offer the cleared default of an added variable for the next one", () => {
    render([]);
    clickOn(container, "Add variable");
    edit(field(container, "Name"), "First");
    edit(field(container, "Default"), "hello");
    chooseType("Int32");
    submit();
    edit(field(container, "Name"), "Second");
    expect(container.textContent).not.toContain("Cleared the default");
  });

  it("doesn't offer the cleared default of a new variable once its form is closed", () => {
    render([]);
    clickOn(container, "Add variable");
    edit(field(container, "Name"), "First");
    edit(field(container, "Default"), "hello");
    chooseType("Int32");
    expect(container.textContent).toContain("Cleared the default");
    clickOn(container, "Close");
    expect(container.textContent).not.toContain("Cleared the default");
  });

  it("changes only the chosen one of two declarations with the same key", () => {
    render([count, { ...title, referenceKey: "count" }]);
    open("count#1");
    edit(field(container, "Default"), "hello");
    expect(latest).toEqual([count, { ...title, referenceKey: "count", default: { value: "hello", expressionType: "Literal" } }]);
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

describe("what uses a variable", () => {
  it("names the steps that still use the variable, and can undo it", async () => {
    render([count, title], {}, scope({ uses: uses([{ nodeId: "a", key: "Text" }], [{ nodeId: "b", key: "Script" }]) }));
    open("count");
    await vi.waitFor(() => expect(panel()!.textContent).toContain("Used inTextScript"));
    clickOn(container, "Delete variable");
    expect(names()).toEqual(["Title"]);
    expect(document.activeElement).toBe(row("title"));
    await vi.waitFor(() => expect(container.querySelector("[role='status']")!.textContent).toContain("Deleted Count. Still used in: Text, Script."));
    clickOn(container, "Undo");
    expect(latest).toEqual([count, title]);
  });

  it("forgets a removal that was undone elsewhere", () => {
    render([count, title]);
    open("count");
    clickOn(container, "Delete variable");
    flushSync(() => setItems([count, title]));
    flushSync(() => setItems([{ ...count, name: "Total" }, title]));
    expect(container.textContent).not.toContain("Deleted");
  });

  it("follows the steps while the variable is open", async () => {
    render([count], {}, scope({ uses: uses([{ nodeId: "a", key: "Text" }]) }));
    open("count");
    expect(panel()!.textContent).toContain("Used inText");
    flushSync(() => setScope(scope()));
    await vi.waitFor(() => expect(panel()!.textContent).toContain("No step uses this variable yet."));
  });

  it("says when nobody checked the scripts", async () => {
    render([count, title], {}, scope({ uses: uses([], null) }));
    open("count");
    await vi.waitFor(() => expect(panel()!.textContent).toContain("No input or output uses this variable.Scripts were not checked."));
    clickOn(container, "Delete variable");
    await vi.waitFor(() => expect(container.querySelector("[role='status']")!.textContent).toContain("Deleted Count. Scripts were not checked."));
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
