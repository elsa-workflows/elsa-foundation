import { useEffect, useState, type ReactNode } from "react";
import { StudioField } from "@elsa-workflows/studio-ui";
import type { StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import { ActivationStrategySection } from "./ActivationStrategySection";
import { IncidentStrategySection } from "./IncidentStrategySection";
import { PersistenceModeSection } from "./PersistenceModeSection";
import { ValueRecordingSection } from "./ValueRecordingSection";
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
function InformationSection({ definition, definitionId, onMetaChange }: {
  definition: WorkflowDefinitionDetails["definition"] | undefined;
  definitionId: string;
  onMetaChange?(patch: { name?: string; description?: string }): void;
}) {
  const editable = !!onMetaChange;
  const [name, setName] = useState(definition?.name ?? "");
  const [description, setDescription] = useState(definition?.description ?? "");
  useEffect(() => { setName(definition?.name ?? ""); }, [definition?.name]);
  useEffect(() => { setDescription(definition?.description ?? ""); }, [definition?.description]);

  const commitName = () => {
    const trimmed = name.trim();
    if (trimmed && trimmed !== (definition?.name ?? "")) onMetaChange?.({ name: trimmed });
    else if (!trimmed) setName(definition?.name ?? "");
  };
  const commitDescription = () => {
    if (description !== (definition?.description ?? "")) onMetaChange?.({ description });
  };

  return (
    <section className="wf-properties-section">
      <h3>Information</h3>
      <dl className="wf-properties-info">
        <dt><label htmlFor="wf-def-name">Name</label></dt>
        <dd>
          {editable ? (
            <StudioField label="Workflow name"><input
              id="wf-def-name"
              type="text"
              aria-label="Workflow name"
              value={name}
              onChange={event => setName(event.target.value)}
              onBlur={commitName}
            /></StudioField>
          ) : (definition?.name ?? "—")}
        </dd>
        <dt><label htmlFor="wf-def-description">Description</label></dt>
        <dd>
          {editable ? (
            <StudioField label="Workflow description"><textarea
              id="wf-def-description"
              aria-label="Workflow description"
              rows={2}
              value={description}
              placeholder="No description"
              onChange={event => setDescription(event.target.value)}
              onBlur={commitDescription}
            /></StudioField>
          ) : (definition?.description?.trim() ? definition.description : <span className="wf-muted">No description</span>)}
        </dd>
        <dt>Definition ID</dt>
        <dd><code>{definitionId}</code></dd>
      </dl>
    </section>
  );
}

export function WorkflowPropertiesView({ details, draft, context, organization, readOnly, onStateChange, onDefinitionMetaChange }: {
  details: WorkflowDefinitionDetails | null;
  draft: WorkflowDraft;
  context: StudioEndpointContext;
  organization?: ReactNode;
  readOnly?: boolean;
  onStateChange(producer: StateProducer): void;
  onDefinitionMetaChange?(patch: { name?: string; description?: string }): void;
}) {
  return (
    <div className="wf-properties-view">
      <fieldset className="wf-snapshot-properties" disabled={readOnly}>
        <InformationSection
          definition={details?.definition}
          definitionId={draft.definitionId}
          onMetaChange={onDefinitionMetaChange}
        />
      </fieldset>
      {organization}
      <fieldset className="wf-snapshot-properties" disabled={readOnly}>
        <ActivationStrategySection
          context={context}
          strategyOptions={draft.state.strategyOptions}
          onChange={alias => onStateChange(state => ({
            ...state,
            strategyOptions: updateActivationStrategy(state.strategyOptions, alias)
          }))}
        />

        <IncidentStrategySection
          strategyOptions={draft.state.strategyOptions}
          context={context}
          onChange={incidentStrategy => onStateChange(state => ({
            ...state,
            strategyOptions: updateIncidentStrategyReference(state.strategyOptions, incidentStrategy)
          }))}
        />

        <PersistenceModeSection
          context={context}
          strategyOptions={draft.state.strategyOptions}
          onChange={persistenceMode => onStateChange(state => ({
            ...state,
            strategyOptions: updatePersistenceMode(state.strategyOptions, persistenceMode)
          }))}
        />

        <ValueRecordingSection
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
