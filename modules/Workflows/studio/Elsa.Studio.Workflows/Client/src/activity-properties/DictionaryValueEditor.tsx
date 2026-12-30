import { useCallback, useEffect, useId, useMemo, useRef, useState } from "react";
import { Copy, Maximize2, Plus, Trash2 } from "lucide-react";
import {
  StudioActionNotice,
  StudioButton,
  StudioField,
  StudioFieldAdornmentProvider,
  StudioIconButton,
  StudioSearchInput,
  StudioTabs,
  tabElementIds
} from "@elsa-workflows/studio-ui";
import {
  StudioCodeEditor,
  type StudioCodeDiagnostic,
  type StudioCodeDocument,
  type StudioCodeLanguageAdapter
} from "@elsa-workflows/studio-code-editor";
import type {
  StudioActivityInputDescriptor,
  StudioActivityPropertyEditorContribution,
  StudioActivityPropertyEditorContext
} from "@elsa-workflows/studio-sdk";
import { ReportedPropertyEditor } from "./ReportedPropertyEditor";
import {
  defaultDictionaryValue,
  dictionaryEntries,
  formatDictionaryJson,
  parseDictionaryJson,
  validateDictionaryRows,
  type DictionaryKeyComparison,
  type DictionaryRow,
  type DictionaryValidationError
} from "./dictionaryEditorModel";
import { useInputDrafts } from "./inputDrafts";
import { stableJson } from "../shared/stableJson";
import { getNotifications, useNotificationGuard } from "../shared/notifications";
import { copyTextToClipboard } from "../editor/editorHelpers";

const textFallbackEditorId = "studio.property.text-fallback";
const jsonAdapter: StudioCodeLanguageAdapter = { language: "json", displayName: "JSON" };
let nextRowId = 0;

type DictionaryEditorTab = "table" | "json";

interface EditorRow extends DictionaryRow {
  id: string;
  /** Added, but not filled in yet. The row holds nothing to save. */
  untouched?: boolean;
}

interface DictionaryDraft {
  rows: EditorRow[];
  /** Only while the JSON is invalid. */
  jsonDraft?: string;
  complexDrafts: Record<string, string>;
  activeTab: DictionaryEditorTab;
}

interface RemovedEntry {
  row: EditorRow;
  index: number;
  noticeKey: string;
}

export interface DictionaryValueEditorProps {
  input: StudioActivityInputDescriptor;
  valueTypeName: string | null;
  value: unknown;
  editors: StudioActivityPropertyEditorContribution[];
  context: StudioActivityPropertyEditorContext;
  disabled: boolean;
  validationScopeKey?: string;
  onValidationChange?(instanceKey: string, hasError: boolean): void;
  onDisclosureFallbackChange?(instanceKey: string, shouldForceOpen: boolean): void;
  variant?: "inline" | "expanded";
  onOpenExpanded?(): void;
  onChange(value: unknown): void;
}

/** Starts again when a read-only view, such as a tested version, takes the place of the draft: each shows its own entries. */
export function DictionaryValueEditor(props: DictionaryValueEditorProps) {
  return <DictionaryFields key={props.disabled ? "read-only" : "editable"} {...props} />;
}

