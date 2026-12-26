import { StudioField } from "@elsa-workflows/studio-ui";
import { useState } from "react";
import { activityDescriptionMaxLength, activityDisplayNameMaxLength } from "../activities/activityPresentation";
import type { ActivityPresentationRecord } from "../workflow-model/workflowTypes";

type Presentation = Pick<ActivityPresentationRecord, "displayName" | "description">;

export function ActivityPresentationFields({ presentation, label, onChange }: {
  presentation?: Presentation | null;
  label: string;
  onChange?(presentation: Presentation): void;
}) {
  const [displayName, setDisplayName] = useEditingValue(presentation?.displayName);
  const [description, setDescription] = useEditingValue(presentation?.description);
  return <div className="wf-activity-presentation-fields">
    <StudioField label={<><span>Display name</span></>}><input type="text" maxLength={activityDisplayNameMaxLength} value={displayName}
        placeholder={label} disabled={!onChange}
        onChange={event => {
          setDisplayName(event.target.value);
          onChange?.({ displayName: event.target.value, description });
        }} /><LengthNote length={displayName.length} max={activityDisplayNameMaxLength} /></StudioField>
    <StudioField label={<><span>Description</span></>}><textarea rows={3} maxLength={activityDescriptionMaxLength} value={description}
        placeholder="Explain what this activity does in this workflow." disabled={!onChange}
        onChange={event => {
          setDescription(event.target.value);
          onChange?.({ displayName, description: event.target.value });
        }} /><LengthNote length={description.length} max={activityDescriptionMaxLength} /></StudioField>
  </div>;
}

/** The limit matters only to who comes near it. */
function LengthNote({ length, max }: { length: number; max: number }) {
  return length > max * 0.8 ? <small>{length}/{max}</small> : null;
}

function useEditingValue(value: string | null | undefined) {
  const incoming = value ?? "";
  const [state, setState] = useState({ incoming, editing: incoming });
  if (state.incoming !== incoming) {
    // Keep a word separator while autosave echoes the trimmed value. Actual changes
    // from undo, redo, or another document replace the local field immediately.
    setState({ incoming, editing: state.editing.trim() === incoming.trim() ? state.editing : incoming });
  }
  return [state.editing, (editing: string) => setState(current => ({ ...current, editing }))] as const;
}
