import React from "react";
import { flushSync } from "react-dom";
import { createRoot, type Root } from "react-dom/client";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { builtInPropertyEditors } from "../app/propertyEditors";
import type { StudioActivityInputDescriptor, StudioActivityPropertyEditorProps } from "../sdk";

let container: HTMLDivElement;
let root: Root;

beforeEach(() => {
  container = document.createElement("div");
  document.body.appendChild(container);
  root = createRoot(container);
});

afterEach(() => {
  flushSync(() => root.unmount());
  container.remove();
});

const descriptor: StudioActivityInputDescriptor = {
  name: "CanStartWorkflow",
  displayName: "Can start workflow",
  typeName: "System.Boolean"
};

function renderBooleanEditor(props: Partial<StudioActivityPropertyEditorProps> = {}) {
  const contribution = builtInPropertyEditors.find(editor => editor.id === "studio.property.checkbox");
  if (!contribution) throw new Error("Built-in boolean property editor was not registered.");
  const Editor = contribution.component;

  flushSync(() => root.render(
    <Editor
      descriptor={descriptor}
      value={false}
      context={{ activity: {}, expressionDescriptors: [] }}
      onChange={() => {}}
      {...props}
    />
  ));

  return container.querySelector<HTMLInputElement>('[role="switch"]')!;
}

function renderEditor(id: string, props: Partial<StudioActivityPropertyEditorProps> = {}) {
  const contribution = builtInPropertyEditors.find(editor => editor.id === id);
  if (!contribution) throw new Error(`Built-in property editor '${id}' was not registered.`);
  const Editor = contribution.component;
  flushSync(() => root.render(
    <Editor
      descriptor={{
        name: "Priority",
        displayName: "Priority",
        typeName: "System.Int32",
        uiSpecifications: { options: [{ label: "Low", value: 1 }, { label: "High", value: 10 }] }
      }}
      value={1}
      context={{ activity: {}, expressionDescriptors: [] }}
      onChange={() => {}}
      {...props}
    />
  ));
}

describe("built-in boolean activity property editor", () => {
  it("renders an accessible off switch with the property name", () => {
    const input = renderBooleanEditor();

    expect(input).not.toBeNull();
    expect(input.type).toBe("checkbox");
    expect(input.checked).toBe(false);
    expect(input.getAttribute("aria-label")).toBe("Can start workflow");
    expect(container.querySelector(".studio-property-switch-state")?.textContent).toBe("False");
  });

  it("renders Boolean and persisted string true values as on", () => {
    expect(renderBooleanEditor({ value: true }).checked).toBe(true);
    expect(container.querySelector(".studio-property-switch-state")?.textContent).toBe("True");

    expect(renderBooleanEditor({ value: "true" }).checked).toBe(true);
    expect(renderBooleanEditor({ value: "false" }).checked).toBe(false);
  });

  it("emits boolean values when toggled", () => {
    const onChange = vi.fn();
    const input = renderBooleanEditor({ onChange });

    flushSync(() => {
      input.click();
    });

    expect(onChange).toHaveBeenCalledWith(true);
  });

  it("preserves the disabled state", () => {
    const onChange = vi.fn();
    const input = renderBooleanEditor({ disabled: true, onChange });

    expect(input.disabled).toBe(true);
    input.click();
    expect(onChange).not.toHaveBeenCalled();
  });
});

