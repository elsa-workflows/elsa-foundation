import React, { act } from "react";
import { createRoot, type Root } from "react-dom/client";
import { afterEach, beforeEach, expect, it, vi } from "vitest";
import { StudioResizableColumnHeader, useStudioColumnWidths } from "../ResizableColumns";

const storageKey = "elsa-studio.ui.test-table.columns";
let container: HTMLElement;
let root: Root;

function Table() {
  const columns = useStudioColumnWidths("test-table", { time: 86, source: 80 });
  return <div role="table" style={columns.style}>
    <StudioResizableColumnHeader columns={columns} id="time" label="Time" />
    <StudioResizableColumnHeader columns={columns} id="source" label="Source" />
  </div>;
}

const width = (id: string) => container.querySelector<HTMLElement>("[role=table]")!.style.getPropertyValue(`--column-${id}`);
const handle = () => container.querySelector<HTMLElement>("[aria-label='Resize Source column']")!;
const press = (key: string) => act(() => { handle().dispatchEvent(new KeyboardEvent("keydown", { key, bubbles: true })); });
const mount = () => act(() => { root = createRoot(container); root.render(<Table />); });

beforeEach(async () => {
  vi.stubGlobal("IS_REACT_ACT_ENVIRONMENT", true);
  Element.prototype.scrollIntoView = () => {};
  window.localStorage.clear();
  container = document.body.appendChild(document.createElement("div"));
  await mount();
});

afterEach(async () => {
  await act(() => root.unmount());
  container.remove();
  vi.unstubAllGlobals();
});

it("resizes one column with the keyboard, within its limits", async () => {
  await press("ArrowRight");
  expect([width("time"), width("source"), handle().getAttribute("aria-valuenow")]).toEqual(["86px", "88px", "88"]);
  await press("Home");
  await press("ArrowLeft");
  expect(width("source")).toBe("48px");
  await press("End");
  await press("ArrowRight");
  expect(width("source")).toBe("800px");
});

it("remembers the width until it is reset", async () => {
  await press("ArrowRight");
  await act(() => root.unmount());
  await mount();
  expect(width("source")).toBe("88px");

  await press("Enter");
  expect(width("source")).toBe("80px");
  await act(() => root.unmount());
  await mount();
  expect(width("source")).toBe("80px");
});

it("keeps a width that another table with the same key stored", async () => {
  window.localStorage.setItem(storageKey, JSON.stringify({ time: 300 }));
  await press("ArrowRight");
  expect(JSON.parse(window.localStorage.getItem(storageKey)!)).toEqual({ time: 300, source: 88 });
});

it.each([["wide", "80px"], [-50, "48px"]])("survives the stored width %s", async (stored, expected) => {
  await act(() => root.unmount());
  window.localStorage.setItem(storageKey, JSON.stringify({ source: stored }));
  await mount();
  expect(width("source")).toBe(expected);
});