function DictionaryFields({
  input,
  valueTypeName,
  value,
  editors,
  context,
  disabled,
  validationScopeKey = "standalone",
  onValidationChange,
  onDisclosureFallbackChange,
  variant = "inline",
  onOpenExpanded,
  onChange
}: DictionaryValueEditorProps) {
  const configuration = readDictionaryConfiguration(input);
  const inputDrafts = useInputDrafts();
  const validationInstanceScope = useId();
  const reportValidationChange = useCallback((instanceKey: string, hasError: boolean) => {
    onValidationChange?.(`${validationInstanceScope}\u001f${instanceKey}`, hasError);
  }, [onValidationChange, validationInstanceScope]);
  const reportDisclosureFallback = useCallback((instanceKey: string, shouldForceOpen: boolean) => {
    onDisclosureFallbackChange?.(`${validationInstanceScope}\u001f${instanceKey}`, shouldForceOpen);
  }, [onDisclosureFallbackChange, validationInstanceScope]);
  const externalValue = useMemo(() => normalizeDictionaryValue(value), [value]);
  const externalSignature = stableJson(externalValue);
  // Not a reason to write the draft again: the expanded editor can hold a newer one than the inline editor behind it.
  const target = useRef({ activity: context.activity, input });
  target.current = { activity: context.activity, input };
  const [initialDraft] = useState(() => disabled ? null : inputDrafts.read<DictionaryDraft>(context.activity, input));
  const [rows, setRows] = useState<EditorRow[]>(() => initialDraft?.rows ?? createRows(externalValue));
  const [activeTab, setActiveTab] = useState<DictionaryEditorTab>(initialDraft?.activeTab ?? "table");
  const [jsonDraft, setJsonDraft] = useState(() => initialDraft?.jsonDraft ?? formatDictionaryJson(externalValue));
  const [complexDrafts, setComplexDrafts] = useState<Record<string, string>>(initialDraft?.complexDrafts ?? {});
  const [filter, setFilter] = useState("");
  const [pinnedRowIds, setPinnedRowIds] = useState<Set<string>>(() => new Set());
  // The author is still filling in this row, so a missing key is not an error yet.
  const [newRowId, setNewRowId] = useState<string | null>(null);
  const [removed, setRemoved] = useState<RemovedEntry | null>(null);
  const [copyError, setCopyError] = useState("");
  const [pendingTab, setPendingTab] = useState<DictionaryEditorTab | null>(null);
  const effectiveTab: DictionaryEditorTab = variant === "inline" ? "table" : activeTab;
  /** The stored value that the fields show or that they just sent. */
  const shownSignature = useRef(externalSignature);
  const rootRef = useRef<HTMLDivElement>(null);
  const copyScope = useMemo(() => ({ externalSignature, jsonDraft }), [externalSignature, jsonDraft]);
  const captureNotificationGuard = useNotificationGuard(copyScope);
  useEffect(() => setCopyError(""), [copyScope]);
  const keyRefs = useRef(new Map<string, HTMLInputElement>());
  const tableValidation = useMemo(
    () => validateRows(rows, configuration.keyComparison, valueTypeName),
    [configuration.keyComparison, rows, valueTypeName]
  );
  const jsonValidation = useMemo(
    () => parseDictionaryJson(jsonDraft, configuration.keyComparison, valueTypeName),
    [configuration.keyComparison, jsonDraft, valueTypeName]
  );
  const tableErrors = tableValidation.valid ? [] : tableValidation.errors
    .filter(error => error.rowId !== newRowId || error.code !== "blank-key");
  const tableErrorCount = tableErrors.length + countInvalidDrafts(rows, complexDrafts);
  const jsonErrorCount = jsonValidation.valid ? 0 : jsonValidation.errors.length;
  // A stored value can be invalid too. That is not an edit of the author.
  const hasUnsavedRows = countInvalidDrafts(rows, complexDrafts) > 0 || !tableValidation.valid && !showsStoredRows(rows, externalValue);
  const hasUnsavedJson = !jsonValidation.valid && jsonDraft !== formatDictionaryJson(externalValue);
  const hasUnsavedEdits = hasUnsavedRows || hasUnsavedJson;
  /** The table would replace the JSON that the author still has to fix in the expanded editor. */
  const jsonComesFirst = variant === "inline" && hasUnsavedJson;
  const rowsDisabled = disabled || jsonComesFirst;
  const hasPrivateError = (effectiveTab === "table" ? tableErrorCount : jsonErrorCount) > 0 || jsonComesFirst;

  useEffect(() => {
    reportValidationChange("dictionary", hasPrivateError);
    return () => reportValidationChange("dictionary", false);
  }, [hasPrivateError, reportValidationChange]);

  useEffect(() => {
    if (variant !== "expanded") return;
    const frame = requestAnimationFrame(() => {
      rootRef.current?.querySelector<HTMLElement>("[role='tab'][aria-selected='true']")?.focus();
    });
    return () => cancelAnimationFrame(frame);
  }, [variant]);

  useEffect(() => {
    // A save also returns the same value as a new object, which is no reason to reset the fields.
    if (shownSignature.current === externalSignature) return;
    shownSignature.current = externalSignature;
    setRows(createRows(externalValue));
    setJsonDraft(formatDictionaryJson(externalValue));
    setComplexDrafts({});
    setActiveTab("table");
  }, [externalSignature, externalValue]);

  useEffect(() => {
    if (disabled) return;
    const { activity, input } = target.current;
    if (hasUnsavedEdits) inputDrafts.write(activity, input, { rows, jsonDraft: hasUnsavedJson ? jsonDraft : undefined, complexDrafts, activeTab } satisfies DictionaryDraft);
    else inputDrafts.clear(activity, input);
  }, [activeTab, complexDrafts, externalSignature, hasUnsavedEdits, inputDrafts, hasUnsavedJson, disabled, jsonDraft, rows]);

  // The author leaves a row with a click or a key. Showing its error on blur would move the button that is being clicked.
  useEffect(() => {
    if (!newRowId) return;
    const settle = () => {
      const row = keyRefs.current.get(newRowId)?.closest("[role='row']");
      if (!row?.contains(document.activeElement)) setNewRowId(null);
    };
    document.addEventListener("click", settle);
    document.addEventListener("keyup", settle);
    return () => {
      document.removeEventListener("click", settle);
      document.removeEventListener("keyup", settle);
    };
  }, [newRowId]);

  const emitRows = (nextRows: EditorRow[], drafts = complexDrafts) => {
    const validation = validateRows(nextRows, configuration.keyComparison, valueTypeName);
    if (!validation.valid || countInvalidDrafts(nextRows, drafts) > 0) return;
    shownSignature.current = stableJson(validation.value);
    setJsonDraft(formatDictionaryJson(validation.value));
    onChange(validation.value);
  };

  const updateRow = (id: string, update: Partial<DictionaryRow>, drafts = complexDrafts) => {
    const nextRows = rows.map(row => row.id === id ? { ...row, ...update, untouched: false } : row);
    setRows(nextRows);
    setRemoved(null);
    emitRows(nextRows, drafts);
  };

  const addRow = () => {
    setFilter("");
    setRemoved(null);
    const row: EditorRow = { id: createRowId(), key: "", value: defaultValueForType(valueTypeName), untouched: true };
    setPinnedRowIds(current => new Set(current).add(row.id));
    setRows(current => [...current, row]);
    requestAnimationFrame(() => {
      keyRefs.current.get(row.id)?.focus();
      // Not before the focus is there: the click that adds the row would count as leaving it.
      setNewRowId(row.id);
    });
  };

  const removeRow = (id: string) => {
    const index = rows.findIndex(row => row.id === id);
    if (index < 0) return;
    const row = rows[index];
    const nextRows = rows.filter(candidate => candidate.id !== id);
    setPinnedRowIds(current => {
      const next = new Set(current);
      next.delete(id);
      return next;
    });
    const nextRemoved = { row, index, noticeKey: `removed-${row.id}-${Date.now()}` };
    setRows(nextRows);
    setRemoved(nextRemoved);
    emitRows(nextRows);
    requestAnimationFrame(() => {
      const next = nextRows[Math.min(index, nextRows.length - 1)];
      if (next) keyRefs.current.get(next.id)?.focus();
      else rootRef.current?.querySelector<HTMLButtonElement>("[data-dictionary-add]")?.focus();
    });
  };

  const undoRemove = () => {
    if (!removed) return;
    const nextRows = [...rows];
    nextRows.splice(Math.min(removed.index, nextRows.length), 0, removed.row);
    setRows(nextRows);
    emitRows(nextRows);
    setRemoved(null);
    requestAnimationFrame(() => keyRefs.current.get(removed.row.id)?.focus());
  };

  const requestTab = (next: string) => {
    const target = next as DictionaryEditorTab;
    if (target === activeTab) return;
    const unsaved = effectiveTab === "table" ? !tableValidation.valid || tableErrorCount > 0 : !jsonValidation.valid;
    if (unsaved) setPendingTab(target);
    else setActiveTab(target);
  };

  const discardAndSwitch = () => {
    if (!pendingTab) return;
    const cleanRows = createRows(externalValue);
    setRows(cleanRows);
    setJsonDraft(formatDictionaryJson(externalValue));
    setComplexDrafts({});
    setActiveTab(pendingTab);
    setPendingTab(null);
  };

  const changeJson = (document: StudioCodeDocument) => {
    setRemoved(null);
    setJsonDraft(document.value);
    const parsed = parseDictionaryJson(document.value, configuration.keyComparison, valueTypeName);
    if (!parsed.valid) return;
    const nextRows = createRows(parsed.value);
    shownSignature.current = stableJson(parsed.value);
    setRows(nextRows);
    onChange(parsed.value);
  };

  const formatJson = () => {
    if (!jsonValidation.valid) return;
    setJsonDraft(formatDictionaryJson(jsonValidation.value));
  };

  const copyJson = async () => {
    const canNotify = captureNotificationGuard();
    setCopyError("");
    try {
      await copyTextToClipboard(jsonDraft);
      if (canNotify()) getNotifications().notify({ level: "success", title: "JSON copied" });
    } catch {
      if (canNotify()) setCopyError("Could not copy JSON.");
    }
  };

  const visibleRows = filterRows(rows, filter, variant, row => row.untouched || pinnedRowIds.has(row.id) || tableErrors.some(error => error.rowId === row.id));
  const hiddenCount = variant === "inline" ? Math.max(0, rows.length - visibleRows.length) : 0;
  const changeComplexDraft = (row: EditorRow, draft: string) => {
    setRemoved(null);
    const drafts = { ...complexDrafts, [row.id]: draft };
    setComplexDrafts(drafts);
    const parsed = parseComplexDraft(draft);
    if (parsed.valid) updateRow(row.id, { value: parsed.value }, drafts);
  };
  const tabsId = useId();
  const tableTab = tabElementIds(tabsId, 0);
  const jsonTab = tabElementIds(tabsId, 1);

  return (
    <div ref={rootRef} className={`wf-dictionary-editor ${variant}`}>
      {variant === "expanded" ? (
        <>
          <StudioTabs
            baseId={tabsId}
            ariaLabel={`${input.displayName || input.name} editor mode`}
            tabs={[
              { id: "table", label: `Table${errorSuffix(tableErrorCount)}` },
              { id: "json", label: `JSON${errorSuffix(jsonErrorCount)}` }
            ]}
            activeTab={activeTab}
            onSelect={requestTab}
          />
          {pendingTab ? (
            <div className="wf-dictionary-tab-guard" role="alertdialog" aria-label="Discard invalid dictionary draft?">
              <p>Fix the current errors before switching, or discard this private draft.</p>
              <div>
                <StudioButton size="sm" onClick={discardAndSwitch}>Discard draft</StudioButton>
                <StudioButton size="sm" variant="ghost" onClick={() => setPendingTab(null)}>Keep editing</StudioButton>
              </div>
            </div>
          ) : null}
        </>
      ) : null}

      {effectiveTab === "table" ? (
        <div
          id={variant === "expanded" ? tableTab.panelId : undefined}
          role={variant === "expanded" ? "tabpanel" : undefined}
          aria-labelledby={variant === "expanded" ? tableTab.tabId : undefined}
          className="wf-dictionary-table-panel"
        >
          {variant === "expanded" ? (
            <StudioSearchInput
              aria-label={`Filter ${input.displayName || input.name} entries`}
              placeholder="Filter keys and values"
              value={filter}
              onChange={event => setFilter(event.target.value)}
            />
          ) : null}
          {rows.length === 0 ? (variant === "expanded" ? <p className="wf-dictionary-empty">No entries.</p> : null) : (
            <div className="wf-dictionary-table" role="table" aria-label={`${input.displayName || input.name} entries`}>
              <div className="wf-dictionary-head" role="row">
                <span role="columnheader">{configuration.keyLabel}</span>
                <span role="columnheader">{configuration.valueLabel}</span>
                <span role="columnheader" className="wf-visually-hidden">Actions</span>
              </div>
              <div role="rowgroup" className="wf-dictionary-rows">
                {visibleRows.map((row, visibleIndex) => (
                  <DictionaryRowEditor
                    key={row.id}
                    row={row}
                    rowNumber={rows.indexOf(row) + 1}
                    input={input}
                    valueTypeName={valueTypeName}
                    editors={editors}
                    context={context}
                    disabled={rowsDisabled}
                    validationScopeKey={validationScopeKey}
                    onValidationChange={reportValidationChange}
                    onDisclosureFallbackChange={reportDisclosureFallback}
                    expanded={variant === "expanded"}
                    configuration={configuration}
                    errors={tableErrors.filter(error => error.rowId === row.id)}
                    complexDraft={complexDrafts[row.id]}
                    keyRef={element => {
                      if (element) keyRefs.current.set(row.id, element);
                      else keyRefs.current.delete(row.id);
                    }}
                    onKeyChange={key => updateRow(row.id, { key })}
                    onValueChange={next => updateRow(row.id, { value: next })}
                    onComplexDraftChange={draft => changeComplexDraft(row, draft)}
                    onAdvance={() => advanceFromValue(visibleRows, visibleIndex, row, addRow, keyRefs)}
                    onRemove={() => removeRow(row.id)}
                  />
                ))}
              </div>
            </div>
          )}
          {hiddenCount > 0 ? <p className="wf-dictionary-more">{hiddenCount} more {hiddenCount === 1 ? "entry" : "entries"}</p> : null}
          <div className="wf-dictionary-actions">
            <StudioButton
              size="sm"
              disabled={rowsDisabled}
              data-dictionary-add
              onClick={addRow}
            >
              <Plus size={13} /> Add entry
            </StudioButton>
            {variant === "inline" && onOpenExpanded ? (
              <StudioButton className="wf-dictionary-open-expanded" size="sm" variant="ghost" onClick={onOpenExpanded}>
                <Maximize2 size={13} /> Open expanded editor
              </StudioButton>
            ) : null}
          </div>
        </div>
      ) : (
        <div
          id={jsonTab.panelId}
          role="tabpanel"
          aria-labelledby={jsonTab.tabId}
          className="wf-dictionary-json-panel"
        >
          <div className="wf-dictionary-json-actions">
            <StudioButton size="sm" disabled={!jsonValidation.valid} onClick={formatJson}>Format JSON</StudioButton>
            <StudioButton size="sm" variant="ghost" onClick={() => void copyJson()}><Copy size={13} /> Copy JSON</StudioButton>
          </div>
          <StudioCodeEditor
            ariaLabel={`${input.displayName || input.name} dictionary JSON`}
            document={{ uri: `elsa://dictionaries/${encodeURIComponent(input.name)}.json`, language: "json", value: jsonDraft }}
            diagnostics={jsonDiagnostics(jsonValidation)}
            languageAdapter={jsonAdapter}
            minHeight="300px"
            readOnly={disabled}
            theme="studio"
            onChange={changeJson}
          />
        </div>
      )}

      {hasPrivateError ? (
        <p className="wf-dictionary-unsaved" role="status">
          {jsonComesFirst
            ? `The JSON you typed for ${input.displayName || input.name} is not saved yet. Open the expanded editor to fix it.`
            : `Your changes to ${input.displayName || input.name} are not saved until this is fixed.`}
        </p>
      ) : null}
      {removed ? (
        <StudioActionNotice
          key={removed.noticeKey}
          className="wf-dictionary-notice"
          message="Entry removed"
          actionLabel="Undo"
          onAction={undoRemove}
          onDismiss={() => setRemoved(null)}
        />
      ) : null}
      {copyError ? <p role="alert">{copyError}</p> : null}
    </div>
  );
}

