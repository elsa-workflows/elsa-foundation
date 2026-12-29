import { useEffect, useMemo, useRef, useState, type ReactNode } from "react";
import { Plus, Trash2 } from "lucide-react";
import { StudioButton, StudioField, StudioIconButton } from "@elsa-workflows/studio-ui";
import { literalDefault, numberTextError, parseWorkflowInputDefault, readArgumentType, readVariableDefault, readWorkflowInputDefault, variableDefaultFromEditor } from "../workflow-model/workflowProperties";
import type { ArgumentType, VariableDefinition, WorkflowInput } from "../workflow-model/workflowTypes";
import { isCollection, valueEditor, type Declaration } from "./declarations";
import {
  collectionDefaultTokens,
  collectionItemError,
  collectionItemNeedsRaw,
  collectionItemText,
  collectionItemToken,
  fitsEditor,
  isJsonToken,
  requiresDateTimeOffset
} from "./defaultTokens";
import type { DeclarationOptions } from "./useDeclarationOptions";

const label = "Default";

export function VariableDefaultField({ item, options, onChange }: {
  item: Declaration;
  options: DeclarationOptions;
  onChange(patch: Declaration): void;
}) {
  const type = readArgumentType(item);
  const editor = valueEditor(type, options);
  const { default: stored } = item as VariableDefinition;
  if (isCollection(type)) return <CollectionDefaultField value={readVariableDefault(stored)} editor={editor} type={type}
    onChange={value => onChange({ default: literalDefault(value) })} />;
  const value = readVariableDefault(stored, editor);
  const change = (next: string) => onChange({ default: variableDefaultFromEditor(next, editor) });
  if (editor === "checkbox" && fitsEditor(editor, value)) return <BooleanDefaultField value={value.toLowerCase()} onChange={change} />;
  const error = editor === "json" && value.trim() && !isJsonToken(value) ? "Enter a valid JSON value."
    : editor === "number" && value ? numberTextError(type.alias, value) : undefined;
  return <ValueField label={label} value={value} editor={editor} placeholder="No default" error={error} disabled={editor === "none"} onChange={change} />;
}

/** An input can have an empty text as its default, so a switch says whether it has one. */
export function InputDefaultField({ item, options, onChange }: {
  item: Declaration;
  options: DeclarationOptions;
  onChange(patch: Declaration): void;
}) {
  const input = item as WorkflowInput;
  const type = readArgumentType(item);
  const editor = isCollection(type) ? "json" : valueEditor(type, options);
  const readEditor = isCollection(type) ? undefined : editor;
  const stored = input.defaultValue;
  const [draft, setDraft] = useState(() => readWorkflowInputDefault(stored, readEditor));
  // Which stored default an unreadable draft was typed over; null while the draft can be read.
  const [invalidOver, setInvalidOver] = useState<{ stored: string | undefined } | null>(null);
  // What a text that can't be read puts back, so that the readable start of it is not saved in its place.
  const beforeEdit = useRef<Declaration>({ defaultValue: stored, defaultSyntax: input.defaultSyntax });
  const storedJson = JSON.stringify(stored);
  // The author's text stays, with its spacing and line breaks, while it still stands for the stored default.
  const keepsDraft = invalidOver
    ? invalidOver.stored === storedJson && parseWorkflowInputDefault(input, draft, editor).error !== undefined
    : JSON.stringify(parseWorkflowInputDefault(input, draft, editor).value) === storedJson;
  const text = keepsDraft ? draft : readWorkflowInputDefault(stored, readEditor);

  if (editor === "none" && stored === undefined) return <ValueField label={label} value="" editor={editor} placeholder="No default" disabled onChange={() => undefined} />;
  const change = (next: string) => {
    setDraft(next);
    const parsed = parseWorkflowInputDefault(input, next, editor);
    const before = beforeEdit.current;
    setInvalidOver(parsed.error ? { stored: JSON.stringify(before.defaultValue) } : null);
    onChange(parsed.error ? before : { defaultValue: parsed.value, defaultSyntax: "Literal" });
  };
  const clear = () => onChange({ defaultValue: undefined, defaultSyntax: undefined });
  if (editor === "checkbox" && (stored === undefined || typeof stored === "boolean"))
    return <BooleanDefaultField value={stored === undefined ? "" : String(stored)} onChange={next => next ? change(next) : clear()} />;

  const literal = !input.defaultSyntax || input.defaultSyntax === "Literal";
  return <>
    <StudioField label="Has a default"><input type="checkbox" checked={stored !== undefined}
      onChange={event => event.currentTarget.checked ? change(initialInputDefault(type, editor)) : clear()} /></StudioField>
    {stored === undefined ? null : <div onFocus={() => { beforeEdit.current = { defaultValue: stored, defaultSyntax: input.defaultSyntax }; }}>
      <ValueField label={label} value={text} editor={editor} disabled={editor === "none" || !literal}
        error={literal ? parseWorkflowInputDefault(input, text, editor).error : "Literal defaults only."} onChange={change} />
    </div>}
  </>;
}

function initialInputDefault(type: ArgumentType, editor: string): string {
  if (editor === "number") return "0";
  if (editor === "json") return isCollection(type) ? "[]" : "{}";
  if (editor === "date") return new Date().toISOString().slice(0, 10);
  return "";
}

