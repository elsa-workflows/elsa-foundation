import React, { Activity } from "react";
import { flushSync } from "react-dom";
import { createRoot, type Root } from "react-dom/client";
import { afterEach, describe, expect, it, vi } from "vitest";
import { requestStudioNavigation, reviewStudioNavigation, studioNavigationGuardReleasedEvent, useStudioUnsavedChanges } from "../sdk";

let root: Root | undefined;
const unmount = () => { flushSync(() => root?.unmount()); root = undefined; };
afterEach(unmount);

interface ScreenProps { dirty: boolean; saving?: boolean; save?(): Promise<boolean> }
function render(answer: () => Promise<boolean> = async () => true) {
  const confirm = vi.fn(answer);
  let endProtection!: () => void;
  function Screen(props: ScreenProps) {
    endProtection = useStudioUnsavedChanges({ ...props, dialogs: { confirm }, subject: "secret" });
    return null;
  }
  root = createRoot(document.createElement("div"));
  const update = (props: ScreenProps, visible = true) =>
    flushSync(() => root!.render(<Activity mode={visible ? "visible" : "hidden"}><Screen {...props} /></Activity>));
  return { confirm, update, endProtection: () => endProtection() };
}
const leave = () => reviewStudioNavigation("/here", "/there");
const hasWork = () => !requestStudioNavigation("/here", "/here", "probe");
const closesBrowser = () => window.dispatchEvent(new Event("beforeunload", { cancelable: true }));

describe("useStudioUnsavedChanges", () => {
  it("lets the user leave a screen without changes", () => {
    const { confirm, update } = render();
    update({ dirty: false });
    expect(leave()).toBe(true);
    expect(closesBrowser()).toBe(true);
    expect(confirm).not.toHaveBeenCalled();
  });

  it("asks before discarding changes, and reports them without asking when the host only probes", async () => {
    const { confirm, update } = render(vi.fn().mockResolvedValueOnce(false).mockResolvedValueOnce(true));
    update({ dirty: true });
    expect(hasWork()).toBe(true);
    expect(closesBrowser()).toBe(false);
    expect(confirm).not.toHaveBeenCalled();
    expect(await leave()).toBe(false);
    expect(await leave()).toBe(true);
    expect(confirm.mock.calls[0]).toEqual([expect.objectContaining({ message: "Your changes to this secret will be lost." })]);
  });

  it("blocks leaving during a save without offering to discard it", () => {
    const { confirm, update } = render();
    update({ dirty: true, saving: true });
    expect(leave()).toBe(false);
    expect(confirm).not.toHaveBeenCalled();
  });

  it("saves what is left on a screen that saves by itself, and asks only when that fails", async () => {
    const { confirm, update } = render(async () => false);
    const save = vi.fn().mockResolvedValueOnce(true).mockResolvedValueOnce(false);
    update({ dirty: true, saving: true, save });
    expect(await leave()).toBe(true);
    expect(confirm).not.toHaveBeenCalled();
    expect(await leave()).toBe(false);
    expect(confirm).toHaveBeenCalledOnce();
  });

  it("asks when the user made an edit that the save doesn't cover while it ran", async () => {
    const { confirm, update } = render(async () => false);
    let saved!: (value: boolean) => void;
    update({ dirty: true, save: () => new Promise(resolve => { saved = resolve; }) });
    const decision = leave();
    update({ dirty: true });
    saved(true);
    expect(await decision).toBe(false);
    expect(confirm).toHaveBeenCalledOnce();
  });

  it("ignores an answer that arrives after the screen is gone", async () => {
    let answer!: (value: boolean) => void;
    const { update } = render(() => new Promise(resolve => { answer = resolve; }));
    update({ dirty: true });
    const decision = leave();
    unmount();
    answer(true);
    expect(await decision).toBe(false);
  });

  it("stops for good once the screen's own save leaves, although the form still holds the values", () => {
    const { update, endProtection } = render();
    update({ dirty: true, saving: true });
    endProtection();
    update({ dirty: true });
    expect(leave()).toBe(true);
  });

  it("tells the host when nothing holds it back any more", () => {
    const released = vi.fn();
    window.addEventListener(studioNavigationGuardReleasedEvent, released);
    const { update } = render();
    update({ dirty: true });
    expect(released).not.toHaveBeenCalled();
    update({ dirty: false });
    expect(released).toHaveBeenCalledOnce();
    window.removeEventListener(studioNavigationGuardReleasedEvent, released);
  });

  it("releases the host when the screen is removed, not when its tab goes to the background", async () => {
    const allowed = vi.fn();
    const released = () => allowed(requestStudioNavigation("/here", "/there"));
    window.addEventListener(studioNavigationGuardReleasedEvent, released);
    const { update } = render();
    update({ dirty: true });
    update({ dirty: true }, false);
    await Promise.resolve();
    expect(allowed).not.toHaveBeenCalled();
    update({ dirty: true });
    unmount();
    await Promise.resolve();
    expect(allowed.mock.calls).toEqual([[true]]);
    window.removeEventListener(studioNavigationGuardReleasedEvent, released);
  });
});
