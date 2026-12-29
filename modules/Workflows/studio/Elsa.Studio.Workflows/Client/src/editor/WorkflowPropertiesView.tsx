import { useEffect, useState, type ReactNode } from "react";
import { StudioCodeChip, StudioField } from "@elsa-workflows/studio-ui";
import type { StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import { ActivationStrategyField } from "./ActivationStrategyField";
import { IncidentStrategyField } from "./IncidentStrategyField";
import { PersistenceModeField } from "./PersistenceModeField";
import { ValueRecordingFields } from "./ValueRecordingFields";
import {
  updateActivationStrategy,
  updateIncidentStrategyReference,
  updatePersistenceMode,
  updateValueRecording
} from "../workflow-model/workflowProperties";
import type { WorkflowDefinitionDetails, WorkflowDefinitionState, WorkflowDraft } from "../workflow-model/workflowTypes";

type StateProducer = (state: WorkflowDefinitionState) => WorkflowDefinitionState;

// Editable name/description bound to the definition metadata. Local state keeps typing smooth and
// commits on blur (the metadata save path is separate from the draft/state autosave). It re-seeds when
// the definition changes underneath (e.g. after a reload or an accepted save).
function DefinitionFields({ definition, onMetaChange }: {
  definition: WorkflowDefinitionDetails["definition"] | undefined;
  onMetaChange(patch: { name?: string; description?: string }): void;
}) {
  const [name, setName] = useState(definition?.name ?? "");
  const [description, setDescription] = useState(definition?.description ?? "");
  useEffect(() => { setName(definition?.name ?? ""); }, [definition?.name]);
  useEffect(() => { setDescription(definition?.description ?? ""); }, [definition?.description]);

  const commitName = () => {
    const trimmed = name.trim();
    if (trimmed && trimmed !== (definition?.name ?? "")) onMetaChange({ name: trimmed });
    else if (!trimmed) setName(definition?.name ?? "");
  };
  const commitDescription = () => {
    if (description !== (definition?.description ?? "")) onMetaChange({ description });
  };

  return <>
    <StudioField label="Name">
      <input id="wf-def-name" type="text" aria-label="Workflow name" value={name}
        onChange={event => setName(event.target.value)} onBlur={commitName} />
    </StudioField>
    <StudioField label="Description">
      <textarea id="wf-def-description" aria-label="Workflow description" rows={2} value={description}
        onChange={event => setDescription(event.target.value)} onBlur={commitDescription} />
    </StudioField>
  </>;
}

export function WorkflowPropertiesView({ details, draft, context, organization, readOnly, onStateChange, onDefinitionMetaChange }: {
  details: WorkflowDefinitionDetails | null;
  draft: WorkflowDraft;
  context: StudioEndpointContext;
  organization?: ReactNode;
  readOnly?: boolean;
  onStateChange(producer: StateProducer): void;
  onDefinitionMetaChange(patch: { name?: string; description?: string }): void;
}) {
  return (
    <div className="wf-properties-view wf-properties-form">
      <fieldset disabled={readOnly}>
        <DefinitionFields definition={details?.definition} onMetaChange={onDefinitionMetaChange} />
      </fieldset>
      {organization}
      <dl className="wf-properties-facts">
        <div>
          <dt>Definition ID</dt>
          <dd><StudioCodeChip copyValue={draft.definitionId} copyLabel="Copy definition ID">{draft.definitionId}</StudioCodeChip></dd>
        </div>
      </dl>
      <fieldset disabled={readOnly} aria-labelledby="wf-run-settings">
        <header>
          <h3 id="wf-run-settings">Runs</h3>
          <p>Changes apply to runs of the next published version.</p>
        </header>
        <ActivationStrategyField
          context={context}
          strategyOptions={draft.state.strategyOptions}
          onChange={alias => onStateChange(state => ({
            ...state,
            strategyOptions: updateActivationStrategy(state.strategyOptions, alias)
          }))}
        />

        <IncidentStrategyField
          strategyOptions={draft.state.strategyOptions}
          context={context}
          onChange={incidentStrategy => onStateChange(state => ({
            ...state,
            strategyOptions: updateIncidentStrategyReference(state.strategyOptions, incidentStrategy)
          }))}
        />

        <PersistenceModeField
          context={context}
          strategyOptions={draft.state.strategyOptions}
          onChange={persistenceMode => onStateChange(state => ({
            ...state,
            strategyOptions: updatePersistenceMode(state.strategyOptions, persistenceMode)
          }))}
        />

        <ValueRecordingFields
          strategyOptions={draft.state.strategyOptions}
          onChange={recording => onStateChange(state => ({
            ...state,
            strategyOptions: updateValueRecording(state.strategyOptions, recording)
          }))}
        />
      </fieldset>
    </div>
  );
}
