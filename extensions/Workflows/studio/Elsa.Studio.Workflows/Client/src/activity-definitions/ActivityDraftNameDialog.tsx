import { useState } from "react";
import { StudioDialog, StudioDialogFooter, StudioField } from "@elsa-workflows/studio-ui";

/** Tells the drafts of one activity apart. */
export function ActivityDraftNameDialog({ name, onSave, onClose }: { name: string; onSave(name: string): void; onClose(): void }) {
  const [value, setValue] = useState(name);
  const save = () => onSave(value.trim());
  return <StudioDialog open title="Name this draft" description="Useful when an activity has more than one draft. The name of the activity stays the same." onClose={onClose}
    footer={<StudioDialogFooter onCancel={onClose} confirmLabel="Save" confirmType="button" onConfirm={save} />}>
    <StudioField label="Draft name"><input value={value} maxLength={200} onChange={event => setValue(event.target.value)}
      onKeyDown={event => { if (event.key === "Enter") save(); }} /></StudioField>
  </StudioDialog>;
}
