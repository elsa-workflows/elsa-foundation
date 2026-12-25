import "../activity-properties/collectionDefaults.css";
import { useEffect, useId, useMemo, useRef, useState, type ReactNode } from "react";
import { Plus, Trash2 } from "lucide-react";
import { StudioButton, StudioField } from "@elsa-workflows/studio-ui";
import type { StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import { listVariableTypeDescriptors } from "../expressions/expressionsApi";
import { getActivityAuthoringCapabilities } from "../activity-definitions/activityDesignApi";
import { memoryOnlyNote, storageDriverLabel } from "../activity-definitions/contract/activityContractAuthoring";
import { isJsonTypeName } from "../workflow-model/jsonType";
import type { ActivityAuthoringCapabilities } from "../activity-definitions/activityDefinitionTypes";
import { ActivationStrategySection } from "./ActivationStrategySection";
import { IncidentStrategySection } from "./IncidentStrategySection";
import { PersistenceModeSection } from "./PersistenceModeSection";
import { ValueRecordingSection } from "./ValueRecordingSection";
import {
  argumentNameKeys,
  createInput,
  createOutput,
  createVariable,
  descriptorAlias,
  friendlyTypeLabel,
  generateUniqueName,
  isPlainRecord,
  literalDefault,
  parseWorkflowInputDefault,
  readArgumentType,
  readStringField,
  readVariableDefault,
  readWorkflowInputDefault,
  referenceKeyKeys,
  storageDriverKeys,
  updateActivationStrategy,
  updateInput,
  updateIncidentStrategyReference,
  updateOutput,
  updatePersistenceMode,
  updateValueRecording,
  updateVariable,
  variableDefaultFromEditor,
  variableNameKeys
} from "../workflow-model/workflowProperties";
import { collectionKinds } from "../workflow-model/workflowTypes";
import { VariableRenameContext, useVariableRenameScope } from "../variables/variableRenameContext";
import { workflowVariableScopeId } from "../variables/variableRename";
import type {
  CollectionKind,
  VariableDefinition,
  VariableTypeDescriptor,
  WorkflowDefinitionDetails,
  WorkflowDefinitionState,
  WorkflowDraft,
  WorkflowInput,
  WorkflowOutput
} from "../workflow-model/workflowTypes";

type StateProducer = (state: WorkflowDefinitionState) => WorkflowDefinitionState;

interface PickerOption {
  value: string;
  label: string;
  group?: string;
}

type StorageOptions = PickerOption[] | ((alias: string) => PickerOption[]) | null;
type StorageOptionsStatus = "loading" | "ready" | "unavailable";

function storageChoices(options: StorageOptions, alias: string) {
  return typeof options === "function" ? options(alias) : options;
}

interface DescriptorOptions {
  typeOptions: PickerOption[] | null;
  storageOptions: StorageOptions;
  storageOptionsStatus: StorageOptionsStatus;
  editorForAlias: EditorForAlias;
}

// Type editors come from Expressions; activated, type-compatible storage comes from authoring capabilities.
export function useDescriptorOptions(context: StudioEndpointContext): DescriptorOptions {
  const [variableTypes, setVariableTypes] = useState<VariableTypeDescriptor[] | null>(null);
  const [storage, setStorage] = useState<{ context: StudioEndpointContext; status: StorageOptionsStatus; capabilities?: ActivityAuthoringCapabilities }>();

  useEffect(() => {
    let cancelled = false;
    listVariableTypeDescriptors(context).then(
      descriptors => { if (!cancelled) setVariableTypes(descriptors); },
      () => { if (!cancelled) setVariableTypes([]); }
    );
    return () => { cancelled = true; };
  }, [context]);

  useEffect(() => {
    let cancelled = false;
    setStorage({ context, status: "loading" });
    void Promise.resolve().then(() => getActivityAuthoringCapabilities(context)).then(
      capabilities => { if (!cancelled) setStorage({ context, status: "ready", capabilities }); },
      () => { if (!cancelled) setStorage({ context, status: "unavailable" }); }
    );
    return () => { cancelled = true; };
  }, [context]);

  const storageOptions = useMemo(() => {
    const capabilities = storage?.context === context ? storage.capabilities : undefined;
    const activated = new Set(capabilities?.storageDriverKeys ?? []);
    const byAlias = new Map((capabilities?.types ?? []).map(type => [type.alias,
      type.supportsDurability ? [...new Set(type.compatibleStorageDriverKeys.filter(key => activated.has(key)))].sort().map(key => ({ value: key, label: storageDriverLabel(key) })) : []
    ]));
    return (alias: string) => byAlias.get(alias) ?? [];
  }, [context, storage]);

  const typeOptions = useMemo<PickerOption[] | null>(
    () => variableTypes && variableTypes.length > 0
      ? variableTypes.map(descriptor => {
          const alias = descriptorAlias(descriptor);
          return {
            value: alias,
            label: friendlyTypeLabel(descriptor.displayName, alias),
            group: descriptor.category?.trim() || "Other"
          };
        })
      : null,
    [variableTypes]
  );
  // Resolves a selected alias to its default-value editor hint (text/number/checkbox/date/none) in O(1)
  // via a prebuilt map, so per-row lookups don't rescan the descriptor list on every render.
  const editorForAlias = useMemo<EditorForAlias>(() => {
    // A default entered before its type is known would be stored as text.
    if (!variableTypes) return () => "none";
    const editors = new Map<string, string>();
    for (const descriptor of variableTypes) {
      const alias = descriptorAlias(descriptor);
      const editor = descriptor.defaultEditor?.trim();
      if (alias) editors.set(alias, editor && editor.length > 0 ? editor : "text");
    }
    return alias => editors.get(alias) ?? "text";
  }, [variableTypes]);

  // `null` is the PickerOrText contract for a free-text field, not a pending descriptor request.
  return { typeOptions, storageOptions, storageOptionsStatus: storage?.context === context ? storage.status : "loading", editorForAlias };
}

export type EditorForAlias = (alias: string) => string;

// Mirrors the designer's "prefer String" default when adding a new entry; falls back to the
// first available type, then to the module-level default when no descriptors loaded.
function pickDefaultType(options: PickerOption[] | null): string | undefined {
  if (!options || options.length === 0) return undefined;
  const stringLike = options.find(option => /(^|\.)String$/i.test(option.value) || option.label.toLowerCase() === "string");
  return (stringLike ?? options[0]).value;
}

// Shared add/update/remove wiring for the three collection editors. Only the row markup and the
// create/patch factories differ between Variables/Inputs/Outputs, so the control logic lives here.
function buildCollectionOps<T extends Record<string, unknown>>(
  items: Record<string, unknown>[],
  onChange: (next: unknown[]) => void,
  config: {
    namePrefix: string;
    nameKeys: string[];
    create: (name: string) => T;
    patch: (existing: T, patch: Partial<T>) => T;
  }
) {
  return {
    add: () => {
      const name = generateUniqueName(config.namePrefix, items.map(item => readStringField(item, config.nameKeys)));
      onChange([...items, config.create(name)]);
    },
    update: (index: number, patch: Partial<T>) =>
      onChange(items.map((item, current) => (current === index ? config.patch(item as T, patch) : item))),
    remove: (index: number) => onChange(items.filter((_, current) => current !== index))
  };
}

function PickerCell({ value, options, placeholder, allowEmpty, ariaLabel, describedBy, disabled, onChange }: {
  value: string;
  options: PickerOption[] | null;
  placeholder?: string;
  allowEmpty?: boolean;
  ariaLabel: string;
  describedBy?: string;
  disabled?: boolean;
  onChange(value: string): void;
}) {
  // No descriptors available → free-text fallback so the field stays editable.
  if (!options) {
    return (
      <StudioField label={ariaLabel}><input
        aria-label={ariaLabel}
        aria-describedby={describedBy}
        type="text"
        disabled={disabled}
        value={value}
        placeholder={placeholder}
        onChange={event => onChange(event.target.value)}
      /></StudioField>
    );
  }

  // Surface a value the descriptor list doesn't know about so edits don't silently drop it.
  const hasValue = value === "" || options.some(option => option.value === value);
  const groups = Array.from(new Set(options.map(option => option.group).filter((group): group is string => !!group)));
  const grouped = groups.length > 0;

  return (
    <StudioField label={ariaLabel}><select aria-label={ariaLabel} aria-describedby={describedBy} value={value} disabled={disabled} onChange={event => onChange(event.target.value)}>
      {allowEmpty ? <option value="">{placeholder ?? "—"}</option> : null}
      {/* An alias the descriptor list doesn't know about is preserved but shown as an unresolved, disabled option. */}
      {!hasValue ? <option value={value} disabled>{value} (unresolved)</option> : null}
      {grouped
        ? groups.map(group => (
            <optgroup key={group} label={group}>
              {options.filter(option => option.group === group).map(option => (
                <option key={option.value} value={option.value}>{option.label}</option>
              ))}
            </optgroup>
          ))
        : options.map(option => <option key={option.value} value={option.value}>{option.label}</option>)}
    </select></StudioField>
  );
}

const collectionKindLabels: Record<CollectionKind, string> = {
  Single: "Single",
  Array: "Array",
  List: "List",
  HashSet: "Hash set"
};

function CollectionKindCell({ value, ariaLabel, onChange }: {
  value: CollectionKind;
  ariaLabel: string;
  onChange(kind: CollectionKind): void;
}) {
  return (
    <StudioField label={ariaLabel}><select aria-label={ariaLabel} value={value} onChange={event => onChange(event.target.value as CollectionKind)}>
      {collectionKinds.map(kind => <option key={kind} value={kind}>{collectionKindLabels[kind]}</option>)}
    </select></StudioField>
  );
}

// True when `value` is empty or already fits the specialized editor's expected format. A stored default
// that doesn't fit (e.g. an ISO datetime for a `date` input, or a non-boolean string for `checkbox`)
// must NOT be forced into the typed control — the browser would render it blank and silently clobber it
// on interaction — so we fall back to a plain text field that shows and round-trips the raw value.
function fitsEditor(editor: string, value: string): boolean {
  if (value === "") return true;
  if (editor === "checkbox") return value === "true" || value === "false" || value === "True" || value === "False";
  if (editor === "number") return Number.isFinite(Number(value.trim())) && value.trim() !== "";
  if (editor === "date") {
    const date = new Date(value);
    return /^\d{4}-\d{2}-\d{2}$/.test(value) && date.getUTCFullYear() > 0 && date.toISOString().slice(0, 10) === value;
  }
  return true;
}

// Type-aware default-value editor. The `editor` hint comes from the selected type's descriptor
// (checkbox for bool, number, date, else text). Unknown hints fall back to text; `none` renders a
// disabled field so a non-editable type's stored default is preserved but not edited. A stored value
// that doesn't fit the specialized control degrades to text so it stays visible and isn't clobbered.
function DefaultValueCell({ value, editor, ariaLabel, fieldLabel = ariaLabel, invalid, describedBy, onChange }: {
  value: string;
  editor: string;
  ariaLabel: string;
  fieldLabel?: string;
  invalid?: boolean;
  describedBy?: string;
  onChange(value: string): void;
}) {
  if (editor === "json") {
    let error: string | null = null;
    if (invalid === undefined && value.trim()) {
      try { JSON.parse(value); } catch { error = "Enter a valid JSON value."; }
    }
    return (
      <StudioField label={fieldLabel} error={error ?? undefined} errorRole="alert">
        <textarea aria-label={ariaLabel} value={value} rows={3} placeholder="(empty)"
          aria-invalid={Boolean(error || invalid) || undefined} aria-describedby={describedBy} onChange={event => onChange(event.target.value)} />
      </StudioField>
    );
  }
  const specialized = fitsEditor(editor, value);
  if (specialized && editor === "checkbox") {
    return (
      <input
        type="checkbox"
        aria-label={ariaLabel}
        aria-invalid={invalid || undefined} aria-describedby={describedBy}
        checked={value === "true" || value === "True"}
        onChange={event => onChange(event.target.checked ? "true" : "false")}
      />
    );
  }
  if (specialized && (editor === "number" || editor === "date")) {
    return (
      <StudioField label={fieldLabel}>
        <input
          type={editor}
          aria-label={ariaLabel}
          aria-invalid={invalid || undefined} aria-describedby={describedBy}
          value={value}
          placeholder="(empty)"
          onChange={event => onChange(event.target.value)}
        />
      </StudioField>
    );
  }
  return (
    <StudioField label={fieldLabel}>
      <input
        type="text"
        aria-label={ariaLabel}
        aria-invalid={invalid || undefined} aria-describedby={describedBy}
        value={value}
        placeholder="(empty)"
        disabled={editor === "none"}
        onChange={event => onChange(event.target.value)}
      />
    </StudioField>
  );
}

interface CollectionDefaultItem { id: number; token: string; text?: string; rawEditing?: boolean }

function CollectionDefaultValueCell({ value, editor, alias, ariaLabel, onChange }: {
  value: string;
  editor: string;
  alias: string;
  ariaLabel: string;
  onChange(value: string): void;
}) {
  const errorId = useId();
  const nextId = useRef(0);
  const container = useRef<HTMLDivElement>(null);
  const focusAfter = useRef<number | "add" | null>(null);
  const parsed = useMemo<CollectionDefaultItem[] | null>(() => {
    const tokens = collectionDefaultTokens(value);
    return tokens?.map(token => ({ id: ++nextId.current, token })) ?? null;
  }, [value]);
  // Keep an item's incomplete JSON draft in its own field while the parent retains the authored text.
  const [edited, setEdited] = useState<{ value: string; editor: string; alias: string; rows: CollectionDefaultItem[] } | null>(null);
  const rows = edited?.value === value && edited.editor === editor && edited.alias === alias ? edited.rows : parsed;
  useEffect(() => {
    if (focusAfter.current === null) return;
    const target = focusAfter.current === "add"
      ? container.current?.querySelector<HTMLButtonElement>(".wf-collection-add")
      : container.current?.querySelector<HTMLInputElement | HTMLTextAreaElement>(`[data-default-item-id='${focusAfter.current}'] input, [data-default-item-id='${focusAfter.current}'] textarea`);
    focusAfter.current = null;
    target?.focus();
  }, [rows]);

  if (rows === null) {
    return <div>
      <textarea aria-label={ariaLabel} value={value} rows={3} aria-invalid="true"
        onChange={event => onChange(event.target.value)} />
      <span role="alert">Enter a JSON array. Comma-separated text is not a collection.</span>
    </div>;
  }
  const change = (next: CollectionDefaultItem[]) => {
    // A blank token or an unquoted comma belongs to one incomplete item. Keep its text visible
    // and mark the stored array invalid so it cannot publish as a shorter or longer collection.
    const incomplete = next.some(row => !isJsonToken(row.token));
    const text = `[${next.map(row => row.token).join(",")}${incomplete ? "," : ""}]`;
    setEdited({ value: text, editor, alias, rows: next });
    onChange(text);
  };
  const add = () => {
    const row = { id: ++nextId.current, token: editor === "number" ? "0" : editor === "checkbox" ? "false" : editor === "json" ? "null" : '""',
      text: editor === "date" ? "" : undefined };
    focusAfter.current = row.id;
    change([...rows, row]);
  };
  const remove = (index: number) => {
    focusAfter.current = rows[index + 1]?.id ?? rows[index - 1]?.id ?? "add";
    change(rows.filter((_, position) => position !== index));
  };
  return <div ref={container} className="wf-collection-editor" role="group" aria-label={ariaLabel}>
    {rows.length === 0 ? <p className="wf-collection-empty">No items yet.</p> : <ul className="wf-collection-items">
      {rows.map((row, index) => {
        const error = collectionItemError(row.token, editor, alias);
        // A loaded token must fit its control before decoding it. In particular, "true" is not true.
        // Keep a raw correction in its textarea until blur, and an incomplete typed edit in its input.
        const raw = row.rawEditing || (row.text === undefined && collectionItemNeedsRaw(row.token, editor, error));
        const description = error ? `${errorId}-${row.id}` : undefined;
        const fieldLabel = `Item ${index + 1}`;
        return <li key={row.id} className="wf-collection-item" data-default-item-id={row.id}>
          <div className="wf-collection-item-editor">
            {raw ? <textarea aria-label={`${ariaLabel} item ${index + 1}`} value={row.token} rows={2}
              aria-invalid={error ? true : undefined} aria-describedby={description} disabled={editor === "none"}
              onChange={event => change(rows.map(current => current.id === row.id
                ? { ...current, token: event.target.value, rawEditing: true } : current))}
              onBlur={() => {
                if (!error) setEdited({ value, editor, alias, rows: rows.map(current => current.id === row.id
                  ? { ...current, rawEditing: false } : current) });
              }} /> : <DefaultValueCell value={row.text ?? collectionItemText(row.token, editor)} editor={editor === "date" && requiresDateTimeOffset(alias) ? "text" : editor}
              ariaLabel={`${ariaLabel} item ${index + 1}`} fieldLabel={fieldLabel}
              invalid={!!error} describedBy={description}
              onChange={text => change(rows.map(current => current.id === row.id
                ? { ...current, token: collectionItemToken(text, editor), text } : current))} />}
            {error ? <span id={description} role="alert">{error} Stored JSON: <code>{row.token}</code></span> : null}
          </div>
          <button type="button" className="wf-collection-item-button danger" disabled={editor === "none"}
            aria-label={`Remove ${ariaLabel} item ${index + 1}`} onClick={() => remove(index)}>
            <Trash2 size={13} aria-hidden="true" />
          </button>
        </li>;
      })}
    </ul>}
    <button type="button" className="wf-collection-add" aria-label={`Add ${ariaLabel} item`}
      disabled={editor === "none"} onClick={add}><Plus size={13} aria-hidden="true" /> Add item</button>
  </div>;
}

function isJsonToken(token: string): boolean {
  try { JSON.parse(token); return true; } catch { return false; }
}

function requiresDateTimeOffset(alias: string): boolean {
  const name = alias.split(".").at(-1)?.toLowerCase();
  return name === "datetime" || name === "datetimeoffset";
}

function isIsoTimestamp(value: string): boolean {
  const dateTimeWithOffset = /^\d{4}-\d{2}-\d{2}T(?:[01]\d|2[0-3]):[0-5]\d(?::[0-5]\d(?:\.\d{1,16})?)?(?:Z|[+-](?:(?:0\d|1[0-3]):[0-5]\d|14:00))$/;
  return dateTimeWithOffset.test(value) && fitsEditor("date", value.slice(0, 10));
}

function collectionItemError(token: string, editor: string, alias: string): string | null {
  let value: unknown;
  try { value = JSON.parse(token); } catch { return "Enter one valid JSON value."; }
  if (editor === "checkbox" && typeof value !== "boolean") return "Enter a JSON boolean (true or false).";
  if (editor === "number" && typeof value !== "number") return "Enter a JSON number.";
  // Null handling and custom type conversion remain the publisher's responsibility.
  if ((alias === "String" || editor === "date") && value !== null && typeof value !== "string") return "Enter a JSON string.";
  if (editor === "date" && typeof value === "string") {
    if (requiresDateTimeOffset(alias)) {
      if (!isIsoTimestamp(value))
        return "Enter an ISO 8601 date and time with a UTC offset, for example 2024-02-29T12:00:00Z.";
    } else if ((value === "" || !fitsEditor(editor, value)) && !isIsoTimestamp(value)) {
      return "Enter a valid calendar date (YYYY-MM-DD).";
    }
  }
  return null;
}

function collectionItemNeedsRaw(token: string, editor: string, error: string | null): boolean {
  if (error) return true;
  if (editor === "json" || editor === "number" || editor === "checkbox") return false;
  try { return typeof JSON.parse(token) !== "string"; } catch { return true; }
}

// Validate once, then retain each top-level token's source. JSON.parse is never used to save numbers.
function collectionDefaultTokens(value: string): string[] | null {
  if (value === "") return [];
  const source = value.trim();
  try { if (!Array.isArray(JSON.parse(source))) return null; } catch { return null; }
  const items: string[] = [];
  let start = 1, depth = 0, quoted = false, escaped = false;
  for (let index = 1; index < source.length - 1; index += 1) {
    const character = source[index];
    if (quoted) {
      if (escaped) escaped = false;
      else if (character === "\\") escaped = true;
      else if (character === '"') quoted = false;
    } else if (character === '"') quoted = true;
    else if (character === "[" || character === "{") depth += 1;
    else if (character === "]" || character === "}") depth -= 1;
    else if (character === "," && depth === 0) { items.push(source.slice(start, index).trim()); start = index + 1; }
  }
  const last = source.slice(start, -1).trim();
  if (last) items.push(last);
  return items;
}

function collectionItemText(token: string, editor: string): string {
  if (editor === "json") return token;
  try {
    const value: unknown = JSON.parse(token);
    return typeof value === "string" ? value : token;
  } catch { return token; }
}

function collectionItemToken(text: string, editor: string): string {
  if (editor === "json" || editor === "checkbox") return text;
  if (editor === "number" && /^-?(?:0|[1-9]\d*)(?:\.\d+)?(?:[eE][+-]?\d+)?$/.test(text.trim())) return text.trim();
  return JSON.stringify(text);
}

function WorkflowInputDefaultCell({ input, editor, onChange }: {
  input: WorkflowInput;
  editor: string;
  onChange(enabled: boolean, value?: unknown): void;
}) {
  const enabledFromInput = Object.prototype.hasOwnProperty.call(input, "defaultValue") && input.defaultValue !== undefined;
  const [enabled, setEnabled] = useState(enabledFromInput);
  // Collection defaults keep their raw text until #3191 settles how they are edited.
  const readEditor = input.type.collectionKind === "Single" ? editor : undefined;
  const [draft, setDraft] = useState(() => readWorkflowInputDefault(input.defaultValue, readEditor));
  const unsupportedSyntax = Boolean(input.defaultSyntax && input.defaultSyntax !== "Literal");
  const [error, setError] = useState(() => defaultInputError(input, editor, enabledFromInput));

  useEffect(() => {
    setEnabled(enabledFromInput);
    // Keep the author's text, with its spacing and line breaks, while it still parses to the stored default.
    setDraft(current => {
      const kept = parseWorkflowInputDefault(input, current, editor);
      return !kept.error && JSON.stringify(kept.value) === JSON.stringify(input.defaultValue)
        ? current
        : readWorkflowInputDefault(input.defaultValue, readEditor);
    });
    setError(defaultInputError(input, editor, enabledFromInput));
  }, [enabledFromInput, editor, readEditor, input]);

  const commit = (nextDraft: string) => {
    setDraft(nextDraft);
    const parsed = parseWorkflowInputDefault(input, nextDraft, editor);
    setError(parsed.error);
    if (!parsed.error && Object.prototype.hasOwnProperty.call(parsed, "value")) onChange(true, parsed.value);
  };

  const toggle = (checked: boolean) => {
    setEnabled(checked);
    setError(undefined);
    if (!checked) {
      setDraft("");
      onChange(false);
      return;
    }
    const initial = initialWorkflowInputDefault(input, editor);
    setDraft(initial);
    const parsed = parseWorkflowInputDefault(input, initial, editor);
    setError(parsed.error);
    if (!parsed.error && Object.prototype.hasOwnProperty.call(parsed, "value")) onChange(true, parsed.value);
  };

  const valueDisabled = editor === "none" || unsupportedSyntax;
  const specialized = fitsEditor(editor, draft);
  const valueEditor = specialized ? editor : "text";
  return (
    <div className="wf-input-default-editor">
      <input
        type="checkbox"
        aria-label={`Default for ${input.displayName || input.name}`}
        checked={enabled}
        disabled={!enabled && editor === "none"}
        onChange={event => toggle(event.currentTarget.checked)}
      />
      {enabled ? (
        valueEditor === "json" ? (
          <StudioField label="Input default value" error={error} errorRole="alert">
            <textarea
              aria-label="Input default value"
              value={draft}
              rows={3}
              disabled={valueDisabled}
              aria-invalid={error ? true : undefined}
              onChange={event => commit(event.currentTarget.value)}
            />
          </StudioField>
        ) : valueEditor === "checkbox" ? (
          <>
            <input
              type="checkbox"
              aria-label="Input default value"
              checked={draft === "true"}
              disabled={valueDisabled}
              aria-invalid={error ? true : undefined}
              onChange={event => commit(event.currentTarget.checked ? "true" : "false")}
            />
            {error ? <span role="alert">{error}</span> : null}
          </>
        ) : valueEditor === "number" || valueEditor === "date" ? (
          <StudioField label="Input default value" error={error} errorRole="alert">
            <input
              type={valueEditor}
              aria-label="Input default value"
              value={draft}
              disabled={valueDisabled}
              aria-invalid={error ? true : undefined}
              onChange={event => commit(event.currentTarget.value)}
            />
          </StudioField>
        ) : (
          <StudioField label="Input default value" error={error} errorRole="alert">
            <input
              type="text"
              aria-label="Input default value"
              value={draft}
              disabled={valueDisabled}
              aria-invalid={error ? true : undefined}
              onChange={event => commit(event.currentTarget.value)}
            />
          </StudioField>
        )
      ) : null}
    </div>
  );
}

function initialWorkflowInputDefault(input: WorkflowInput, editor: string): string {
  if (editor === "checkbox") return "false";
  if (editor === "number") return "0";
  if (editor === "json" && input.type.collectionKind !== "Single") return "[]";
  if (editor === "json") return "{}";
  return "";
}

function defaultInputError(input: WorkflowInput, editor: string, enabled: boolean): string | undefined {
  if (!enabled) return undefined;
  if (input.defaultSyntax && input.defaultSyntax !== "Literal") return "Literal defaults only.";
  return parseWorkflowInputDefault(input, readWorkflowInputDefault(input.defaultValue, input.type.collectionKind === "Single" ? editor : undefined), editor).error;
}

export function WorkflowPropertySection({ title, headingLevel = 3, description, addLabel, addDisabled, emptyLabel, headers, isEmpty, keepMountedChildren, onAdd, children, afterTable, className }: {
  title: string;
  headingLevel?: 2 | 3;
  description?: ReactNode;
  addLabel: string;
  addDisabled?: boolean;
  emptyLabel: string;
  headers: string[];
  isEmpty: boolean;
  keepMountedChildren?: boolean;
  onAdd(): void;
  children: ReactNode;
  afterTable?: ReactNode;
  className?: string;
}) {
  const Heading = headingLevel === 2 ? "h2" : "h3";
  return (
    <section className={`wf-properties-section${className ? ` ${className}` : ""}`}>
      <div className="wf-properties-section-head">
        <div><Heading>{title}</Heading>{description ? <p className="wf-muted">{description}</p> : null}</div>
        <StudioButton variant="default" size="md" className="wf-properties-add" onClick={onAdd} disabled={addDisabled}><Plus size={14} aria-hidden="true" />{addLabel}</StudioButton>
      </div>
      {isEmpty && !keepMountedChildren ? (
        <p className="wf-muted">{emptyLabel}</p>
      ) : (
        <table className="wf-properties-table">
          <thead>
            <tr>
              {headers.map(header => <th key={header}>{header}</th>)}
              <th scope="col"><span className="wf-toolbar-sr-only">Actions</span></th>
            </tr>
          </thead>
          <tbody>
            {isEmpty ? <tr className="wf-properties-empty-row"><td colSpan={headers.length + 1}><p className="wf-muted">{emptyLabel}</p></td></tr> : null}
            {children}
          </tbody>
        </table>
      )}
      {afterTable}
    </section>
  );
}

export function WorkflowPropertyRemoveCell({ label, disabled, onRemove }: { label: string; disabled?: boolean; onRemove(): void }) {
  return (
    <td>
      <button type="button" className="wf-properties-remove" aria-label={label} title={label} onClick={onRemove} disabled={disabled}>
        <Trash2 size={14} />
      </button>
    </td>
  );
}

const EditorSection = WorkflowPropertySection;
const RemoveCell = WorkflowPropertyRemoveCell;

function CheckboxCell({ checked, ariaLabel, title, onChange }: {
  checked: boolean;
  ariaLabel: string;
  title?: string;
  onChange(value: boolean): void;
}) {
  return (
    <input type="checkbox" aria-label={ariaLabel} title={title} checked={checked} onChange={event => onChange(event.target.checked)} />
  );
}

// Variables store defaults as ArgumentValue; workflow inputs store typed JSON literals. Outputs have
// no default, and inputs alone carry the `isRequired` and `isSensitive` flags.
interface ArgumentColumns {
  default: boolean;
  workflowInputDefault?: boolean;
  inputFlags?: boolean;
}

// One row editor for all three collections. They share Name / Type / Collection-kind / Storage;
// Variables and Inputs add a type-aware Default; Outputs are minimal (produced, not consumed).
function ArgumentsEditor({
  items, typeOptions, storageOptions, storageOptionsStatus, editorForAlias,
  namePrefix, nameKeys, title, addLabel, emptyLabel,
  create, patch, columns, warnings, onNameCommitted, onChange
}: {
  items: Record<string, unknown>[];
  typeOptions: PickerOption[] | null;
  storageOptions: StorageOptions;
  storageOptionsStatus?: StorageOptionsStatus;
  editorForAlias: EditorForAlias;
  namePrefix: string;
  nameKeys: string[];
  title: string;
  addLabel: string;
  emptyLabel: string;
  create(name: string, alias?: string): Record<string, unknown>;
  patch(existing: Record<string, unknown>, patch: Record<string, unknown>): Record<string, unknown>;
  columns: ArgumentColumns;
  warnings?: Map<string, string>;
  /** Called once a row's name edit is committed (on blur) with the name it had when editing began. */
  onNameCommitted?(referenceKey: string, oldName: string, newName: string): void;
  onChange(next: unknown[]): void;
}) {
  const storageNoteIds = useId();
  // The name each row had when its name field took focus: a rename is reported once, when the edit ends — on blur, or
  // when the editor unmounts while a name field still has focus (a view switch), so no rename goes unreported.
  const namesAtFocus = useRef(new Map<number, string>());
  const latestRows = useRef({ items, nameKeys, onNameCommitted });
  latestRows.current = { items, nameKeys, onNameCommitted };
  useEffect(() => () => {
    const { items: rows, nameKeys: keys, onNameCommitted: report } = latestRows.current;
    for (const [index, before] of namesAtFocus.current) {
      const row = rows[index];
      const after = row ? readStringField(row, keys) : "";
      const key = row ? readStringField(row, referenceKeyKeys) : "";
      if (report && key && before && after.trim() && before !== after) report(key, before, after);
    }
    namesAtFocus.current.clear();
  }, []);
  const { add, update, remove } = buildCollectionOps<Record<string, unknown>>(items, onChange, {
    namePrefix,
    nameKeys,
    create: name => create(name, pickDefaultType(typeOptions)),
    patch
  });

  const headers = ["Name", "Type", "Collection", ...(columns.default ? ["Default"] : []), "Storage", ...(columns.inputFlags ? ["Required", "Sensitive"] : [])];
  const noun = namePrefix.toLowerCase();

  return (
    <EditorSection
      className="wf-arguments-section"
      title={title}
      addLabel={addLabel}
      emptyLabel={emptyLabel}
      headers={headers}
      isEmpty={items.length === 0}
      onAdd={add}
    >
      {items.map((item, index) => {
        const name = readStringField(item, nameKeys);
        const argType = readArgumentType(item);
        const rowStorageOptions = storageChoices(storageOptions, argType.alias);
        const referenceKey = readStringField(item, referenceKeyKeys);
        const warning = referenceKey ? warnings?.get(referenceKey) : undefined;
        const typeEditor = isJsonTypeName(argType.alias) && argType.collectionKind !== "Single"
          ? "json"
          : editorForAlias(argType.alias);
        const isCollection = argType.collectionKind !== "Single";
        const storageDriver = readStringField(item, storageDriverKeys);
        const storageNote = memoryOnlyNote(storageDriver, columns.default ? "input" : "output");
        const storageNoteId = `${storageNoteIds}-${index}`;
        const editor = columns.workflowInputDefault && isCollection ? "json" : typeEditor;
        return (
          <tr key={index} data-variable-index={columns.default && !columns.workflowInputDefault ? index : undefined}>
            <td data-label="Name">
              <StudioField label={`${namePrefix} name`}>
                <input
                type="text"
                aria-label={`${namePrefix} name`}
                value={name}
                onFocus={() => namesAtFocus.current.set(index, name)}
                onBlur={() => {
                  const before = namesAtFocus.current.get(index);
                  namesAtFocus.current.delete(index);
                  if (onNameCommitted && referenceKey && before && name.trim() && before !== name) onNameCommitted(referenceKey, before, name);
                }}
                onChange={event => update(index, { name: event.target.value })}
              />
              </StudioField>
              {warning ? <span className="wf-properties-warning" role="note" title={warning}>{warning}</span> : null}
            </td>
            <td data-label="Type">
              <PickerCell
                ariaLabel={`${namePrefix} type`}
                value={argType.alias}
                options={typeOptions}
                placeholder="Type"
                onChange={value => update(index, { type: { alias: value, collectionKind: argType.collectionKind } })}
              />
            </td>
            <td data-label="Collection">
              <CollectionKindCell
                ariaLabel={`${namePrefix} collection kind`}
                value={argType.collectionKind}
                onChange={kind => update(index, { type: { alias: argType.alias, collectionKind: kind } })}
              />
            </td>
            {columns.default ? (
              <td
                className={isCollection && !columns.workflowInputDefault ? "wf-properties-collection-default" : undefined}
                data-label="Default"
                data-variable-default={!columns.workflowInputDefault || undefined}
                data-workflow-input-default={columns.workflowInputDefault || undefined}
              >
                {columns.workflowInputDefault ? (
                  <WorkflowInputDefaultCell
                    input={item as unknown as WorkflowInput}
                    editor={editor}
                    onChange={(enabled, value) => update(index, enabled
                      ? { defaultValue: value, defaultSyntax: "Literal" }
                      : { defaultValue: undefined, defaultSyntax: undefined })}
                  />
                ) : isCollection ? (
                  <CollectionDefaultValueCell
                    ariaLabel={`${namePrefix} default value`}
                    value={readVariableDefault((item as VariableDefinition).default)}
                    editor={editor}
                    alias={argType.alias}
                    onChange={value => update(index, { default: literalDefault(value) })}
                  />
                ) : (
                  <DefaultValueCell
                    ariaLabel={`${namePrefix} default value`}
                    value={readVariableDefault((item as VariableDefinition).default, editor)}
                    editor={editor}
                    onChange={value => update(index, { default: variableDefaultFromEditor(value, editor) })}
                  />
                )}
              </td>
            ) : null}
            <td data-label="Storage">
              <PickerCell
                ariaLabel={`${namePrefix} storage driver`}
                describedBy={storageNote ? storageNoteId : undefined}
                value={storageDriver}
                options={rowStorageOptions}
                placeholder={storageOptionsStatus === "loading" ? "Loading storage…" : storageOptionsStatus === "unavailable" ? "Storage unavailable" : rowStorageOptions?.length === 0 ? "No compatible storage" : "Default"}
                disabled={storageOptionsStatus === "loading" || storageOptionsStatus === "unavailable" || rowStorageOptions?.length === 0}
                allowEmpty
                onChange={value => update(index, { storageDriverType: value || null })}
              />
              {storageNote ? <span className="wf-properties-note" id={storageNoteId}>{storageNote}</span> : null}
            </td>
            {columns.inputFlags ? <>
              <td data-label="Required">
                <CheckboxCell
                  ariaLabel={`${namePrefix} required`}
                  checked={item.isRequired === true}
                  onChange={value => update(index, { isRequired: value })}
                />
              </td>
              <td data-label="Sensitive">
                <CheckboxCell
                  ariaLabel={`${namePrefix} sensitive`}
                  title="Runs never record this input, and run details hide it. A workflow output that you copy it to is still shown."
                  checked={item.isSensitive === true}
                  onChange={value => update(index, { isSensitive: value })}
                />
              </td>
            </> : null}
            <RemoveCell label={`Remove ${noun} ${name || index + 1}`} onRemove={() => remove(index)} />
          </tr>
        );
      })}
    </EditorSection>
  );
}

export function VariablesEditor({ items, typeOptions, storageOptions, storageOptionsStatus, editorForAlias, title = "Variables", addLabel = "Add variable", emptyLabel = "No variables defined.", warnings, onChange }: {
  items: Record<string, unknown>[];
  typeOptions: PickerOption[] | null;
  storageOptions: StorageOptions;
  storageOptionsStatus?: StorageOptionsStatus;
  editorForAlias: EditorForAlias;
  title?: string;
  addLabel?: string;
  emptyLabel?: string;
  warnings?: Map<string, string>;
  onChange(next: unknown[]): void;
}) {
  // A committed rename is reported to the nearest workflow editor, which updates the scripts that read the variable
  // (spec 1222 FR-022); outside one, a rename changes the declaration alone.
  const renameScope = useVariableRenameScope();
  return (
    <ArgumentsEditor
      items={items}
      typeOptions={typeOptions}
      storageOptions={storageOptions}
      storageOptionsStatus={storageOptionsStatus}
      editorForAlias={editorForAlias}
      onNameCommitted={renameScope
        ? (referenceKey, oldName, newName) => renameScope.onVariableRenamed(renameScope.scopeId, referenceKey, oldName, newName)
        : undefined}
      namePrefix="Variable"
      nameKeys={variableNameKeys}
      title={title}
      addLabel={addLabel}
      emptyLabel={emptyLabel}
      create={(name, alias) => createVariable({ name, alias })}
      patch={(existing, next) => updateVariable(existing as VariableDefinition, next)}
      columns={{ default: true }}
      warnings={warnings}
      onChange={onChange}
    />
  );
}

function InputsEditor({ items, typeOptions, storageOptions, storageOptionsStatus, editorForAlias, onChange }: {
  items: Record<string, unknown>[];
  typeOptions: PickerOption[] | null;
  storageOptions: StorageOptions;
  storageOptionsStatus?: StorageOptionsStatus;
  editorForAlias: EditorForAlias;
  onChange(next: unknown[]): void;
}) {
  return (
    <ArgumentsEditor
      items={items}
      typeOptions={typeOptions}
      storageOptions={storageOptions}
      storageOptionsStatus={storageOptionsStatus}
      editorForAlias={editorForAlias}
      namePrefix="Input"
      nameKeys={argumentNameKeys}
      title="Inputs"
      addLabel="Add input"
      emptyLabel="No inputs defined."
      create={(name, alias) => createInput({ name, alias })}
      patch={(existing, next) => updateInput(existing as WorkflowInput, next)}
      columns={{ default: true, workflowInputDefault: true, inputFlags: true }}
      onChange={onChange}
    />
  );
}

function OutputsEditor({ items, typeOptions, storageOptions, storageOptionsStatus, editorForAlias, onChange }: {
  items: Record<string, unknown>[];
  typeOptions: PickerOption[] | null;
  storageOptions: StorageOptions;
  storageOptionsStatus?: StorageOptionsStatus;
  editorForAlias: EditorForAlias;
  onChange(next: unknown[]): void;
}) {
  return (
    <ArgumentsEditor
      items={items}
      typeOptions={typeOptions}
      storageOptions={storageOptions}
      storageOptionsStatus={storageOptionsStatus}
      editorForAlias={editorForAlias}
      namePrefix="Output"
      nameKeys={argumentNameKeys}
      title="Outputs"
      addLabel="Add output"
      emptyLabel="No outputs defined."
      create={(name, alias) => createOutput({ name, alias })}
      patch={(existing, next) => updateOutput(existing as WorkflowOutput, next)}
      columns={{ default: false }}
      onChange={onChange}
    />
  );
}

export function toRecords(value: unknown[] | undefined): Record<string, unknown>[] {
  return (value ?? []).filter(isPlainRecord);
}

// Self-contained variable editor (loads its own type/storage descriptors) for use outside the
// workflow data tabs — e.g. the container-scoped variables section in the activity inspector. Workflow-
// and container-scoped declarations share this one editor, differing only by where they are stored.
export function ScopedVariablesEditor({ context, variables, title, addLabel, emptyLabel, warnings, onChange }: {
  context: StudioEndpointContext;
  variables: unknown[] | undefined;
  title?: string;
  addLabel?: string;
  emptyLabel?: string;
  warnings?: Map<string, string>;
  onChange(next: unknown[]): void;
}) {
  const { typeOptions, storageOptions, storageOptionsStatus, editorForAlias } = useDescriptorOptions(context);
  return (
    <VariablesEditor
      items={toRecords(variables)}
      typeOptions={typeOptions}
      storageOptions={storageOptions}
      storageOptionsStatus={storageOptionsStatus}
      editorForAlias={editorForAlias}
      title={title}
      addLabel={addLabel}
      emptyLabel={emptyLabel}
      warnings={warnings}
      onChange={onChange}
    />
  );
}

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

export type WorkflowDataSection = "variables" | "inputs" | "outputs";

/** Workflow declarations share the scoped editors and the draft's existing save and undo path. */
export function WorkflowDataView({ section, draft, descriptors, onStateChange }: {
  section: WorkflowDataSection;
  draft: WorkflowDraft;
  /** Loaded once for all sections, so that opening one does not wait for the types again. */
  descriptors: DescriptorOptions;
  onStateChange(producer: StateProducer): void;
}) {
  const { typeOptions, storageOptions, storageOptionsStatus, editorForAlias } = descriptors;
  const renameScope = useVariableRenameScope();
  const workflowRenameScope = useMemo(
    () => renameScope ? { ...renameScope, scopeId: workflowVariableScopeId } : null,
    [renameScope]);
  return (
    <div className="wf-properties-view">
      {section === "variables" ? <VariableRenameContext.Provider value={workflowRenameScope}><VariablesEditor
        items={toRecords(draft.state.variables)}
        typeOptions={typeOptions}
        storageOptions={storageOptions}
        storageOptionsStatus={storageOptionsStatus}
        editorForAlias={editorForAlias}
        onChange={next => onStateChange(state => ({ ...state, variables: next as VariableDefinition[] }))}
      /></VariableRenameContext.Provider> : section === "inputs" ? <InputsEditor
        items={toRecords(draft.state.inputs)}
        typeOptions={typeOptions}
        storageOptions={storageOptions}
        storageOptionsStatus={storageOptionsStatus}
        editorForAlias={editorForAlias}
        onChange={next => onStateChange(state => ({ ...state, inputs: next }))}
      /> : <OutputsEditor
        items={toRecords(draft.state.outputs)}
        typeOptions={typeOptions}
        storageOptions={storageOptions}
        storageOptionsStatus={storageOptionsStatus}
        editorForAlias={editorForAlias}
        onChange={next => onStateChange(state => ({ ...state, outputs: next }))}
      />}
    </div>
  );
}
