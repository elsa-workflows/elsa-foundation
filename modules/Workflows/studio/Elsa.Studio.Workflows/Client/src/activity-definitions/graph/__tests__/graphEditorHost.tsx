import React from "react";
import { flushSync } from "react-dom";
import type { StudioActivityDefinitionImplementationEditorProps } from "@elsa-workflows/studio-sdk";
import { historyCaptureDelayMs } from "../../../editor/constants";
import { useSnapshotHistory } from "../../../editor/useSnapshotHistory";
import { ActivityImplementationHostContext, type ActivityImplementationView } from "../../activityImplementationHost";
import { ActivityGraphImplementationEditor } from "../ActivityGraphImplementationEditor";

/** Edits that follow each other at once are one step. */
export const untilNextUndoStep = () => new Promise(resolve => window.setTimeout(resolve, historyCaptureDelayMs));

/** The graph editor with the undo and redo of the page around it. */
export function GraphEditorWithHistory(props: StudioActivityDefinitionImplementationEditorProps) {
  const viewRef = React.useRef<ActivityImplementationView>(null);
  const host = React.useMemo(() => ({ active: true, viewRef }), []);
  const { value, onChange } = props;
  const history = useSnapshotHistory(
    () => ({ value, view: viewRef.current?.capture() }),
    step => {
      onChange(step.value);
      if (step.view) viewRef.current?.restore(step.view, step.value);
    }
  );
  return <ActivityImplementationHostContext.Provider value={host}>
    <button type="button" disabled={!history.canUndo} onClick={history.undo}>Undo</button>
    <button type="button" disabled={!history.canRedo} onClick={history.redo}>Redo</button>
    <ActivityGraphImplementationEditor {...props} onChange={next => { history.record(); onChange(next); }} />
  </ActivityImplementationHostContext.Provider>;
}

export function inspectorSubject(container: HTMLElement) {
  return container.querySelector('aside[aria-label="Inspector"] h3')?.textContent;
}

export function inspectorTab(container: HTMLElement, label: string) {
  const tab = [...container.querySelectorAll<HTMLElement>('aside[aria-label="Inspector"] [role="tab"]')].find(item => item.textContent?.startsWith(label));
  if (!tab) throw new Error(`Inspector tab not found: ${label}`);
  return tab;
}

/** Opens the menu of the inspector and returns the action. */
export function inspectorAction(container: HTMLElement, label: string) {
  if (!document.querySelector('[role="menu"]')) {
    const trigger = container.querySelector<HTMLButtonElement>('aside[aria-label="Inspector"] button[aria-label^="More actions for"]');
    if (!trigger) throw new Error("The inspector has no menu.");
    flushSync(() => trigger.click());
  }
  const action = [...document.querySelectorAll<HTMLButtonElement>('[role="menuitem"]')].find(item => item.textContent === label);
  if (!action) throw new Error(`Inspector action not found: ${label}`);
  return action;
}
