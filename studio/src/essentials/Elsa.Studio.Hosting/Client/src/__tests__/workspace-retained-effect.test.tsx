import React from "react";
import { flushSync } from "react-dom";
import { createRoot, type Root } from "react-dom/client";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { useStudioWorkspaceRetainedEffect } from "../sdk";

let container: HTMLDivElement;
let root: Root;
const stop = vi.fn();
const start = vi.fn((id: string) => () => stop(id));
const returned = vi.fn();

function Screen({ id }: { id: string }) {
  useStudioWorkspaceRetainedEffect(() => start(id), [id], returned);
  return null;
}

function show(id: string, visible = true) {
  flushSync(() => root.render(<React.Activity mode={visible ? "visible" : "hidden"}><Screen id={id} /></React.Activity>));
}

beforeEach(() => {
  vi.clearAllMocks();
  container = document.createElement("div");
  document.body.append(container);
  root = createRoot(container);
});

afterEach(() => {
  flushSync(() => root.unmount());
  container.remove();
});

describe("useStudioWorkspaceRetainedEffect", () => {
  it("keeps running while its tab is in the background and reports the return", () => {
    show("a");
    show("a", false);
    expect(stop).not.toHaveBeenCalled();
    expect(returned).not.toHaveBeenCalled();

    show("a");
    expect(start).toHaveBeenCalledTimes(1);
    expect(returned).toHaveBeenCalledTimes(1);
  });

  it("starts again when its value changes, also when that happened in the background", () => {
    show("a");
    show("b");
    expect(stop).toHaveBeenLastCalledWith("a");

    show("c", false);
    show("c");
    expect(stop).toHaveBeenLastCalledWith("b");
    expect(start.mock.calls).toEqual([["a"], ["b"], ["c"]]);
    expect(returned).not.toHaveBeenCalled();
  });

  it("stops at once when the screen leaves a visible tab, and starts for the next one", () => {
    show("a");
    flushSync(() => root.render(null));
    expect(stop.mock.calls).toEqual([["a"]]);

    show("a");
    expect(start).toHaveBeenCalledTimes(2);
  });

  it("stops when its tab is closed in the background", async () => {
    show("a");
    show("a", false);
    flushSync(() => root.render(null));
    await Promise.resolve();
    expect(stop.mock.calls).toEqual([["a"]]);
  });

  it("behaves like an ordinary effect outside a workspace tab", () => {
    flushSync(() => root.render(<Screen id="a" />));
    flushSync(() => root.render(null));
    expect(start).toHaveBeenCalledTimes(1);
    expect(stop).toHaveBeenCalledTimes(1);
  });
});