/** An unset Boolean is not false, so all three are named. */
function BooleanDefaultField({ value, onChange }: { value: string; onChange(value: string): void }) {
  return <StudioField label={label}><select value={value} onChange={event => onChange(event.target.value)}>
    <option value="">No default</option>
    <option value="true">True</option>
    <option value="false">False</option>
  </select></StudioField>;
}

/** One value. A stored value that its control can't show stays visible, and unchanged, as plain text. */
function ValueField({ label, value, editor, placeholder, error, disabled, onChange }: {
  label: string;
  value: string;
  editor: string;
  placeholder?: string;
  error?: ReactNode;
  disabled?: boolean;
  onChange(value: string): void;
}) {
  const type = (editor === "number" || editor === "date") && fitsEditor(editor, value) ? editor : "text";
  return <StudioField label={label} error={error} errorRole="alert" disabled={disabled}>
    {editor === "json" ? <textarea rows={4} value={value} placeholder={placeholder} onChange={event => onChange(event.target.value)} />
      : editor === "checkbox" && fitsEditor(editor, value) ? <input type="checkbox" checked={value.toLowerCase() === "true"} onChange={event => onChange(String(event.target.checked))} />
        : <input type={type} step={type === "number" ? "any" : undefined} value={value} placeholder={placeholder} autoComplete="off" onChange={event => onChange(event.target.value)} />}
  </StudioField>;
}

interface CollectionItem { id: number; token: string; text?: string; rawEditing?: boolean }

function CollectionDefaultField({ value, editor, type: { alias }, onChange }: {
  value: string;
  editor: string;
  type: ArgumentType;
  onChange(value: string): void;
}) {
  const nextId = useRef(0);
  const container = useRef<HTMLDivElement>(null);
  const focusAfter = useRef<number | "add" | null>(null);
  const parsed = useMemo<CollectionItem[] | null>(() =>
    collectionDefaultTokens(value)?.map(token => ({ id: ++nextId.current, token })) ?? null, [value]);
  // Keep an item's incomplete JSON draft in its own field while the parent retains the authored text.
  const [edited, setEdited] = useState<{ value: string; editor: string; alias: string; rows: CollectionItem[] } | null>(null);
  const rows = edited?.value === value && edited.editor === editor && edited.alias === alias ? edited.rows : parsed;
  useEffect(() => {
    if (focusAfter.current === null) return;
    const target = container.current?.querySelector<HTMLElement>(focusAfter.current === "add"
      ? "[data-add-item]" : `[data-default-item-id='${focusAfter.current}'] :is(input, textarea)`);
    focusAfter.current = null;
    target?.focus();
  }, [rows]);

  if (rows === null) return <StudioField label={label} error="Enter a JSON array. Comma-separated text is not a collection." errorRole="alert">
    <textarea value={value} rows={3} onChange={event => onChange(event.target.value)} />
  </StudioField>;

  const change = (next: CollectionItem[]) => {
    // A blank token or an unquoted comma belongs to one incomplete item. Keep its text visible
    // and mark the stored array invalid so it cannot publish as a shorter or longer collection.
    const incomplete = next.some(row => !isJsonToken(row.token));
    const text = `[${next.map(row => row.token).join(",")}${incomplete ? "," : ""}]`;
    setEdited({ value: text, editor, alias, rows: next });
    onChange(text);
  };
  const changeItem = (id: number, patch: Partial<CollectionItem>) => rows.map(row => row.id === id ? { ...row, ...patch } : row);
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
  const itemEditor = editor === "date" && requiresDateTimeOffset(alias) ? "text" : editor;
  return <div ref={container} className="wf-default-items" role="group" aria-label={label}>
    <span className="wf-default-items-label" aria-hidden="true">{label}</span>
    {rows.length === 0 ? <p className="wf-muted">{value === "" ? "No default" : "An empty collection"}</p> : <ul>
      {rows.map((row, index) => {
        const problem = collectionItemError(row.token, editor, alias);
        const error = problem ? <>{problem} Stored JSON: <code>{row.token}</code></> : undefined;
        const itemLabel = `Item ${index + 1}`;
        // A loaded token must fit its control before decoding it. In particular, "true" is not true.
        // Keep a raw correction in its textarea until blur, and an incomplete typed edit in its input.
        const raw = row.rawEditing || (row.text === undefined && collectionItemNeedsRaw(row.token, editor, problem));
        return <li key={row.id} data-default-item-id={row.id}>
          {raw ? <StudioField label={itemLabel} error={error} errorRole="alert"><textarea value={row.token} rows={2} disabled={editor === "none"}
              onChange={event => change(changeItem(row.id, { token: event.target.value, rawEditing: true }))}
              onBlur={() => { if (!problem) setEdited({ value, editor, alias, rows: changeItem(row.id, { rawEditing: false }) }); }} /></StudioField>
            : <ValueField label={itemLabel} value={row.text ?? collectionItemText(row.token, editor)} editor={itemEditor} error={error} disabled={editor === "none"}
              onChange={text => change(changeItem(row.id, { token: collectionItemToken(text, editor), text }))} />}
          <StudioIconButton variant="ghost" aria-label={`Remove item ${index + 1}`} disabled={editor === "none"} onClick={() => remove(index)}><Trash2 size={14} /></StudioIconButton>
        </li>;
      })}
    </ul>}
    <StudioButton size="sm" data-add-item="" disabled={editor === "none"} onClick={add}><Plus size={14} aria-hidden="true" />Add item</StudioButton>
  </div>;
}
