import React, { Suspense } from "react";
import { flushSync } from "react-dom";
import { createRoot, type Root } from "react-dom/client";
import { afterEach, beforeEach, expect, it, vi } from "vitest";
import { lazyComponent, preloadWhenIdle } from "../sdk";

let root: Root;
let container: HTMLElement;

beforeEach(() => {
  container = document.body.appendChild(document.createElement("div"));
  root = createRoot(container);
});

afterEach(() => {
  flushSync(() => root.unmount());
  container.remove();
});

const Dialog = ({ name }: { name: string }) => <p>{name}</p>;
const show = (Component: typeof Dialog) =>
  flushSync(() => root.render(<Suspense fallback="Loading"><Component name="New workflow" /></Suspense>));

it("shows preloaded content at once, without the fallback", async () => {
  const LazyDialog = lazyComponent(async () => ({ default: Dialog }));
  await LazyDialog.preload();

  show(LazyDialog);

  expect(container.textContent).toBe("New workflow");
});

it("shows the fallback until code that was not preloaded arrives", async () => {
  show(lazyComponent(async () => ({ default: Dialog })));

  expect(container.textContent).toBe("Loading");
  await vi.waitFor(() => expect(container.textContent).toBe("New workflow"));
});

it("loads again when the preload failed", async () => {
  const load = vi.fn<() => Promise<{ default: typeof Dialog }>>()
    .mockRejectedValueOnce(new Error("offline"))
    .mockResolvedValue({ default: Dialog });
  const LazyDialog = lazyComponent(load);
  await LazyDialog.preload();

  show(LazyDialog);

  await vi.waitFor(() => expect(container.textContent).toBe("New workflow"));
});

it("preloads one component after the other", async () => {
  let finishFirst!: () => void;
  const first = { preload: vi.fn(() => new Promise<void>(resolve => { finishFirst = resolve; })) };
  const second = { preload: vi.fn(async () => {}) };

  preloadWhenIdle(first, second);

  await vi.waitFor(() => expect(first.preload).toHaveBeenCalled());
  expect(second.preload).not.toHaveBeenCalled();
  finishFirst();
  await vi.waitFor(() => expect(second.preload).toHaveBeenCalled());
});
