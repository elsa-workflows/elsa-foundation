import React, { useState } from "react";
import { flushSync } from "react-dom";
import { createRoot } from "react-dom/client";
import { afterEach, describe, expect, it, vi } from "vitest";
import { OverflowMenu, StudioDialog, StudioDialogFooter } from "../../index";

let unmount: (() => void) | undefined;
afterEach(() => { unmount?.(); });

function mount(description?: string, onCloseAutoFocus?: (event: Event) => void) {
  const host = document.createElement("div");
  document.body.append(host);
  const root = createRoot(host);
  unmount = () => {
    flushSync(() => root.unmount());
    host.remove();
  };
  function Harness() {
    const [open, setOpen] = useState(false);
    const close = () => setOpen(false);
    return <>
      <button onClick={() => setOpen(true)}>Open</button>
      <StudioDialog open={open} onClose={close} title="Preferences" description={description} onCloseAutoFocus={onCloseAutoFocus}
        footer={<StudioDialogFooter onCancel={close} confirmLabel="Save" confirmType="button" />}>
        <input aria-label="Name" />
        <OverflowMenu ariaLabel="Export" items={[{ id: "csv", label: "Download CSV", onSelect() {} }]} />
      </StudioDialog>
    </>;
  }
  flushSync(() => root.render(<Harness />));
  const opener = host.querySelector("button")!;
  opener.focus();
  flushSync(() => opener.click());
  const dialog = document.querySelector<HTMLElement>('[role="dialog"]')!;
  return { dialog, opener };
}

describe("StudioDialog", () => {
  it("labels the dialog, renders the footer, traps focus and returns it after closing", async () => {
    const onCloseAutoFocus = vi.fn();
    const { dialog, opener } = mount("Choose how to display the workspace.", onCloseAutoFocus);
    expect(dialog.getAttribute("aria-modal")).toBe("true");
    expect(document.getElementById(dialog.getAttribute("aria-labelledby")!)?.textContent).toBe("Preferences");
    expect(document.getElementById(dialog.getAttribute("aria-describedby")!)?.textContent).toBe("Choose how to display the workspace.");
    expect([...dialog.querySelectorAll("footer button")].map(button => button.textContent)).toEqual(["Cancel", "Save"]);
    const close = dialog.querySelector<HTMLButtonElement>('button[aria-label="Close dialog"]')!;
    expect(document.activeElement).toBe(close);
    const last = dialog.querySelector<HTMLButtonElement>('footer button:last-child')!;
    last.focus();
    last.dispatchEvent(new KeyboardEvent("keydown", { key: "Tab", bubbles: true, cancelable: true }));
    expect(document.activeElement).toBe(close);
    flushSync(() => close.click());
    expect(dialog.isConnected).toBe(false);
    await vi.waitFor(() => expect(document.activeElement).toBe(opener));
    expect(onCloseAutoFocus).toHaveBeenCalledTimes(1);
  });

  it("shows a menu inside the dialog, and Escape closes the menu before the dialog", () => {
    const { dialog } = mount();
    const trigger = dialog.querySelector<HTMLButtonElement>("[aria-label=Export]")!;
    trigger.focus();
    flushSync(() => trigger.click());
    const menu = () => dialog.querySelector<HTMLElement>("[role=menu]");
    expect(menu()).toBeTruthy();
    const escape = () => flushSync(() => { document.activeElement!.dispatchEvent(new KeyboardEvent("keydown", { key: "Escape", bubbles: true, cancelable: true })); });
    escape();
    expect(menu()).toBeNull();
    expect(document.activeElement).toBe(trigger);
    escape();
    expect(dialog.isConnected).toBe(false);
  });

  it("does not reference a missing description", () => {
    const { dialog } = mount();
    expect(dialog.hasAttribute("aria-describedby")).toBe(false);
  });

  it("portals overlay and content as direct body children outside the page host", () => {
    const { dialog } = mount();
    const overlay = document.querySelector(".studio-dialog-overlay");
    const pageHost = [...document.body.children].find(node => node.querySelector("button") && !node.contains(dialog));
    expect(overlay).not.toBeNull();
    expect(overlay!.parentElement).toBe(document.body);
    expect(dialog.parentElement).toBe(document.body);
    expect(pageHost).toBeDefined();
    expect(pageHost!.contains(overlay!)).toBe(false);
    expect(pageHost!.contains(dialog)).toBe(false);
  });
});
