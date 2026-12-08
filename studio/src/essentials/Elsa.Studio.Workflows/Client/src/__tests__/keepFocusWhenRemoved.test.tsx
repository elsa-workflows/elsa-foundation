import React, { useRef } from "react";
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

function Harness({ menu }: { menu: boolean }) {
  const refresh = useRef<HTMLButtonElement>(null);
  return <div>
    <button ref={refresh} type="button">Refresh</button>
    <input aria-label="Search" />
    {menu ? <><KeepFocusWhenRemoved owns={element => element.getAttribute("aria-label") === "Actions for run-1"} fallback={() => refresh.current} />
      <OverflowMenu ariaLabel="Actions for run-1" items={[{ id: "cancel", label: "Cancel run", onSelect: () => {} }]} /></> : null}
  </div>;
}

function render(menu: boolean) {
  if (!mounted) {
    const container = document.createElement("div");
    document.body.append(container);
    mounted = { root: createRoot(container), container };
  }
  flushSync(() => mounted!.root.render(<Harness menu={menu} />));
  return mounted.container;
}

function refreshButton(container: HTMLElement) {
  return [...container.querySelectorAll("button")].find(button => button.textContent === "Refresh");
}

async function settle() {
  await new Promise(resolve => setTimeout(resolve, 0));
}

describe("KeepFocusWhenRemoved (#6212)", () => {
  it("moves focus to the fallback when the focused trigger is removed", async () => {
    const container = render(true);
    container.querySelector<HTMLButtonElement>("button[aria-label='Actions for run-1']")!.focus();

    render(false);
    await settle();

    expect(document.activeElement).toBe(refreshButton(container));
  });

  it("moves focus to the fallback when the menu is removed while its open popup has focus", async () => {
    const container = render(true);
    const trigger = container.querySelector<HTMLButtonElement>("button[aria-label='Actions for run-1']")!;
    flushSync(() => trigger.click());
    const item = document.body.querySelector<HTMLElement>("[role='menu'] [role='menuitem']")!;
    item.focus();
    expect(document.activeElement).toBe(item);
    render(false);
    await settle();

    expect(document.body.querySelector("[role='menu']")).toBeNull();
    expect(document.activeElement).toBe(refreshButton(container));
  });

  it("leaves focus alone when it is elsewhere on the page", async () => {
    const container = render(true);
    const search = container.querySelector<HTMLInputElement>("input[aria-label='Search']")!;
    search.focus();

    render(false);
    await settle();

    expect(document.activeElement).toBe(search);
  });

  it("does nothing when the whole page goes away", async () => {
    const container = render(true);
    container.querySelector<HTMLButtonElement>("button[aria-label='Actions for run-1']")!.focus();

    flushSync(() => mounted!.root.unmount());
    mounted!.container.remove();
    mounted = null;
    await settle();

    expect(document.activeElement).toBe(document.body);
  });
});
