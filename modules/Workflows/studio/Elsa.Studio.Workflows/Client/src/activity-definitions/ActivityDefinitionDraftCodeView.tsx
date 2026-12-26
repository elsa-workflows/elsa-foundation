import { useEffect, useMemo, useState } from "react";
import { StudioButton } from "@elsa-workflows/studio-ui";
import {
  StudioCodeEditor,
  type StudioCodeDiagnostic,
  type StudioCodeLanguageAdapter
} from "@elsa-workflows/studio-code-editor";
import type { ActivityDefinitionDraftView } from "./activityDefinitionTypes";
import {
  applyActivityDefinitionDraftJson,
  serializeActivityDefinitionDraftJson
} from "./activityDefinitionDraftJson";

const jsonLanguageAdapter: StudioCodeLanguageAdapter = {
  language: "json",
  displayName: "Activity Definition JSON"
};

export interface ActivityDefinitionDraftCodeBufferState {
  dirty: boolean;
  valid: boolean;
}

export function ActivityDefinitionDraftCodeView({
  draft,
  readOnly,
  onApply,
  onBufferStateChange
}: {
  draft: ActivityDefinitionDraftView;
  readOnly: boolean;
  onApply(draft: ActivityDefinitionDraftView): void;
  onBufferStateChange(state: ActivityDefinitionDraftCodeBufferState): void;
}) {
  const serialized = useMemo(() => serializeActivityDefinitionDraftJson(draft), [draft]);
  const [text, setText] = useState(serialized);
  const [baseline, setBaseline] = useState(serialized);

  useEffect(() => {
    setText(serialized);
    setBaseline(serialized);
  }, [serialized]);

  const dirty = text !== baseline;
  const parsed = dirty ? applyActivityDefinitionDraftJson(draft, text) : { draft };
  const error = "error" in parsed ? parsed.error : null;
  const valid = !error;

  useEffect(() => {
    onBufferStateChange({ dirty, valid });
  }, [dirty, onBufferStateChange, valid]);

  const diagnostics: StudioCodeDiagnostic[] = error
    ? [{ severity: "error", message: error }]
    : [];

  const apply = () => {
    const result = applyActivityDefinitionDraftJson(draft, text);
    if ("error" in result) return;
    onApply(result.draft);
  };

  return (
    <div className="wf-code-view ad-code-view">
      <div className="wf-code-view-toolbar">
        <span className="wf-muted">The inputs, outputs, outcomes and design of this activity. Changes take effect when you apply them.</span>
        <span className="wf-code-view-actions">
          <StudioButton size="sm" disabled={!dirty || readOnly} onClick={() => setText(baseline)}>Reset</StudioButton>
          <StudioButton size="sm" variant="primary" disabled={!dirty || !valid || readOnly} onClick={apply}>Apply</StudioButton>
        </span>
      </div>
      <div className="wf-code-view-editor">
        <StudioCodeEditor
          ariaLabel="Activity Definition JSON"
          document={{
            uri: `elsa://activity-definitions/${encodeURIComponent(draft.definitionId)}/draft.json`,
            language: "json",
            value: text
          }}
          languageAdapter={jsonLanguageAdapter}
          diagnostics={diagnostics}
          readOnly={readOnly}
          minHeight="0"
          theme="studio"
          onChange={next => setText(next.value)}
        />
      </div>
    </div>
  );
}
