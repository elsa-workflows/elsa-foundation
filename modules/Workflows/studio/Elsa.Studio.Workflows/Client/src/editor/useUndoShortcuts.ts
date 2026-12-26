import { useEffect } from "react";
import { isWorkflowEditorKeyboardTarget } from "./clipboard/activityClipboardShortcuts";

/** Ctrl+Z and Ctrl+Y (or Ctrl+Shift+Z) for the canvas. A text field keeps its own undo. */
export function useUndoShortcuts(enabled: boolean, onUndo: () => void, onRedo: () => void) {
  useEffect(() => {
    if (!enabled) return;
    const handleKeyDown = (event: KeyboardEvent) => {
      if (!(event.metaKey || event.ctrlKey) || event.altKey) return;
      const key = event.key.toLowerCase();
      if (key !== "z" && key !== "y" || isWorkflowEditorKeyboardTarget(event)) return;
      event.preventDefault();
      // An undo below an open menu or dialog could change what its actions are about.
      if (document.querySelector("[aria-modal='true'], [role='menu']")) return;
      if (key === "z" && !event.shiftKey) onUndo();
      else onRedo();
    };
    window.addEventListener("keydown", handleKeyDown, true);
    return () => window.removeEventListener("keydown", handleKeyDown, true);
  }, [enabled, onRedo, onUndo]);
}