function DictionaryRowEditor({
  row,
  rowNumber,
  input,
  valueTypeName,
  editors,
  context,
  disabled,
  validationScopeKey,
  onValidationChange,
  onDisclosureFallbackChange,
  expanded,
  configuration,
  errors,
  complexDraft,
  keyRef,
  onKeyChange,
  onValueChange,
  onComplexDraftChange,
  onAdvance,
  onRemove
}: {
  row: EditorRow;
  rowNumber: number;
  input: StudioActivityInputDescriptor;
  valueTypeName: string | null;
  editors: StudioActivityPropertyEditorContribution[];
  context: StudioActivityPropertyEditorContext;
  disabled: boolean;
  validationScopeKey: string;
  onValidationChange?(instanceKey: string, hasError: boolean): void;
  onDisclosureFallbackChange?(instanceKey: string, shouldForceOpen: boolean): void;
  expanded: boolean;
  configuration: DictionaryConfiguration;
  errors: DictionaryValidationError[];
  complexDraft?: string;
  keyRef(element: HTMLInputElement | null): void;
  onKeyChange(value: string): void;
  onValueChange(value: unknown): void;
  onComplexDraftChange(value: string): void;
  onAdvance(): void;
  onRemove(): void;
}) {
  const valueErrorId = `${useId()}-value-error`;
  const valueLabel = `${configuration.valueLabel} ${rowNumber}`;
  const valueDescriptor: StudioActivityInputDescriptor = {
    ...input,
    name: `${input.name}.Value`,
    displayName: valueLabel,
    description: null,
    typeName: valueTypeName ?? "System.String",
    isWrapped: false
  };
  const valueContext: StudioActivityPropertyEditorContext = { ...context, scope: "element" };
  const valueEditor = resolveEditor(editors, valueDescriptor, valueContext);
  const keyError = errors.find(error => error.code === "blank-key" || error.code === "duplicate-key");
  const valueError = errors.find(error => error.code === "invalid-value");
  const label = row.key || `row ${rowNumber}`;
  // A plain text field would show an object as "[object Object]" and overwrite it on the first edit.
  const editsJson = (!valueEditor || valueEditor.id === textFallbackEditorId) &&
    (row.value == null ? isComplexType(valueTypeName) : typeof row.value === "object");

  return (
    <div className="wf-dictionary-row" role="row">
      <div role="cell" className="wf-dictionary-cell key">
        <span aria-hidden="true">{configuration.keyLabel}</span>
        <StudioFieldAdornmentProvider labelHidden>
          <StudioField label={`${configuration.keyLabel} ${rowNumber}`} error={keyError?.message}>
            <input
              ref={keyRef}
              type="text"
              placeholder={configuration.keyPlaceholder}
              value={row.key}
              disabled={disabled}
              onChange={event => onKeyChange(event.target.value)}
              onKeyDown={event => {
                if (event.key !== "Enter") return;
                event.preventDefault();
                event.currentTarget.closest("[role='row']")?.querySelector<HTMLElement>(".wf-dictionary-cell.value input, .wf-dictionary-cell.value textarea, .wf-dictionary-cell.value select, .wf-dictionary-cell.value button")?.focus();
              }}
            />
          </StudioField>
        </StudioFieldAdornmentProvider>
      </div>
      <div
        role="cell"
        className="wf-dictionary-cell value"
        onKeyDown={event => {
          if (event.key !== "Enter") return;
          // Single-line text is a text area that refuses Enter; one that takes it gets a new line.
          const advances = event.target instanceof HTMLTextAreaElement ? event.defaultPrevented
            : event.target instanceof HTMLInputElement && !event.defaultPrevented;
          if (!advances) return;
          event.preventDefault();
          onAdvance();
        }}
      >
        <span aria-hidden="true">{configuration.valueLabel}</span>
        <StudioFieldAdornmentProvider labelHidden errorId={valueError ? valueErrorId : undefined}>
          {editsJson ? (
            <ComplexValueEditor
              label={valueLabel}
              value={row.value}
              disabled={disabled}
              expanded={expanded}
              draft={complexDraft}
              onDraftChange={onComplexDraftChange}
            />
          ) : valueEditor ? (
            <ReportedPropertyEditor
              key={`${validationScopeKey}\u001f${row.id}\u001f${valueEditor.id}`}
              editor={valueEditor}
              descriptor={valueDescriptor}
              value={row.value}
              disabled={disabled}
              context={valueContext}
              onChange={onValueChange}
              validationInstanceKey={`dictionary:${row.id}`}
              onValidationChange={onValidationChange}
              onDisclosureFallbackChange={onDisclosureFallbackChange}
            />
          ) : (
            <FallbackValueEditor
              label={valueLabel}
              typeName={valueTypeName}
              value={row.value}
              disabled={disabled}
              placeholder={configuration.valuePlaceholder}
              onChange={onValueChange}
            />
          )}
        </StudioFieldAdornmentProvider>
        {valueError ? <p id={valueErrorId} className="wf-dictionary-value-error">{valueError.message}</p> : null}
      </div>
      <div role="cell" className="wf-dictionary-row-actions">
        <StudioIconButton size="md" variant="ghost" aria-label={`Remove ${label}`} title="Remove entry" disabled={disabled} onClick={onRemove}>
          <Trash2 size={14} />
        </StudioIconButton>
      </div>
    </div>
  );
}

