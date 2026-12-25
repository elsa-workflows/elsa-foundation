import React from "react";
import { flushSync } from "react-dom";
import { createRoot, type Root } from "react-dom/client";
import { afterEach, beforeEach, expect, it, vi } from "vitest";
import { NavigationLink } from "../app/navigation/NavigationLink";
import { studioWorkspaceTabRequestedEvent, type StudioWorkspaceTabRequest } from "../sdk";

const path = "/settings/cluster-settings";
let container: HTMLDivElement;
let root: Root;
let onNavigate: ReturnType<typeof vi.fn<(path: string) => void>>;
let requests: StudioWorkspaceTabRequest[];
let tabsAvailable: boolean;

const onRequest = (event: Event) => {
  requests.push((event as CustomEvent<StudioWorkspaceTabRequest>).detail);
  if (tabsAvailable) event.preventDefault();
};

beforeEach(() => {
  container = document.createElement("div");
  document.body.append(container);
  root = createRoot(container);
  onNavigate = vi.fn();
  requests = [];
  tabsAvailable = true;
  window.addEventListener(studioWorkspaceTabRequestedEvent, onRequest);
  flushSync(() => root.render(<NavigationLink path={path} onNavigate={onNavigate}>Cluster settings</NavigationLink>));
});

afterEach(() => {
  flushSync(() => root.unmount());
  container.remove();
  window.removeEventListener(studioWorkspaceTabRequestedEvent, onRequest);
});

/** Returns whether the link itself handled the click. Cancels it afterwards, because jsdom cannot navigate. */
function click(modifiers: MouseEventInit = {}) {
  let handled: boolean | undefined;
  document.addEventListener("click", event => { handled = event.defaultPrevented; event.preventDefault(); }, { once: true });
  flushSync(() => container.querySelector("a")!.dispatchEvent(new MouseEvent("click", { bubbles: true, cancelable: true, button: 0, ...modifiers })));
  return handled;
}

it("navigates in place on an ordinary click", () => {
  expect(container.querySelector("a")!.getAttribute("href")).toBe(path);
  expect(click()).toBe(true);
  expect(onNavigate).toHaveBeenCalledWith(path);
  expect(requests).toEqual([]);
});

it("opens a workspace tab on Alt/Option, and leaves the click to the browser when there are no tabs", () => {
  expect(click({ altKey: true })).toBe(true);
  tabsAvailable = false;
  expect(click({ altKey: true })).toBe(false);
  expect(requests).toEqual([{ path, activate: true }, { path, activate: true }]);
  expect(onNavigate).not.toHaveBeenCalled();
});

it.each([
  ["Ctrl", { ctrlKey: true }], ["Cmd", { metaKey: true }], ["Shift", { shiftKey: true }],
  ["middle", { button: 1 }], ["Alt+Ctrl", { altKey: true, ctrlKey: true }]
] as const)("leaves a %s click to the browser", (_name, modifiers) => {
  expect(click(modifiers)).toBe(false);
  expect(requests).toEqual([]);
  expect(onNavigate).not.toHaveBeenCalled();
});
