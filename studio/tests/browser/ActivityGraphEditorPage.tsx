import React, { Suspense, lazy, useMemo, useRef, useState } from "react";
import type { StudioActivityDefinitionImplementationEditorProps } from "@elsa-workflows/studio-sdk";
import { StudioEditorPage, type StudioEditorPageProps, type StudioEditorView } from "@elsa-workflows/studio-ui";
import { ActivityImplementationHostContext, type ActivityImplementationView } from "../../../extensions/Workflows/studio/Elsa.Studio.Workflows/Client/src/activity-definitions/activityImplementationHost";
import { useSnapshotHistory } from "../../../extensions/Workflows/studio/Elsa.Studio.Workflows/Client/src/editor/useSnapshotHistory";
import "../../../extensions/Workflows/studio/Elsa.Studio.Workflows/Client/src/editor/editorFrame.css";

const ActivityGraphImplementationEditor = lazy(() => import("../../../extensions/Workflows/studio/Elsa.Studio.Workflows/Client/src/activity-definitions/graph/ActivityGraphImplementationEditor").then(module => ({ default: module.ActivityGraphImplementationEditor })));

/** The graph editor on an editor page, as the editor of reusable activities shows it, without the requests around a draft. */
export function ActivityGraphEditorPage({ editor, views = [], ...page }: Pick<StudioEditorPageProps, "notice" | "secondaryAction" | "menu"> & {
  editor: StudioActivityDefinitionImplementationEditorProps;
  views?: StudioEditorView[];
}) {
  const [activeView, setActiveView] = useState("designer");
  const active = activeView === "designer";
  const viewRef = useRef<ActivityImplementationView>(null);
  const host = useMemo(() => ({ active, viewRef }), [active]);
  const history = useSnapshotHistory(
    () => ({ value: editor.value, view: viewRef.current?.capture() }),
    step => {
      editor.onChange(step.value);
      if (step.view) viewRef.current?.restore(step.view, step.value);
    }
  );
  return <div className="wf-editor ad-draft-editor">
    <StudioEditorPage
      {...page}
      title="Browser graph activity"
      subject="activity"
      history={{ canUndo: history.canUndo && !editor.readOnly, canRedo: history.canRedo && !editor.readOnly, onUndo: history.undo, onRedo: history.redo }}
      views={[{ id: "designer", label: "Designer", content: <section className="ad-implementation-shell" aria-label="Designer">
        <ActivityImplementationHostContext.Provider value={host}>
          <Suspense fallback={<p role="status">Loading graph designer…</p>}><ActivityGraphImplementationEditor {...editor} onChange={next => { history.record(); editor.onChange(next); }} /></Suspense>
        </ActivityImplementationHostContext.Provider>
      </section> }, ...views]}
      activeView={activeView}
      onSelectView={setActiveView}
    />
  </div>;
}
