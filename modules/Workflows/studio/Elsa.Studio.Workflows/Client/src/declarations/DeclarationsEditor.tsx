import { useEffect, useRef, useState } from "react";
import { Plus, Trash2 } from "lucide-react";
import { StudioActionNotice, StatusPill, studioRowInteraction, StudioButton, StudioTableContainer } from "@elsa-workflows/studio-ui";
import { storageDriverLabel, workflowStateStorage } from "../activity-definitions/contract/activityContractAuthoring";
import { useVariableScope, type VariableScope } from "../variables/variableScopeContext";
import { readArgumentType, readStringField, storageDriverKeys } from "../workflow-model/workflowProperties";
import { CommittedName, DeclarationFields, DeclarationPanel, NewDeclarationForm, type ChangeDeclaration } from "./DeclarationPanel";
import { createDeclaration, describeType, readKey, readName, summarizeDefault, updateDeclaration, type Declaration, type DeclarationNoun } from "./declarations";
import type { DeclarationOptions } from "./useDeclarationOptions";
import "./declarations.css";

const nounText = {
  variable: { a: "a variable", plural: "variables" },
  input: { a: "an input", plural: "inputs" },
  output: { a: "an output", plural: "outputs" }
};

/** The last change that the author may want back. */
type Reversible =
  | { kind: "removed"; item: Declaration; index: number; uses: string[] }
  | { kind: "default-cleared"; before: Declaration };

/** The declared variables, inputs or outputs as a list, with the settings of the chosen one in a panel. */
export function DeclarationsEditor({ noun, items, options, description, readOnly = false, warnings, reveal, onChange }: {
  noun: DeclarationNoun;
  items: Declaration[];
  options: DeclarationOptions;
  description: string;
  readOnly?: boolean;
  /** Advice per reference key, shown with the name. */
  warnings?: Map<string, string>;
  /** Opens the declaration at this place in the list, once for each request. */
  reveal?: { index: number };
  onChange(next: Declaration[]): void;
}) {
  // Inputs and outputs are read by other means than variables, so nothing follows their names yet.
  const variableScope = useVariableScope();
  const scope = noun === "variable" ? variableScope : null;
  const [open, setOpen] = useState<string | "new" | null>(null);
  // Kept while the author looks at another declaration, so that nothing typed is lost.
  const [draft, setDraft] = useState<Declaration | null>(null);
  const [reversible, setReversible] = useState<Reversible | null>(null);
  const list = useRef<HTMLDivElement>(null);
  const latestItems = useRef(items);
  latestItems.current = items;

  const index = items.findIndex(item => readKey(item) === open);
  const selected = items[index];
  const showsPanel = Boolean(selected) || (open === "new" && !readOnly);
  const { plural } = nounText[noun];

  useEffect(() => {
    const target = reveal && latestItems.current[reveal.index];
    if (target) setOpen(readKey(target));
  }, [reveal]);

  const newDraft = () => createDeclaration(noun, options.types?.find(type => type.value === "String")?.value ?? options.types?.[0]?.value);
  const focusList = (key: string | null) => requestAnimationFrame(() => {
    const row = [...list.current?.querySelectorAll<HTMLElement>("[data-declaration-key]") ?? []].find(element => element.dataset.declarationKey === key);
    (row ?? list.current?.querySelector<HTMLElement>("[data-add-declaration]"))?.focus();
  });
  const close = () => {
    setOpen(null);
    focusList(open);
  };
  const validateName = (name: string, own?: Declaration) => !name ? "Enter a name."
    : items.some(item => item !== own && readName(item).toLowerCase() === name.toLowerCase()) ? `There is already ${nounText[noun].a} with this name.` : undefined;

  const change = (item: Declaration): ChangeDeclaration => (patch, defaultCleared) => {
    onChange(latestItems.current.map(current => readKey(current) === readKey(item) ? updateDeclaration(noun, current, patch) : current));
    if (patch.type) setReversible(defaultCleared ? { kind: "default-cleared", before: item } : null);
  };
  const add = () => {
    const item = updateDeclaration(noun, draft ?? newDraft(), { name: readName(draft ?? {}).trim() });
    onChange([...items, item]);
    setDraft(null);
  };
  const remove = (item: Declaration) => {
    const removal = { kind: "removed" as const, item, index, uses: [] };
    // Asked for before the change, because the server looks the variable up in the draft.
    void scope?.findUses(scope.scopeId, readKey(item), readName(item)).then(uses =>
      setReversible(current => current === removal ? { ...removal, uses } : current));
    setReversible(removal);
    onChange(items.filter(current => current !== item));
    const neighbour = items[index + 1] ?? items[index - 1];
    setOpen(null);
    focusList(neighbour ? readKey(neighbour) : null);
  };
  const undo = ({ kind, ...change }: Reversible) => {
    if ("item" in change) {
      onChange([...items.slice(0, change.index), change.item, ...items.slice(change.index)]);
      setOpen(readKey(change.item));
    } else onChange(items.map(item => readKey(item) === readKey(change.before)
      ? updateDeclaration(noun, item, { type: change.before.type, default: change.before.default, defaultValue: change.before.defaultValue, defaultSyntax: change.before.defaultSyntax }) : item));
  };

  return <section className="wf-declarations" aria-label={plural[0].toUpperCase() + plural.slice(1)} data-panel-open={showsPanel || undefined}>
    <div ref={list} className="wf-declaration-list">
      <div className="wf-declaration-list-head">
        <p className="wf-muted">{description}</p>
        {readOnly ? null : <StudioButton data-add-declaration="" disabled={open === "new"} onClick={() => { setDraft(draft ?? newDraft()); setOpen("new"); }}>
          <Plus size={14} aria-hidden="true" />Add {noun}</StudioButton>}
      </div>
      {items.length === 0 ? <p className="wf-muted">No {plural} yet.</p>
        : <DeclarationTable noun={noun} items={items} options={options} warnings={warnings} selectedKey={open} onOpen={setOpen} />}
    </div>
    {!showsPanel ? null : selected ? <DeclarationPanel key={open} title={readName(selected) || `Unnamed ${noun}`} readOnly={readOnly} onClose={close}>
      <CommittedName value={readName(selected)} validate={name => validateName(name, selected)} onCommit={name => {
        const oldName = readName(selected);
        change(selected)({ name });
        scope?.onVariableRenamed(scope.scopeId, readKey(selected), oldName, name);
      }} />
      <DeclarationFields noun={noun} item={selected} options={options} onChange={change(selected)} />
      {scope ? <VariableUses scope={scope} referenceKey={readKey(selected)} name={readName(selected)} /> : null}
      {readOnly ? null : <div className="wf-declaration-actions">
        <StudioButton onClick={() => remove(selected)}><Trash2 size={14} aria-hidden="true" />Delete {noun}</StudioButton>
      </div>}
    </DeclarationPanel> : <DeclarationPanel key="new" title={`New ${noun}`} readOnly={false} onClose={close}>
      <NewDeclarationForm noun={noun} item={draft ?? newDraft()} options={options} validateName={validateName}
        onChange={patch => setDraft(current => updateDeclaration(noun, current ?? newDraft(), patch))} onAdd={add} />
    </DeclarationPanel>}
    <ReversibleNotice reversible={reversible} items={items} readOnly={readOnly} onUndo={undo} onDismiss={() => setReversible(null)} />
  </section>;
}