function ComplexValueEditor({
  label,
  value,
  disabled,
  expanded,
  draft: retainedDraft,
  onDraftChange
}: {
  label: string;
  value: unknown;
  disabled: boolean;
  expanded: boolean;
  draft?: string;
  onDraftChange(value: string): void;
}) {
  const [open, setOpen] = useState(false);
  const draft = retainedDraft ?? formatComplexValue(value);
  const parsedDraft = parseComplexDraft(draft);

  if (!expanded) {
    return (
      <div className="wf-dictionary-complex-summary">
        <strong>{summarizeComplexValue(value)}</strong>
        <small>Open the expanded editor to edit this value.</small>
      </div>
    );
  }

  const change = (document: StudioCodeDocument) => {
    onDraftChange(document.value);
  };

  return (
    <div className="wf-dictionary-complex-editor">
      <StudioButton type="button" className="wf-dictionary-complex-toggle" aria-expanded={open} onClick={() => setOpen(current => !current)}>
        <span>{summarizeComplexValue(value)}</span>
        <small>{open ? "Hide JSON editor" : "Edit value JSON"}</small>
      </StudioButton>
      {open ? (
        <StudioCodeEditor
          ariaLabel={`${label} JSON`}
          document={{ uri: `elsa://dictionary-values/${encodeURIComponent(label)}.json`, language: "json", value: draft }}
          diagnostics={parsedDraft.valid ? [] : [{ severity: "error", code: "INVALID_VALUE_JSON", message: parsedDraft.error }]}
          languageAdapter={jsonAdapter}
          minHeight="180px"
          readOnly={disabled}
          theme="studio"
          onChange={change}
        />
      ) : null}
    </div>
  );
}

