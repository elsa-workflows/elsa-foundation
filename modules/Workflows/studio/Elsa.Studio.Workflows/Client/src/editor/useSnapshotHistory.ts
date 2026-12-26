import { useCallback, useMemo, useRef, useState } from "react";
import { historyCaptureDelayMs } from "./constants";
import { canRedo, canUndo, createHistory, pushSnapshot, redo, undo, type HistoryState, type HistoryStep } from "./workflowHistory";

/** Undo and redo for a document whose every edit passes one place, which calls `record` before it applies the edit. */
export function useSnapshotHistory<T>(current: () => T, restore: (snapshot: T) => void) {
  const handlers = useRef({ current, restore });
  handlers.current = { current, restore };
  const lastEdit = useRef(-Infinity);
  const stored = useRef<HistoryState<T>>(createHistory());
  const [state, setState] = useState(stored.current);
  const store = useCallback((next: HistoryState<T>) => {
    stored.current = next;
    setState(next);
  }, []);

  const actions = useMemo(() => {
    const move = (step: HistoryStep<T> | null) => {
      if (!step) return;
      lastEdit.current = -Infinity;
      store(step.history);
      handlers.current.restore(step.snapshot);
    };
    return {
      /** Edits that follow each other at once, such as typing, are one step. */
      record() {
        const now = performance.now();
        const sameStep = now - lastEdit.current < historyCaptureDelayMs;
        lastEdit.current = now;
        if (!sameStep) store(pushSnapshot(stored.current, handlers.current.current()));
      },
      /** Corrects every step, for a change that is not an edit of the user. */
      rewrite(correct: (snapshot: T) => T) {
        store({ past: stored.current.past.map(correct), future: stored.current.future.map(correct) });
      },
      undo: () => move(undo(stored.current, handlers.current.current())),
      redo: () => move(redo(stored.current, handlers.current.current()))
    };
  }, [store]);
  return { ...actions, canUndo: canUndo(state), canRedo: canRedo(state) };
}