function DeclarationTable({ noun, items, options, warnings, selectedKey, onOpen }: {
  noun: DeclarationNoun;
  items: Declaration[];
  options: DeclarationOptions;
  warnings?: Map<string, string>;
  selectedKey: string | null;
  onOpen(key: string): void;
}) {
  return <StudioTableContainer>
    <table className="studio-table wf-declaration-table">
      <thead><tr>
        <th scope="col">Name</th>
        <th scope="col">Type</th>
        {noun === "output" ? null : <th scope="col">Default</th>}
        {noun === "input" ? <th scope="col">Required</th> : null}
      </tr></thead>
      <tbody>{items.map(item => {
        const key = readKey(item);
        const storage = readStringField(item, storageDriverKeys);
        const summary = summarizeDefault(noun, item, options);
        const warning = warnings?.get(key);
        return <tr key={key} data-declaration-key={key} aria-current={key === selectedKey || undefined} {...studioRowInteraction<HTMLTableRowElement>(() => onOpen(key))}>
          <th scope="row">
            <span className="wf-declaration-name"><span>{readName(item) || `Unnamed ${noun}`}</span>
              {storage && storage !== workflowStateStorage ? <StatusPill tone="neutral">{storageDriverLabel(storage)}</StatusPill> : null}
              {item.isSensitive === true ? <StatusPill tone="neutral">Sensitive</StatusPill> : null}
            </span>
            {warning ? <span className="wf-declaration-warning">{warning}</span> : null}
          </th>
          <td>{describeType(readArgumentType(item), options)}</td>
          {noun === "output" ? null : <td data-muted={summary === null || undefined}><span className="wf-declaration-summary" title={summary ?? undefined}>{summary ?? "—"}</span></td>}
          {noun === "input" ? <td data-muted={item.isRequired !== true || undefined}>{item.isRequired === true ? "Yes" : "—"}</td> : null}
        </tr>;
      })}</tbody>
    </table>
  </StudioTableContainer>;
}

function VariableUses({ scope, referenceKey, name }: { scope: VariableScope; referenceKey: string; name: string }) {
  const [uses, setUses] = useState<string[] | null>(null);
  const latest = useRef({ scope, name });
  latest.current = { scope, name };
  useEffect(() => {
    let cancelled = false;
    const { scope, name } = latest.current;
    void scope.findUses(scope.scopeId, referenceKey, name).then(found => { if (!cancelled) setUses(found); });
    return () => { cancelled = true; };
  }, [referenceKey]);
  if (uses === null) return null;
  return <div className="wf-declaration-uses">
    <h4>Used in</h4>
    {uses.length === 0 ? <p className="wf-muted">No step uses this variable yet.</p> : <ul>{uses.map(use => <li key={use}>{use}</li>)}</ul>}
  </div>;
}

function ReversibleNotice({ reversible, items, readOnly, onUndo, onDismiss }: {
  reversible: Reversible | null;
  items: Declaration[];
  readOnly: boolean;
  onUndo(change: Reversible): void;
  onDismiss(): void;
}) {
  if (!reversible || readOnly) return null;
  const subject = reversible.kind === "removed" ? reversible.item : reversible.before;
  const declared = items.some(item => readKey(item) === readKey(subject));
  // The editor's own Undo can have brought it back.
  if (declared === (reversible.kind === "removed")) return null;
  const name = readName(subject);
  const uses = reversible.kind === "removed" ? reversible.uses : [];
  const message = reversible.kind === "removed"
    ? `Deleted ${name}.${uses.length ? ` Still used in: ${uses.join(", ")}.` : ""}`
    : `Cleared the default of ${name}, because it doesn't fit the new type.`;
  // What still needs the variable is worth the time to read it.
  return <StudioActionNotice key={readKey(subject)} message={message} actionLabel="Undo" durationMs={uses.length ? 60_000 : undefined}
    onAction={() => onUndo(reversible)} onDismiss={onDismiss} />;
}