describe("built-in option activity property editors", () => {
  it("emits the original typed dropdown value", () => {
    const onChange = vi.fn();
    renderEditor("studio.property.dropdown", { onChange });
    const select = container.querySelector("select")!;

    flushSync(() => {
      select.value = Array.from(select.options).find(option => option.textContent === "High")!.value;
      select.dispatchEvent(new Event("change", { bubbles: true }));
    });

    expect(onChange).toHaveBeenCalledWith(10);
  });

  it("renders a stale scalar value as an unavailable option without changing it", () => {
    const onChange = vi.fn();
    renderEditor("studio.property.dropdown", { value: 99, onChange });

    const selected = container.querySelector<HTMLOptionElement>("option:checked")!;
    expect(selected.textContent).toBe("99 (unavailable)");
    expect(onChange).not.toHaveBeenCalled();
  });

  it("renders stale collection values as checked unavailable entries that can be removed", () => {
    const onChange = vi.fn();
    renderEditor("studio.property.multiselect", { value: [1, 99], onChange });

    const labels = Array.from(container.querySelectorAll("label")).map(label => label.textContent);
    expect(labels).toContain("99 (unavailable)");
    const stale = Array.from(container.querySelectorAll<HTMLInputElement>("input[type='checkbox']"))
      .find(input => input.parentElement?.textContent === "99 (unavailable)")!;
    expect(stale.checked).toBe(true);

    flushSync(() => stale.click());
    expect(onChange).toHaveBeenCalledWith([1]);
  });

  it("does not report an empty provider-backed checklist while its options are unresolved", () => {
    renderEditor("studio.property.multiselect", {
      descriptor: {
        name: "Methods",
        displayName: "Methods",
        typeName: "System.Collections.Generic.ICollection`1[System.String]",
        uiSpecifications: { optionsProvider: { key: "catalog.methods", dependsOn: [] } }
      },
      value: []
    });

    expect(container.textContent).not.toContain("No options available.");
  });
});

function renderTypedEditor(id: string, descriptor: StudioActivityInputDescriptor, props: Partial<StudioActivityPropertyEditorProps> = {}) {
  const contribution = builtInPropertyEditors.find(editor => editor.id === id);
  if (!contribution) throw new Error(`Built-in property editor '${id}' was not registered.`);
  const Editor = contribution.component;
  flushSync(() => root.render(
    <Editor
      descriptor={descriptor}
      value={undefined}
      context={{ activity: {}, expressionDescriptors: [] }}
      onChange={() => {}}
      {...props}
    />
  ));
  return container.querySelector<HTMLInputElement>("input, textarea")!;
}

function resolves(id: string, descriptor: StudioActivityInputDescriptor, scope: "element" | "collection" = "element") {
  const contribution = builtInPropertyEditors.find(editor => editor.id === id)!;
  return contribution.supports(descriptor, { activity: {}, expressionDescriptors: [], scope });
}

// React installs a value tracker on controlled inputs; assigning `.value` directly updates the tracker
// so React skips onChange. Drive changes through the native setter to fire a genuine change event.
function typeInto(input: HTMLInputElement, value: string) {
  const setter = Object.getOwnPropertyDescriptor(window.HTMLInputElement.prototype, "value")!.set!;
  flushSync(() => {
    setter.call(input, value);
    input.dispatchEvent(new Event("input", { bubbles: true }));
  });
}

describe("numeric activity property editor", () => {
  const intDescriptor: StudioActivityInputDescriptor = { name: "ExpectedStatus", displayName: "Expected status", typeName: "System.Int32" };

  it("claims numeric CLR types in element scope but not string or option-backed inputs", () => {
    expect(resolves("studio.property.number", intDescriptor)).toBe(true);
    expect(resolves("studio.property.number", { name: "x", typeName: "System.Double" })).toBe(true);
    expect(resolves("studio.property.number", { name: "x", typeName: "System.String" })).toBe(false);
    expect(resolves("studio.property.number", { ...intDescriptor, uiSpecifications: { options: [{ label: "A", value: 1 }] } })).toBe(false);
  });

  it("emits a parsed number and labels the input accessibly", () => {
    const onChange = vi.fn();
    const input = renderTypedEditor("studio.property.number", intDescriptor, { onChange });
    expect(input.getAttribute("aria-label")).toBe("Expected status");

    typeInto(input, "404");
    expect(onChange).toHaveBeenLastCalledWith(404);
  });

  it("rejects non-numeric text with an inline error and does not emit it", () => {
    const onChange = vi.fn();
    const input = renderTypedEditor("studio.property.number", intDescriptor, { onChange });

    typeInto(input, "20a");
    expect(onChange).not.toHaveBeenCalled();
    expect(container.querySelector(".studio-property-error")?.textContent).toMatch(/valid/i);
    expect(input.getAttribute("aria-invalid")).toBe("true");
  });

  it("rejects a fractional value for an integer type", () => {
    const onChange = vi.fn();
    const input = renderTypedEditor("studio.property.number", intDescriptor, { onChange });
    typeInto(input, "1.5");
    expect(onChange).not.toHaveBeenCalled();
    expect(container.querySelector(".studio-property-error")?.textContent).toMatch(/whole/i);
  });
});

