import { useEffect, useMemo, useState } from "react";
import { Check } from "lucide-react";
import { jsonLanguageAdapter, StudioCodeEditor, type StudioCodeDiagnostic } from "@elsa-workflows/studio-code-editor";
import { useStudioUnsavedChanges } from "@elsa-workflows/studio-sdk";
import { getDialogs } from "../shared/dialogs";
import { serializeDraftToJson } from "../workflow-model/workflowSerialization";
import type { WorkflowDraft } from "../workflow-model/workflowTypes";

export function WorkflowCodeView({ draft, onApply, readOnly: mayNotEdit = false, inspectionSnapshot }: {
  draft: WorkflowDraft;
  onApply(text: string): string | null;
  readOnly?: boolean;
  /** Shown instead of the draft, whose unapplied text stays. */
  inspectionSnapshot?: WorkflowDraft;
}) {
  const serialized = useMemo(() => serializeDraftToJson(draft), [draft]);
  const [text, setText] = useState(serialized);
  const [baseline, setBaseline] = useState(serialized);
  const [error, setError] = useState<string | null>(null);

  // Re-sync the editor whenever the draft changes (Apply, undo/redo, external edits).
  useEffect(() => {
    setText(serialized);
    setBaseline(serialized);
    setError(null);
  }, [serialized]);

  const dirty = text !== baseline;
  useStudioUnsavedChanges({ dirty, dialogs: getDialogs(), subject: "JSON" });
  const readOnly = mayNotEdit || Boolean(inspectionSnapshot);
  const displayedText = inspectionSnapshot ? serializeDraftToJson(inspectionSnapshot) : text;
  const diagnostics: StudioCodeDiagnostic[] = error ? [{ severity: "error", message: error }] : [];

  const apply = () => setError(onApply(text));

  return (
    <div className="wf-code-view">
      {readOnly ? null : <div className="wf-code-view-toolbar">
        <span className="wf-muted">Edit the workflow definition as JSON. Changes apply to the draft when you click Apply.</span>
        <span className="wf-code-view-actions">
          <button type="button" disabled={!dirty} onClick={() => { setText(baseline); setError(null); }}>Reset</button>
          <button type="button" disabled={!dirty} onClick={apply}><Check size={14} /> Apply</button>
        </span>
      </div>}
      <div className="wf-code-view-editor">
        <StudioCodeEditor
          ariaLabel="Workflow JSON"
          document={{ uri: inspectionSnapshot ? "elsa://workflows/test-run-snapshot.json" : "elsa://workflows/definition.json", language: "json", value: displayedText }}
          readOnly={readOnly}
          languageAdapter={jsonLanguageAdapter}
          diagnostics={diagnostics}
          minHeight="0"
          theme="studio"
          onChange={next => { if (readOnly) return; setText(next.value); if (error) setError(null); }}
        />
      </div>
    </div>
  );
}
