import { AdvancedSection, CopyableIdentifier, StudioAlert, StudioField } from "@elsa-workflows/studio-ui";
import { listAvailableTaskFieldControls, resolveTaskFieldControl, type TaskFieldControlSource } from "./fieldControls";
import type { TaskField, TaskForm } from "./taskApi";

export function FormProperties({ form, disabled, onChange }: { form: TaskForm; disabled: boolean; onChange(update: Partial<TaskForm>): void }) {
  return <>
    <StudioField label="Name"><input value={form.name} maxLength={256} aria-invalid={!form.name.trim()} disabled={disabled} onChange={event => onChange({ name: event.target.value })} /></StudioField>
    <StudioField label="Description"><textarea maxLength={2000} value={form.description ?? ""} disabled={disabled} onChange={event => onChange({ description: event.target.value })} /></StudioField>
    <CopyableIdentifier label="Form ID" value={form.id} />
  </>;
}

const settingKeys = ["minimum", "maximum", "maxLength", "choices", "presentation", "mustBeTrue", "configuration"] as const;

export function FieldProperties({ field, fields, errors, disabled, fieldControls, onChange }: {
  field: TaskField;
  /** All fields of the form, so that a new control can choose a free key. */
  fields: TaskField[];
  errors: string[];
  disabled: boolean;
  fieldControls: TaskFieldControlSource;
  onChange(field: TaskField): void;
}) {
  const controlItems = listAvailableTaskFieldControls(fieldControls);
  const selected = resolveTaskFieldControl(field, fieldControls);
  const update = (change: Partial<TaskField>) => onChange({ ...field, ...change });
  const changeSettings = (value: unknown) => {
    if (typeof value !== "object" || value === null) return;
    update(Object.fromEntries(settingKeys.filter(key => Object.hasOwn(value, key)).map(key => [key, (value as TaskField)[key]])));
  };
  return <>
    <StudioField label="Label"><input value={field.label} disabled={disabled} aria-invalid={errors.some(error => error.includes("label"))} onChange={event => update({ label: event.target.value })} /></StudioField>
    <StudioField label="Key" description="Used as the response property name."><input value={field.key} disabled={disabled} aria-invalid={errors.some(error => error.includes("key"))} onChange={event => update({ key: event.target.value })} /></StudioField>
    <StudioField label="Type"><select value={selected.control?.legacyKind ?? selected.control?.id ?? field.controlId ?? ""} disabled={disabled} onChange={event => {
      const control = controlItems.find(item => item.legacyKind === event.target.value || item.id === event.target.value);
      if (!control) return;
      const created = control.createField(fields) as TaskField;
      onChange({ ...created, key: field.key, label: field.label, required: field.required,
        readOnly: field.readOnly, help: field.help, kind: control.legacyKind ?? control.valueKind,
        controlId: control.legacyKind ? undefined : control.id });
    }}>
      {selected.status !== "available" && field.controlId ? <option value={field.controlId} disabled>Unavailable: {field.controlId}</option> : null}
      {controlItems.map(item => <option key={item.id} value={item.legacyKind ?? item.id}>{item.label}</option>)}
    </select></StudioField>
    <label className="user-task-designer__checkbox"><input type="checkbox" checked={field.required} disabled={disabled} onChange={event => update({ required: event.target.checked })} />Required</label>
    <label className="user-task-designer__checkbox"><input type="checkbox" checked={field.readOnly} disabled={disabled} onChange={event => update({ readOnly: event.target.checked })} />Read only</label>
    <StudioField label="Help text"><textarea rows={2} value={field.help ?? ""} disabled={disabled} onChange={event => update({ help: event.target.value || undefined })} /></StudioField>
    {selected.status === "available" && selected.control ? selected.control.propertiesEditor ? <div className="user-task-designer__control-properties" key={selected.control.id}>
      {selected.control.propertiesLabel ? <AdvancedSection label={selected.control.propertiesLabel}>
        <div className="user-task-designer__advanced-content">
          <selected.control.propertiesEditor field={field} disabled={disabled} onChange={changeSettings} />
        </div>
      </AdvancedSection> : <selected.control.propertiesEditor field={field} disabled={disabled} onChange={changeSettings} />}
    </div> : null : <StudioAlert tone="danger">{selected.reason ?? "This field control is not available."} The original field configuration has been preserved.</StudioAlert>}
    {errors.length ? <ul className="user-task-designer__property-errors" aria-label="Selected field errors">{errors.map(error => <li key={error}>{error}</li>)}</ul> : null}
  </>;
}
