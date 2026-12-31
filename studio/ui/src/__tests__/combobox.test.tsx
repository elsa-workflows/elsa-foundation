import React, { useState } from "react";
import { flushSync } from "react-dom";
import { createRoot, type Root } from "react-dom/client";
import { afterEach, beforeEach, describe, expect, it } from "vitest";
import { StudioCombobox } from "../forms/Combobox";

let host: HTMLDivElement;
let root: Root;

beforeEach(() => {
  host = document.body.appendChild(document.createElement("div"));
  root = createRoot(host);
  flushSync(() => root.render(<Harness />));
});

afterEach(() => {
  flushSync(() => root.unmount());
  host.remove();
});

function Harness() {
  const [value, setValue] = useState("");
  return <StudioCombobox label="Queue" value={value} onChange={setValue}
    options={[{ value: "q-1", label: "Invoices" }, { value: "q-2", label: "Orders" }, { value: "returns" }, { value: "404", label: "404 Not Found" }]} />;
}

const input = () => host.querySelector<HTMLInputElement>("input")!;
const options = () => [...document.querySelectorAll("[role='option']")].map(option => option.textContent);
const press = (key: string) => {
  const event = new KeyboardEvent("keydown", { key, bubbles: true, cancelable: true });
  flushSync(() => input().dispatchEvent(event));
  return event;
};
const type = (text: string) => flushSync(() => {
  Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, "value")!.set!.call(input(), text);
  input().dispatchEvent(new Event("input", { bubbles: true }));
});

describe("StudioCombobox", () => {
  it("opens for a click, not for the focus alone", () => {
    flushSync(() => input().focus());
    expect(options()).toEqual([]);
    flushSync(() => input().click());
    expect(options()).toEqual(["Invoicesq-1", "Ordersq-2", "returns", "404 Not Found"]);
  });

  it("finds an option by label or value, and stores its value", () => {
    type("invo");
    expect(options()).toEqual(["Invoicesq-1"]);
    type("Q-2");
    press("ArrowDown");
    press("Enter");
    expect(input().value).toBe("q-2");
    expect(options()).toEqual([]);
  });

  it("wraps from the first to the last option and names the active one", () => {
    press("ArrowUp");
    expect(document.getElementById(input().getAttribute("aria-activedescendant")!)?.textContent).toBe("404 Not Found");
    press("ArrowUp");
    expect(document.getElementById(input().getAttribute("aria-activedescendant")!)?.textContent).toBe("returns");
  });

  it("closes only the list on Escape, and leaves the next Escape to the panel around it", () => {
    let reached = 0;
    const listener = () => { reached++; };
    window.addEventListener("keydown", listener);
    flushSync(() => input().click());
    press("Escape");
    expect(options()).toEqual([]);
    expect(reached).toBe(0);
    press("Escape");
    expect(reached).toBe(1);
    window.removeEventListener("keydown", listener);
  });

  it("keeps the focus in the field while the list is scrolled by its scrollbar", () => {
    flushSync(() => input().click());
    const press = new MouseEvent("mousedown", { bubbles: true, cancelable: true });
    document.querySelector("[role='listbox']")!.dispatchEvent(press);
    expect(press.defaultPrevented).toBe(true);
  });

  it("keeps other text, and leaves Enter to the form when no option is active", () => {
    type("something else");
    expect(input().value).toBe("something else");
    expect(options()).toEqual([]);
    expect(press("Enter").defaultPrevented).toBe(false);
  });
});