describe("TimeSpan activity property editor", () => {
  const descriptor: StudioActivityInputDescriptor = { name: "Timeout", displayName: "Timeout", typeName: "System.TimeSpan" };

  it("claims TimeSpan inputs and shows a format hint", () => {
    expect(resolves("studio.property.timespan", descriptor)).toBe(true);
    const input = renderTypedEditor("studio.property.timespan", descriptor);
    expect(input.getAttribute("placeholder")).toBe("hh:mm:ss");
    expect(container.querySelector(".studio-property-hint")?.textContent).toMatch(/hh:mm:ss/);
  });

  it("accepts a valid duration and flags a malformed one", () => {
    const onChange = vi.fn();
    const input = renderTypedEditor("studio.property.timespan", descriptor, { onChange });

    typeInto(input, "00:00:30");
    expect(onChange).toHaveBeenLastCalledWith("00:00:30");
    expect(container.querySelector(".studio-property-error")).toBeNull();

    typeInto(input, "30 seconds");
    expect(container.querySelector(".studio-property-error")?.textContent).toMatch(/hh:mm:ss/);
  });
});

describe("text property editors", () => {
  function edit(id: string, value: string, next: string) {
    const changes: unknown[] = [];
    const field = renderTypedEditor(id, { name: "Text", typeName: "System.String" }, { value, onChange: change => changes.push(change) });
    flushSync(() => {
      Object.getOwnPropertyDescriptor(HTMLTextAreaElement.prototype, "value")!.set!.call(field, next);
      field.dispatchEvent(new Event("input", { bubbles: true }));
    });
    const enter = new KeyboardEvent("keydown", { key: "Enter", bubbles: true, cancelable: true });
    field.dispatchEvent(enter);
    return { changes, takesEnter: !enter.defaultPrevented };
  }

  it("takes no line breaks in single-line text, but keeps the ones it already has", () => {
    expect(edit("studio.property.singleline", "/orders", "/orders\n/new")).toEqual({ changes: ["/orders /new"], takesEnter: false });
    expect(edit("studio.property.singleline", "a\nb", "a\nbc").changes).toEqual(["a\nbc"]);
  });

  it("takes line breaks in multiline text", () => {
    expect(edit("studio.property.multiline", "Dear", "Dear\ncustomer")).toEqual({ changes: ["Dear\ncustomer"], takesEnter: true });
  });
});

describe("combo box activity property editor", () => {
  const contentType: StudioActivityInputDescriptor = {
    name: "ContentType",
    typeName: "System.String",
    uiHint: "combobox",
    uiSpecifications: { options: [{ label: "JSON", value: "application/json" }] }
  };
  const winner = (scope: "element" | "collection") => [...builtInPropertyEditors]
    .sort((left, right) => (left.order ?? 0) - (right.order ?? 0))
    .find(editor => resolves(editor.id, contentType, scope))?.id;

  it("takes the value of a listed option and any other text", () => {
    const changes: unknown[] = [];
    const input = renderTypedEditor("studio.property.combobox", contentType, { onChange: change => changes.push(change) });

    flushSync(() => input.click());
    flushSync(() => document.querySelector<HTMLElement>("[role='option']")!.click());
    typeInto(input, "text/calendar");

    expect(changes).toEqual(["application/json", "text/calendar"]);
  });

  it("reports numbers for a number input, and an error for other text", () => {
    const changes: unknown[] = [];
    const input = renderTypedEditor("studio.property.combobox", {
      name: "StatusCode", typeName: "Int32?", uiHint: "combobox", uiSpecifications: { options: [{ label: "404 Not Found", value: 404 }] }
    }, { onChange: change => changes.push(change) });

    flushSync(() => input.click());
    flushSync(() => document.querySelector<HTMLElement>("[role='option']")!.click());
    typeInto(input, "418");
    typeInto(input, "teapot");

    expect(changes).toEqual([404, 418]);
    expect(input.getAttribute("aria-invalid")).toBe("true");
    expect(document.querySelector("[role='alert']")?.textContent).toBe("Enter a valid whole number.");
  });

  it("edits a single value and each item of a list, not the list as a whole", () => {
    expect(winner("element")).toBe("studio.property.combobox");
    expect(winner("collection")).toBeUndefined();
  });
});