function FallbackValueEditor({
  label,
  typeName,
  value,
  disabled,
  placeholder,
  onChange
}: {
  label: string;
  typeName: string | null;
  value: unknown;
  disabled: boolean;
  placeholder?: string;
  onChange(value: unknown): void;
}) {
  const normalized = (typeName ?? "").toLowerCase();
  if (["system.boolean", "boolean", "bool"].includes(normalized)) {
    return <StudioField label={label}><input type="checkbox" checked={value === true} disabled={disabled} onChange={event => onChange(event.target.checked)} /></StudioField>;
  }
  const numeric = /(?:byte|sbyte|int16|uint16|int32|uint32|int64|uint64|single|double|decimal|number)$/.test(normalized);
  return (
    <StudioField label={label}>
      <input
        type={numeric ? "number" : "text"}
        value={value == null ? "" : String(value)}
        disabled={disabled}
        placeholder={placeholder}
        onChange={event => onChange(numeric && event.target.value !== "" ? Number(event.target.value) : event.target.value)}
      />
    </StudioField>
  );
}

interface DictionaryConfiguration {
  keyLabel: string;
  valueLabel: string;
  keyPlaceholder?: string;
  valuePlaceholder?: string;
  keyComparison: DictionaryKeyComparison;
}

function readDictionaryConfiguration(input: StudioActivityInputDescriptor): DictionaryConfiguration {
  const raw = input.uiSpecifications?.dictionary;
  const dictionary = raw && typeof raw === "object" ? raw as Record<string, unknown> : {};
  return {
    keyLabel: nonEmptyString(dictionary.keyLabel) ?? "Key",
    valueLabel: nonEmptyString(dictionary.valueLabel) ?? "Value",
    keyPlaceholder: nonEmptyString(dictionary.keyPlaceholder) ?? undefined,
    valuePlaceholder: nonEmptyString(dictionary.valuePlaceholder) ?? undefined,
    keyComparison: dictionary.keyComparison === "ordinalIgnoreCase" ? "ordinalIgnoreCase" : "ordinal"
  };
}

