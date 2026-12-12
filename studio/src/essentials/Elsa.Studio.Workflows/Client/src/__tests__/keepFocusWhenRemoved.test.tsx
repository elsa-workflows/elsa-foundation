import React, { Fragment, useRef } from "react";
import { flushSync } from "react-dom";
import { createRoot, type Root } from "react-dom/client";
import { OverflowMenu } from "@elsa-workflows/studio-ui";
import { afterEach, describe, expect, it } from "vitest";
import { KeepFocusWhenRemoved } from "../workflow-editor/KeepFocusWhenRemoved";

let mounted: { root: Root; container: HTMLDivElement } | null = null;

afterEach(() => {
  if (mounted) {
    flushSync(() => mounted!.root.unmount());
    mounted.container.remove();
    mounted = null;
  }
  document.body.querySelectorAll("[role='menu']").forEach(menu => menu.remove());
});

/** run-2's menu renders before run-1's, and each menu has its own fallback button. */
function Harness({ menus }: { menus: string[] }) {
  const fallbacks = useRef(new Map<string, HTMLButtonElement | null>());
  return <div>
    <button ref={element => { fallbacks.current.set("run-1", element); }} type="button">Refresh</button>
    <button ref={element => { fallbacks.current.set("run-2", element); }} type="button">Refresh run-2</button>
    <input aria-label="Search" />
    {["run-2", "run-1"].filter(id => menus.includes(id)).map(id => <Fragment key={id}>
      <KeepFocusWhenRemoved owns={element => element.getAttribute("aria-label") === `Actions for ${id}`} fallback={() => fallbacks.current.get(id) ?? null} />
      <OverflowMenu ariaLabel={`Actions for ${id}`} items={[{ id: "cancel", label: "Cancel run", onSelect: () => {} }]} />
    </Fragment>)}
  </div>;
}

function render(menus: string[]) {
  if (!mounted) {
    const container = document.createElement("div");
    document.body.append(container);
    mounted = { root: createRoot(container), container };
  }
  flushSync(() => mounted!.root.render(<Harness menus={menus} />));
  return mounted.container;
}

function button(container: HTMLElement, text: string) {
  return [...container.querySelectorAll("button")].find(candidate => candidate.textContent === text);
}

function openMenu(container: HTMLElement, id: string) {
  const trigger = container.querySelector<HTMLButtonElement>(`button[aria-label='Actions for ${id}']`)!;
  flushSync(() => trigger.click());
  const item = document.getElementById(trigger.getAttribute("aria-controls")!)!.querySelector<HTMLElement>("[role='menuitem']")!;
  item.focus();
  expect(document.activeElement).toBe(item);
  return item;
}

async function settle() {
  await new Promise(resolve => setTimeout(resolve, 0));
}

describe("KeepFocusWhenRemoved (#6212)", () => {
  it("moves focus to the fallback when the focused trigger is removed", async () => {
    const container = render(["run-1"]);
    container.querySelector<HTMLButtonElement>("button[aria-label='Actions for run-1']")!.focus();

    render([]);
    await settle();

    expect(document.activeElement).toBe(button(container, "Refresh"));
  });

  it("moves focus to the fallback when the menu is removed while its open popup has focus", async () => {
    const container = render(["run-1"]);
    openMenu(container, "run-1");

    render([]);
    await settle();

    expect(document.body.querySelector("[role='menu']")).toBeNull();
    expect(document.activeElement).toBe(button(container, "Refresh"));
  });

  it("lets only the menu that held focus move it", async () => {
    const container = render(["run-1", "run-2"]);
    openMenu(container, "run-1");

    render([]);
    await settle();

    expect(document.activeElement).toBe(button(container, "Refresh"));
  });

  it("leaves focus on the page when the removed menu did not hold it", async () => {
    render(["run-1"]);
    (document.activeElement as HTMLElement | null)?.blur();
    expect(document.activeElement).toBe(document.body);

    render([]);
    await settle();

    expect(document.activeElement).toBe(document.body);
  });

  it("does not take focus back from a control focused right after the menu went away", async () => {
    const container = render(["run-1"]);
    container.querySelector<HTMLButtonElement>("button[aria-label='Actions for run-1']")!.focus();
    const search = container.querySelector<HTMLInputElement>("input[aria-label='Search']")!;

    render([]);
    search.focus();
    await settle();

    expect(document.activeElement).toBe(search);
  });
});
