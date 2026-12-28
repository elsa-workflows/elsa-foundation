import React from "react";
import { flushSync } from "react-dom";
import { createRoot } from "react-dom/client";
import { afterEach, beforeEach, expect, it, vi } from "vitest";
import { historyCaptureDelayMs } from "../constants";
import { useSnapshotHistory } from "../useSnapshotHistory";

beforeEach(() => { vi.useFakeTimers({ toFake: ["performance"] }); });
afterEach(() => { vi.useRealTimers(); });

function renderDocument() {
  let text = "";
  let history!: ReturnType<typeof useSnapshotHistory<string>>;
  function Harness() {
    history = useSnapshotHistory(() => text, snapshot => { text = snapshot; });
    return null;
  }
  const root = createRoot(document.createElement("div"));
  flushSync(() => root.render(<Harness />));
  return {
    read: () => text,
    edit(next: string, pause: number) {
      vi.advanceTimersByTime(pause);
      flushSync(() => history.record());
      text = next;
    },
    undo: () => flushSync(() => history.undo()),
    redo: () => flushSync(() => history.redo()),
    history: () => history
  };
}

it("takes edits that follow each other at once as one step", () => {
  const page = renderDocument();
  page.edit("a", 0);
  page.edit("ab", historyCaptureDelayMs - 1);
  page.edit("ab c", historyCaptureDelayMs);
  page.undo();
  expect(page.read()).toBe("ab");
  page.undo();
  expect(page.read()).toBe("");
  expect(page.history().canUndo).toBe(false);
  page.redo();
  page.redo();
  expect(page.read()).toBe("ab c");
});

it("keeps an edit right after an undo apart, and drops what could be redone", () => {
  const page = renderDocument();
  page.edit("a", 0);
  page.undo();
  page.edit("b", 1);
  expect(page.history().canRedo).toBe(false);
  page.undo();
  expect(page.read()).toBe("");
});
