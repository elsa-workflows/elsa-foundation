import { useEffect, useMemo, useRef, useState } from "react";
import { arrayMove } from "@dnd-kit/sortable";
import { useStudioUnsavedChanges, useStudioWorkspaceTitle, useStudioWorkspaceWhenActive, type ElsaStudioModuleApi } from "@elsa-workflows/studio-sdk";
import { StatusChip, StudioAlert, StudioButton, StudioEditorPage, StudioEditorWorkspace, StudioShellBreadcrumbs, type OverflowMenuItem, type StudioEditorIssue, type StudioEditorSaveState, type StudioEditorWorkspaceHandle } from "@elsa-workflows/studio-ui";
import { ArrowLeft, Plus } from "lucide-react";
import { builtInTaskFieldControls, listAvailableTaskFieldControls } from "./fieldControls";
import { FormCanvas, type FieldRow } from "./FormCanvas";
import { createFieldRowId, duplicateTaskField, maximumFields, validateTaskFields } from "./formDesignerModel";
import { FieldProperties, FormProperties } from "./FormProperties";
import { FormSourceEditor } from "./FormSourceEditor";
import { FormVersions } from "./FormVersions";
import { ContributedTaskForm } from "./TaskForm";
import { isConflict, message, type FormDefinition, type TaskField, type TaskForm } from "./taskApi";
import { formsPath } from "./taskNavigation";
import { useFormDraft } from "./useFormDraft";
import "./formDesigner.css";