function nonEmptyString(value: unknown) {
  return typeof value === "string" && value.trim() ? value : null;
}

function normalizeDictionaryValue(value: unknown): Record<string, unknown> {
  return value != null && typeof value === "object" && !Array.isArray(value)
    ? value as Record<string, unknown>
    : defaultDictionaryValue();
}

function createRows(value: unknown): EditorRow[] {
  return dictionaryEntries(value).map(row => ({ ...row, id: createRowId() }));
}

function createRowId() {
  nextRowId += 1;
  return `dictionary-row-${nextRowId}`;
}

/** The type inside `Nullable<T>`, or null for any other type. */
function nullableValueType(typeName: string | null) {
  return /^system\.nullable`1\[+([\w.+]+)|^(.+)\?$/i.exec(typeName ?? "")?.slice(1).find(Boolean) ?? null;
}

function defaultValueForType(typeName: string | null) {
  if (nullableValueType(typeName)) return null;
  const normalized = (typeName ?? "").toLowerCase();
  if (["system.boolean", "boolean", "bool"].includes(normalized)) return false;
  if (/(?:byte|sbyte|int16|uint16|int32|uint32|int64|uint64|single|double|decimal|number)$/.test(normalized)) return 0;
  if (isComplexType(typeName)) return null;
  return "";
}

function resolveEditor(
  editors: StudioActivityPropertyEditorContribution[],
  descriptor: StudioActivityInputDescriptor,
  context: StudioActivityPropertyEditorContext
) {
  return [...editors]
    .sort((left, right) => (left.order ?? 500) - (right.order ?? 500))
    .find(editor => editor.supports(descriptor, context));
}

function filterRows(
  rows: EditorRow[],
  filter: string,
  variant: "inline" | "expanded",
  isAlwaysVisible: (row: EditorRow) => boolean
) {
  if (variant === "inline") return rows.filter((row, index) => index < 5 || isAlwaysVisible(row));
  const term = filter.trim().toLowerCase();
  if (!term) return rows;
  return rows.filter(row => isAlwaysVisible(row) || row.key.toLowerCase().includes(term) || simpleValueText(row.value).includes(term));
}

function simpleValueText(value: unknown) {
  return ["string", "number", "boolean"].includes(typeof value) ? String(value).toLowerCase() : "";
}

type RowValidationError = DictionaryValidationError & { rowId: string };

/** Validates the rows as they would be saved. */
function validateRows(rows: EditorRow[], comparison: DictionaryKeyComparison, valueTypeName: string | null):
  { valid: true; value: Record<string, unknown> } | { valid: false; errors: RowValidationError[] } {
  const entries = rows.filter(row => !row.untouched);
  const validation = validateDictionaryRows(entries, comparison, valueTypeName);
  return validation.valid
    ? validation
    : { valid: false, errors: validation.errors.map(error => ({ ...error, rowId: entries[error.index].id })) };
}

function showsStoredRows(rows: EditorRow[], stored: Record<string, unknown>) {
  const withoutIds = (entries: DictionaryRow[]) => stableJson(entries.map(({ key, value }) => [key, value]));
  return withoutIds(rows.filter(row => !row.untouched)) === withoutIds(dictionaryEntries(stored));
}

function countInvalidDrafts(rows: EditorRow[], drafts: Record<string, string>) {
  return rows.filter(row => drafts[row.id] != null && !parseComplexDraft(drafts[row.id]).valid).length;
}

function errorSuffix(count: number) {
  return count === 0 ? "" : ` (${count} ${count === 1 ? "error" : "errors"})`;
}

function jsonDiagnostics(result: ReturnType<typeof parseDictionaryJson>): StudioCodeDiagnostic[] {
  if (result.valid) return [];
  return result.errors.map((error, index) => ({
    severity: "error",
    code: error.code.toUpperCase().replaceAll("-", "_"),
    message: error.key ? `${error.key}: ${error.message}` : error.message,
    startLineNumber: index + 1
  }));
}

function isComplexType(typeName: string | null) {
  if (!typeName) return false;
  const normalized = (nullableValueType(typeName) ?? typeName).toLowerCase();
  return !normalized.includes("string") && !normalized.includes("bool") &&
    !/(?:^|\.)(?:object|char|guid|uri|datetime|datetimeoffset|dateonly|timeonly|timespan)$/.test(normalized) &&
    !/(?:byte|sbyte|int16|uint16|int32|uint32|int64|uint64|single|double|decimal|number)$/.test(normalized);
}

function summarizeComplexValue(value: unknown) {
  if (Array.isArray(value)) return `${value.length} ${value.length === 1 ? "item" : "items"}`;
  if (value && typeof value === "object") {
    const count = Object.keys(value).length;
    return `${count} ${count === 1 ? "property" : "properties"}`;
  }
  return value == null ? "Null" : "JSON value";
}

function formatComplexValue(value: unknown) {
  try {
    return JSON.stringify(value ?? {}, null, 2) ?? "{}";
  } catch {
    return "{}";
  }
}

function parseComplexDraft(draft: string): { valid: true; value: object } | { valid: false; error: string } {
  try {
    const value = JSON.parse(draft) as unknown;
    if (value == null || typeof value !== "object") {
      return { valid: false, error: "Value must be a JSON object or array." };
    }
    return { valid: true, value };
  } catch (error) {
    return { valid: false, error: error instanceof Error ? error.message : "Invalid JSON value." };
  }
}

function advanceFromValue(
  visibleRows: EditorRow[],
  visibleIndex: number,
  row: EditorRow,
  addRow: () => void,
  keyRefs: { current: Map<string, HTMLInputElement> }
) {
  const next = visibleRows[visibleIndex + 1];
  if (next) keyRefs.current.get(next.id)?.focus();
  else if (row.key.trim()) addRow();
}
