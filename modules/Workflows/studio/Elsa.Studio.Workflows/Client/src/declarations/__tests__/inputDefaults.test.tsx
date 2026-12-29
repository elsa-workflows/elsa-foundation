import { useState } from "react";
import { flushSync } from "react-dom";
import { createRoot, type Root } from "react-dom/client";
import { afterEach, describe, expect, it } from "vitest";
import { createInput } from "../../workflow-model/workflowProperties";
import { updateDeclaration, type Declaration } from "../declarations";
import { InputDefaultField } from "../DefaultFields";
import { edit, field, options } from "./declarationHarness";

let root: Root;
let latest: Declaration;

afterEach(() => {
  flushSync(() => root.unmount());
  document.body.replaceChildren();
});

function render(alias: string, editor: string, more: Declaration = {}) {
  function Host() {
    const [item, setItem] = useState<Declaration>({ ...createInput({ name: "Order", alias }), ...more });
    latest = item;
    return <InputDefaultField item={item} options={options({ [alias]: editor })} onChange={patch => setItem(updateDeclaration("input", item, patch))} />;
  }
  const container = document.createElement("div");
  document.body.appendChild(container);
  root = createRoot(container);
  flushSync(() => root.render(<Host />));
  return container;
}

const toggle = (container: HTMLElement) => flushSync(() => field(container, "Has a default").click());

describe("the default of an input", () => {
  it("can be an explicit empty text, and can be taken away again", () => {
    const container = render("String", "text");
    toggle(container);
    expect(latest).toMatchObject({ defaultValue: "", defaultSyntax: "Literal" });
    toggle(container);
    expect(latest).not.toHaveProperty("defaultValue");
    expect(latest).not.toHaveProperty("defaultSyntax");
  });

  it("stores a number as a number", () => {
    const container = render("Int32", "number");
    toggle(container);
    edit(field(container, "Default"), "10");
    expect(latest).toMatchObject({ defaultValue: 10, defaultSyntax: "Literal" });
  });

  it("saves nothing of a number that can't be read", () => {
    const container = render("Int32", "number", { defaultValue: 5, defaultSyntax: "Literal" });
    field(container, "Default").focus();
    edit(field(container, "Default"), "999999999");
    edit(field(container, "Default"), "9999999999");
    expect(latest.defaultValue).toBe(5);
    expect(field(container, "Default").value).toBe("9999999999");
    expect(container.querySelector("[role='alert']")?.textContent).toBe("Value out of range.");
  });

  it("tells a Boolean without a default from one that is false", () => {
    const container = render("Boolean", "checkbox");
    const select = field(container, "Default") as HTMLSelectElement;
    expect(select.selectedOptions[0].textContent).toBe("No default");
    edit(select, "false");
    expect(latest.defaultValue).toBe(false);
    edit(select, "");
    expect(latest).not.toHaveProperty("defaultValue");
  });

  it("keeps invalid JSON in the field until it is corrected", () => {
    const container = render("JsonElement", "json", { defaultValue: {}, defaultSyntax: "Literal" });
    edit(field(container, "Default"), "{invalid");
    expect(field(container, "Default").value).toBe("{invalid");
    expect(container.textContent).toContain("Invalid JSON.");
    expect(latest.defaultValue).toEqual({});
    edit(field(container, "Default"), '{"id":10}');
    expect(latest.defaultValue).toEqual({ id: 10 });
    expect(container.querySelector("[role='alert']")).toBeNull();
  });

  it("reads a text default of an Object as JSON and keeps the author's layout once saved (#3190)", () => {
    const container = render("Object", "json", { defaultValue: "text", defaultSyntax: "Literal" });
    expect(field(container, "Default").value).toBe('"text"');
    const formatted = '{\n  "id": 10,\n  "lines": [1, 2]\n}';
    edit(field(container, "Default"), formatted);
    expect(latest.defaultValue).toEqual({ id: 10, lines: [1, 2] });
    expect(field(container, "Default").value).toBe(formatted);
  });
});