describe("enum text fallback", () => {
  it("adds a title hint when an enum input has no options payload", () => {
    const input = renderTypedEditor("studio.property.singleline", {
      name: "ResponseMode",
      displayName: "Response mode",
      typeName: "Elsa.Http.ResponseMode",
      uiHint: "enum"
    });
    expect(input.getAttribute("title")).toMatch(/enum member/i);
    expect(input.getAttribute("aria-label")).toBe("Response mode");
  });

  it("does not add the enum hint once options are present (a real select is used instead)", () => {
    const enumWithOptions: StudioActivityInputDescriptor = {
      name: "ResponseMode",
      typeName: "Elsa.Http.ResponseMode",
      uiHint: "enum",
      uiSpecifications: { options: [{ label: "Default", value: "Default" }] }
    };
    // With options the dropdown editor wins; the singleline fallback should not add its enum hint.
    expect(resolves("studio.property.dropdown", enumWithOptions)).toBe(true);
  });
});

describe("masked password activity property editor", () => {
  const descriptor: StudioActivityInputDescriptor = { name: "ApiToken", displayName: "API token", typeName: "System.String", uiHint: "password" };
  const storedValue = "stored-value-words";

  // Mirrors the panel: the parent feeds each emitted value back in as the new `value`, and selecting another
  // activity (or a stored value changing from outside) replaces whatever was emitted.
  function Host({ initial, activityId, onChange, disabled }: { initial?: unknown; activityId?: string; onChange(value: unknown): void; disabled?: boolean }) {
    const [edit, setEdit] = React.useState<{ activityId?: string; initial?: unknown; value: unknown } | null>(null);
    const value = edit && edit.activityId === activityId && edit.initial === initial ? edit.value : initial;
    const Editor = builtInPropertyEditors.find(editor => editor.id === "studio.property.password")!.component;
    return (
      <Editor
        descriptor={descriptor}
        value={value}
        disabled={disabled}
        context={{ activity: {}, activityId, expressionDescriptors: [] }}
        onChange={next => { setEdit({ activityId, initial, value: next }); onChange(next); }}
      />
    );
  }

  const renderHost = (props: Parameters<typeof Host>[0]) => flushSync(() => root.render(<Host {...props} />));
  const field = () => container.querySelector<HTMLInputElement>("input");
  const replaceButton = () => container.querySelector<HTMLButtonElement>("button")!;
  const showsValueSet = () => field() === null && container.textContent?.includes("Value set");
  const startReplacing = (props: Parameters<typeof Host>[0]) => {
    renderHost(props);
    flushSync(() => replaceButton().click());
  };

  it("claims a password hint or a sensitive text input that is not secret-only in element scope", () => {
    expect(resolves("studio.property.password", descriptor)).toBe(true);
    expect(resolves("studio.property.password", { name: "x", typeName: "System.String", isSensitive: true })).toBe(true);
    expect(resolves("studio.property.password", { name: "x", typeName: "System.String", isSensitive: true, isCredential: true })).toBe(false);
    expect(resolves("studio.property.password", { name: "x", typeName: "System.String" })).toBe(false);
    expect(resolves("studio.property.password", { name: "x", typeName: "System.Int32", uiHint: "password" })).toBe(false);
    expect(resolves("studio.property.password", descriptor, "collection")).toBe(false);
  });

  it("masks what is typed, labels the field and opts out of password-manager autofill", () => {
    const onChange = vi.fn();
    renderHost({ onChange });

    const input = field()!;
    expect(input.type).toBe("password");
    expect(input.getAttribute("aria-label")).toBe("API token");
    expect(input.autocomplete).toBe("new-password");

    typeInto(input, "typed-words");
    expect(onChange).toHaveBeenLastCalledWith("typed-words");
    // The field stays in place while the parent feeds the typed value back in.
    expect(field()).toBe(input);
    expect(field()!.type).toBe("password");
  });

  it("never renders a stored value and offers to replace it instead", () => {
    const onChange = vi.fn();
    renderHost({ initial: storedValue, onChange });

    expect(field()).toBeNull();
    expect(container.innerHTML).not.toContain(storedValue);
    expect(container.textContent).toContain("Value set");
    expect(replaceButton().textContent).toBe("Replace");
    expect(replaceButton().getAttribute("aria-label")).toBe("Replace API token");
    expect(onChange).not.toHaveBeenCalled();
  });

  it("starts an empty field on Replace and leaves the stored value alone until something is typed", () => {
    const onChange = vi.fn();
    renderHost({ initial: storedValue, onChange });

    flushSync(() => replaceButton().click());
    expect(field()!.value).toBe("");
    expect(field()!.type).toBe("password");
    expect(container.innerHTML).not.toContain(storedValue);
    // Opening Replace and walking away must not erase the stored value.
    expect(onChange).not.toHaveBeenCalled();

    typeInto(field()!, "new-words");
    expect(onChange).toHaveBeenLastCalledWith("new-words");
    expect(field()!.value).toBe("new-words");
  });

  it("emits an empty value only when the author deliberately empties a replacement", () => {
    const onChange = vi.fn();
    renderHost({ initial: storedValue, onChange });
    flushSync(() => replaceButton().click());
    typeInto(field()!, "x");

    typeInto(field()!, "");

    expect(onChange).toHaveBeenLastCalledWith("");
    expect(field()).not.toBeNull();
  });

  it("returns to the stored value when the replacement field loses focus with nothing typed", () => {
    const onChange = vi.fn();
    startReplacing({ initial: storedValue, onChange });
    expect(document.activeElement).toBe(field());

    flushSync(() => field()!.blur());

    expect(showsValueSet()).toBe(true);
    expect(onChange).not.toHaveBeenCalled();
  });

  it("returns to the stored value on Escape with nothing typed and puts focus back on Replace", () => {
    const onChange = vi.fn();
    startReplacing({ initial: storedValue, onChange });

    flushSync(() => field()!.dispatchEvent(new KeyboardEvent("keydown", { key: "Escape", bubbles: true })));

    expect(showsValueSet()).toBe(true);
    expect(document.activeElement).toBe(replaceButton());
    expect(onChange).not.toHaveBeenCalled();
  });

  it("keeps a typed replacement when the field loses focus", () => {
    const onChange = vi.fn();
    startReplacing({ initial: storedValue, onChange });
    typeInto(field()!, "new-words");

    flushSync(() => field()!.blur());

    expect(field()!.value).toBe("new-words");
    expect(onChange).toHaveBeenLastCalledWith("new-words");
  });

  it("discards a half-typed replacement when another activity is selected", () => {
    startReplacing({ initial: storedValue, activityId: "first", onChange: vi.fn() });
    typeInto(field()!, "half-typed");

    renderHost({ initial: storedValue, activityId: "second", onChange: vi.fn() });

    expect(showsValueSet()).toBe(true);
  });

  it("starts the next activity at its stored value even when both store the same value", () => {
    startReplacing({ initial: storedValue, activityId: "first", onChange: vi.fn() });

    renderHost({ initial: storedValue, activityId: "second", onChange: vi.fn() });

    expect(showsValueSet()).toBe(true);
  });

  it("discards a half-typed replacement when the stored value changes from outside, even without an activity id", () => {
    startReplacing({ initial: storedValue, onChange: vi.fn() });
    typeInto(field()!, "half-typed");

    renderHost({ initial: "other-stored-words", onChange: vi.fn() });

    expect(showsValueSet()).toBe(true);
  });

  it("disables Replace when the input is read-only", () => {
    renderHost({ initial: storedValue, onChange: vi.fn(), disabled: true });

    expect(replaceButton().disabled).toBe(true);
  });
});