/** Edits an opened form. Mount it again for another form or another revision. */
export function FormDesigner({ api, opened, canEdit, autosave, onAutosaveChange, navigate, onReload, onReopen }: {
  api: ElsaStudioModuleApi;
  opened: FormDefinition;
  canEdit: boolean;
  autosave: boolean;
  onAutosaveChange(autosave: boolean): void;
  navigate(path: string): void;
  onReload(): void;
  /** Continues with a definition that the server returned, such as the published form after its draft was discarded. */
  onReopen(definition: FormDefinition): void;
}) {
  const fieldControls = api.userTaskFieldControls ?? builtInTaskFieldControls;
  const [busy, setBusy] = useState<"publish" | "discard" | null>(null);
  const draft = useFormDraft(api, opened, autosave && !busy);
  const { definition, form, failure } = draft;
  const [unappliedSource, setUnappliedSource] = useState(false);
  const [actionError, setActionError] = useState<string | null>(null);
  const [view, setView] = useState("designer");
  const [rowIds, setRowIds] = useState(() => form.fields.map(createFieldRowId));
  const [selectedId, setSelectedId] = useState<string | null>(null);
  const rows = form.fields.map<FieldRow>((field, index) => ({ id: rowIds[index], field }));
  const selected = rows.find(row => row.id === selectedId);
  const errors = useMemo(() => validateTaskFields(form.fields, fieldControls), [form.fields, fieldControls]);
  const locked = !canEdit || busy !== null || unappliedSource;

  useStudioWorkspaceTitle(form.name || "Untitled form");
  const whenActive = useStudioWorkspaceWhenActive();
  const endProtection = useStudioUnsavedChanges({
    dirty: draft.dirty || unappliedSource, saving: draft.saving || busy !== null, dialogs: api.dialogs, subject: "form",
    save: autosave && !unappliedSource && !busy ? draft.save : undefined
  });
  // A message about a finished action is out of place once the user has left this tab.
  const visit = useRef(0);
  useEffect(() => {
    const current = visit;
    return () => { current.current++; };
  }, []);

  const changeRows = (next: FieldRow[]) => {
    setRowIds(next.map(row => row.id));
    draft.change({ fields: next.map(row => row.field) });
  };
  const insertField = (index: number, field: TaskField) => {
    const row = { id: createFieldRowId(), field };
    changeRows([...rows.slice(0, index), row, ...rows.slice(index)]);
    setSelectedId(row.id);
  };
  const removeField = (index: number) => {
    const next = rows.filter((_, other) => other !== index);
    changeRows(next);
    if (rows[index].id === selectedId) setSelectedId((next[index] ?? next.at(-1))?.id ?? null);
  };
  const applySource = ({ name, description, fields }: TaskForm) => {
    // A field keeps its row when its key is unchanged, or when only its key changed.
    const keys = new Set(fields.map(field => field.key));
    const rowIdOf = (field: TaskField, index: number) => rows.find(row => row.field.key === field.key)?.id
      ?? (rows[index] && !keys.has(rows[index].field.key) ? rows[index].id : createFieldRowId());
    setRowIds(fields.map(rowIdOf));
    draft.change({ name, description, fields });
  };

  const run = async (action: "publish" | "discard", failed: string, operation: (announce: (title: string, message?: string) => void) => Promise<void>) => {
    const started = visit.current;
    setBusy(action);
    setActionError(null);
    try {
      await operation((title, message) => { if (visit.current === started) api.notifications?.notify({ level: "success", title, message }); });
    } catch (cause) {
      // The page shows a conflict itself, with the way on.
      if (!isConflict(cause)) setActionError(`${failed} ${message(cause)}`);
    } finally {
      setBusy(null);
    }
  };
  const publish = () => run("publish", "The form could not be published.", async announce => {
    await draft.publish();
    announce("Form published", "New tasks use this version. Open tasks keep theirs.");
  });
  const discard = async () => {
    if (!await api.dialogs.confirm({ title: "Discard draft?", message: definition.latestPublished ? `You go back to version ${definition.latestPublished.form.version}. This cannot be undone.` : "This form was never published, so the whole form is removed. This cannot be undone.", confirmLabel: "Discard draft", tone: "danger" })) return;
    await run("discard", "The draft could not be discarded.", async announce => {
      const next = await draft.discard();
      announce("Draft discarded");
      if (next.latestPublished) { onReopen(next); return; }
      endProtection();
      whenActive(() => navigate(formsPath()));
    });
  };

  const workspace = useRef<StudioEditorWorkspaceHandle>(null);
  const selectField = (id: string, byKeyboard: boolean) => {
    setSelectedId(id);
    if (byKeyboard) workspace.current?.focusInspector(); else workspace.current?.revealInspector();
  };
  const openField = (id: string | null) => { setView("designer"); setSelectedId(id); workspace.current?.focusInspector(); };
  const issues: StudioEditorIssue[] = [
    ...(unappliedSource ? [{ id: "source", message: "The source has changes that are not applied. Apply or reset them.", onSelect: () => setView("source") }] : []),
    ...(form.name.trim() ? [] : [{ id: "name", message: "The form needs a name.", onSelect: () => openField(null) }]),
    ...rows.flatMap((row, index) => errors[index].map(error => ({
      id: `${row.id}:${error}`, message: `${row.field.label.trim() || `Field ${index + 1}`}: ${error}`, onSelect: () => openField(row.id)
    })))
  ];
  const save: StudioEditorSaveState | undefined = !canEdit || busy ? undefined
    : draft.saving || draft.saveSoon ? { state: "saving" }
    : failure?.conflict ? { state: "conflict", onReload }
    : failure ? { state: "failed", message: failure.message, onRetry: () => void draft.save() }
    : unappliedSource ? { state: "unsaved" }
    : draft.dirty ? { state: "unsaved", onSave: () => void draft.save() }
    : definition.draft ? { state: "saved", at: definition.draft.updatedAt } : undefined;
  const menu: OverflowMenuItem[] = [
    { id: "autosave", label: "Autosave", checked: autosave, value: autosave ? "On" : "Off", onSelect: () => onAutosaveChange(!autosave) },
    ...(definition.draft ? [{ id: "discard", label: "Discard draft", destructive: true, disabled: busy !== null, onSelect: () => void discard() }] : [])
  ];
  const live = definition.latestPublished?.form.version;
  const full = rows.length >= maximumFields;

  const canvas = <StudioEditorWorkspace ref={workspace} storageId="task-form" canvasLabel="Form canvas"
    palette={{ title: "Controls", content: <>
      <div className="user-task-designer__palette-items">{listAvailableTaskFieldControls(fieldControls).map(item => <StudioButton key={item.id} variant="ghost" disabled={locked || full} onClick={() => insertField(rows.length, {
        ...item.createField(form.fields) as TaskField, kind: item.legacyKind ?? item.valueKind, controlId: item.legacyKind ? undefined : item.id
      })}>{item.icon ?? <Plus aria-hidden="true" />}{item.label}</StudioButton>)}</div>
      <small>{rows.length} of {maximumFields} fields</small>
    </> }}
    inspector={{ title: selected ? "Field properties" : "Form properties", content: selected ? <>
      <StudioButton variant="ghost" size="sm" className="user-task-designer__back" onClick={() => openField(null)}><ArrowLeft size={16} aria-hidden="true" />Form properties</StudioButton>
      <FieldProperties key={selected.id} field={selected.field} fields={form.fields} errors={errors[rows.indexOf(selected)]} disabled={locked} fieldControls={fieldControls}
        onChange={field => changeRows(rows.map(row => row.id === selectedId ? { ...row, field } : row))} />
    </> : <FormProperties form={form} disabled={locked} onChange={draft.change} /> }}>
    {unappliedSource ? <StudioAlert><div className="studio-page-alert"><span>Apply or reset the changes in the source to edit here.</span><StudioButton onClick={() => setView("source")}>Open source</StudioButton></div></StudioAlert> : null}
    <div className="user-task-designer__canvas-scroll">
      <FormCanvas rows={rows} selectedId={selected?.id} disabled={locked} fieldControls={fieldControls} onSelect={selectField}
        onMove={(from, to) => { changeRows(arrayMove(rows, from, to)); setSelectedId(rows[from].id); }} onDuplicate={index => insertField(index + 1, duplicateTaskField(rows[index].field, form.fields))} onRemove={removeField} />
    </div>
  </StudioEditorWorkspace>;

  return <StudioEditorPage title={form.name || "Untitled form"} subject="form"
    breadcrumbs={<StudioShellBreadcrumbs items={[{ label: "Task forms", onClick: () => navigate(formsPath()) }]} current={form.name || "Untitled form"} />}
    status={definition.draft || !live ? <StatusChip>Draft</StatusChip> : <StatusChip tone="success">Published</StatusChip>}
    live={live ? `Version ${live} is live` : "Not published yet"} save={save} menu={canEdit ? menu : undefined}
    primaryAction={canEdit ? { label: "Publish", busyLabel: "Publishing…", busy: busy === "publish", disabledReason: live && !definition.draft && !draft.dirty && !unappliedSource ? "There are no changes to publish." : undefined, onAction: () => void publish() } : undefined}
    notice={actionError ? <StudioAlert tone="danger" dismiss={{ label: "Dismiss error", onDismiss: () => setActionError(null) }}>{actionError}</StudioAlert> : null}
    issues={issues} activeView={view} onSelectView={setView} views={[
      { id: "designer", label: "Designer", content: canvas },
      { id: "source", label: "Source", content: <FormSourceEditor form={form} disabled={!canEdit || busy !== null} fieldControls={fieldControls} onApply={applySource} onUnappliedChange={setUnappliedSource} /> },
      { id: "preview", label: "Preview", content: <FormPreview key={JSON.stringify(form.fields)} fields={form.fields} fieldControls={fieldControls} /> },
      { id: "versions", label: "Versions", content: <div className="user-task-designer__versions"><FormVersions api={api} id={form.id} latestVersion={live} /></div> }
    ]} />;
}

/** What recipients see. The values that the user tries here go nowhere. */
function FormPreview({ fields, fieldControls }: { fields: TaskField[]; fieldControls: Parameters<typeof listAvailableTaskFieldControls>[0] }) {
  const [values, setValues] = useState<Record<string, unknown>>({});
  return <div className="user-task-designer__canvas-scroll">
    {fields.length ? <div className="user-task-designer__form-surface" role="region" aria-label="Recipient preview"><ContributedTaskForm form={{ fields }} value={values} onChange={setValues} readOnly={false} errors={{}} controls={fieldControls} /></div>
      : <div className="user-task-designer__empty"><p>Add a field to preview the form recipients will see.</p></div>}
  </div>;
}
