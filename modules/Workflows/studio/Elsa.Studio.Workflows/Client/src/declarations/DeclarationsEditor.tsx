import { useEffect, useLayoutEffect, useRef, useState } from "react";
import { Plus, Trash2 } from "lucide-react";
import { StudioActionNotice, StatusPill, studioRowInteraction, StudioButton, StudioTableContainer } from "@elsa-workflows/studio-ui";
import { storageDriverLabel, workflowStateStorage } from "../activity-definitions/contract/activityContractAuthoring";
import { useVariableScope, type VariableScope } from "../variables/variableScopeContext";
import type { VariableUse } from "../variables/variableUses";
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
  | { kind: "removed"; item: Declaration; index: number; copies: number; usedIn: UsedIn | null }
  | { kind: "default-cleared"; id: string; before: Declaration };

interface UsedIn {
  names: string[];
  /** Undefined until the server has answered. */
  scriptsChecked?: boolean;
}

const countKey = (items: Declaration[], key: string) => items.filter(item => readKey(item) === key).length;

/** Tells the declarations apart. A draft that was edited as code can repeat a reference key or leave it out. */
function identify(items: Declaration[]): string[] {
  const keys = items.map(readKey);
  return keys.map((key, index) => key && keys.indexOf(key) === index ? key : `${key}#${index}`);
}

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

  const ids = identify(items);
  const index = open === null ? -1 : ids.indexOf(open);
  const selected = items[index];
  const showsPanel = Boolean(selected) || (open === "new" && !readOnly);
  const { plural } = nounText[noun];

  useEffect(() => {
    const target = reveal && identify(latestItems.current)[reveal.index];
    if (target) setOpen(target);
  }, [reveal]);
  // Redo can bring a declaration back. That must not open it again and take the focus.
  const isGone = open !== null && open !== "new" && !selected;
  useEffect(() => { if (isGone) setOpen(null); }, [isGone]);

  const returnFocus = useRef<{ key: string | null } | null>(null);
  const closeAndFocus = (key: string | null) => {
    returnFocus.current = { key };
    setOpen(null);
  };
  const close = () => closeAndFocus(open);

  // The list is visible again after the panel closes. Waiting a frame can steal the next keystroke.
  useLayoutEffect(() => {
    const target = returnFocus.current;
    returnFocus.current = null;
    if (!target || open !== null) return;
    const row = [...list.current?.querySelectorAll<HTMLElement>("[data-declaration-key]") ?? []].find(element => element.dataset.declarationKey === target.key);
    (row ?? list.current?.querySelector<HTMLElement>("[data-add-declaration]"))?.focus();
  }, [open]);

  const newDraft = () => createDeclaration(noun, options.types?.find(type => type.value === "String")?.value ?? options.types?.[0]?.value);
  const validateName = (name: string, own?: Declaration) => !name ? "Enter a name."
    : items.some(item => item !== own && readName(item).toLowerCase() === name.toLowerCase()) ? `There is already ${nounText[noun].a} with this name.` : undefined;

  // Once the change is undone in another way, a new default is given or the new declaration is put away, there is nothing left to bring back.
  const cleared = reversible?.kind !== "default-cleared" ? undefined : reversible.id === "new" ? (open === "new" ? draft : null) : items[ids.indexOf(reversible.id)];
  const isSettled = reversible !== null && (reversible.kind === "removed" ? countKey(items, readKey(reversible.item)) >= reversible.copies
    : !cleared || (noun === "input" ? cleared.defaultValue !== undefined : cleared.default != null));
  useEffect(() => { if (isSettled) setReversible(null); }, [isSettled]);

  const change = (id: string, before: Declaration): ChangeDeclaration => (patch, defaultCleared) => {
    const latestIds = identify(latestItems.current);
    onChange(latestItems.current.map((item, position) => latestIds[position] === id ? updateDeclaration(noun, item, patch) : item));
    if (defaultCleared) setReversible({ kind: "default-cleared", id, before });
  };
  const changeDraft: ChangeDeclaration = (patch, defaultCleared) => {
    const before = draft ?? newDraft();
    setDraft(current => updateDeclaration(noun, current ?? before, patch));
    if (defaultCleared) setReversible({ kind: "default-cleared", id: "new", before });
  };
  const add = () => {
    const item = updateDeclaration(noun, draft ?? newDraft(), { name: readName(draft ?? {}).trim() });
    onChange([...items, item]);
    setDraft(null);
  };
  const remove = (item: Declaration) => {
    const key = readKey(item);
    const bound = scope?.uses.bound(scope.scopeId, key) ?? [];
    const removal = { kind: "removed" as const, item, index, copies: countKey(items, key), usedIn: scope && { names: scope.uses.describe(bound) } };
    // Asked for before the change, because the server looks the variable up in the draft.
    void scope?.uses.scripts(scope.scopeId, key, readName(item)).then(scripts => setReversible(current => current === removal
      ? { ...removal, usedIn: { names: scope.uses.describe([...bound, ...scripts ?? []]), scriptsChecked: scripts !== null } } : current));
    setReversible(removal);
    onChange(items.filter(current => current !== item));
    const neighbour = items[index + 1] ?? items[index - 1];
    closeAndFocus(neighbour ? readKey(neighbour) : null);
  };
  const undo = (change: Reversible) => {
    if (change.kind === "removed") {
      const next = [...items.slice(0, change.index), change.item, ...items.slice(change.index)];
      onChange(next);
      setOpen(identify(next)[change.index]);
      return;
    }
    const { type, default: value, defaultValue, defaultSyntax } = change.before;
    const restore = (item: Declaration) => updateDeclaration(noun, item, { type, default: value, defaultValue, defaultSyntax });
    if (change.id === "new") setDraft(current => current && restore(current));
    else onChange(items.map((item, position) => ids[position] === change.id ? restore(item) : item));
  };

  return <section className="wf-declarations" aria-label={plural[0].toUpperCase() + plural.slice(1)} data-panel-open={showsPanel || undefined}>
    <div ref={list} className="wf-declaration-list">
      <div className="wf-declaration-list-head">
        <p className="wf-muted">{description}</p>
        {readOnly ? null : <StudioButton data-add-declaration="" disabled={open === "new"} onClick={() => { setDraft(draft ?? newDraft()); setOpen("new"); }}>
          <Plus size={14} aria-hidden="true" />Add {noun}</StudioButton>}
      </div>
      {items.length === 0 ? <p className="wf-muted">No {plural} yet.</p>
        : <DeclarationTable noun={noun} items={items} ids={ids} options={options} warnings={warnings} selectedId={open} onOpen={setOpen} />}
    </div>
    {!showsPanel ? null : selected ? <DeclarationPanel key={open} title={readName(selected) || `Unnamed ${noun}`} readOnly={readOnly} onClose={close}>
      <CommittedName value={readName(selected)} validate={name => validateName(name, selected)} onCommit={name => {
        const oldName = readName(selected);
        change(ids[index], selected)({ name });
        scope?.onVariableRenamed?.(scope.scopeId, readKey(selected), oldName, name);
      }} />
      <DeclarationFields noun={noun} item={selected} options={options} onChange={change(ids[index], selected)} />
      {scope ? <VariableUses scope={scope} referenceKey={readKey(selected)} name={readName(selected)} /> : null}
      {readOnly ? null : <div className="wf-declaration-actions">
        <StudioButton onClick={() => remove(selected)}><Trash2 size={14} aria-hidden="true" />Delete {noun}</StudioButton>
      </div>}
    </DeclarationPanel> : <DeclarationPanel key="new" title={`New ${noun}`} readOnly={false} onClose={close}>
      <NewDeclarationForm noun={noun} item={draft ?? newDraft()} options={options} validateName={validateName} onChange={changeDraft} onAdd={add} />
    </DeclarationPanel>}
    {!reversible || isSettled || readOnly ? null : <ReversibleNotice reversible={reversible} onUndo={undo} onDismiss={() => setReversible(null)} />}
  </section>;
}

function DeclarationTable({ noun, items, ids, options, warnings, selectedId, onOpen }: {
  noun: DeclarationNoun;
  items: Declaration[];
  ids: string[];
  options: DeclarationOptions;
  warnings?: Map<string, string>;
  selectedId: string | null;
  onOpen(id: string): void;
}) {
  return <StudioTableContainer>
    <table className="studio-table wf-declaration-table">
      <thead><tr>
        <th scope="col">Name</th>
        <th scope="col">Type</th>
        {noun === "output" ? null : <th scope="col">Default</th>}
        {noun === "input" ? <th scope="col">Required</th> : null}
      </tr></thead>
      <tbody>{items.map((item, index) => {
        const id = ids[index];
        const storage = readStringField(item, storageDriverKeys);
        const summary = summarizeDefault(noun, item, options);
        const warning = warnings?.get(readKey(item));
        return <tr key={id} data-declaration-key={id} aria-current={id === selectedId || undefined} {...studioRowInteraction<HTMLTableRowElement>(() => onOpen(id))}>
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

function VariableUses({ scope: { scopeId, uses }, referenceKey, name }: { scope: VariableScope; referenceKey: string; name: string }) {
  // Undefined until the server has answered, null when it didn't check the scripts.
  const [scripts, setScripts] = useState<VariableUse[] | null>();
  useEffect(() => {
    let cancelled = false;
    // The graph changes with every key the author types.
    const timer = setTimeout(() => void uses.scripts(scopeId, referenceKey, name).then(found => { if (!cancelled) setScripts(found); }), 300);
    return () => { cancelled = true; clearTimeout(timer); };
  }, [uses, scopeId, referenceKey, name]);
  const names = uses.describe([...uses.bound(scopeId, referenceKey), ...scripts ?? []]);
  return <div className="wf-declaration-uses">
    <h4>Used in</h4>
    {names.length > 0 ? <ul>{names.map(use => <li key={use}>{use}</li>)}</ul>
      : <p className="wf-muted">{scripts === undefined ? "Checking the scripts…" : scripts ? "No step uses this variable yet." : "No input or output uses this variable."}</p>}
    {scripts === null ? <p className="wf-muted">{scriptsNotChecked}</p> : null}
  </div>;
}

const scriptsNotChecked = "Scripts were not checked.";

function ReversibleNotice({ reversible, onUndo, onDismiss }: {
  reversible: Reversible;
  onUndo(change: Reversible): void;
  onDismiss(): void;
}) {
  if (reversible.kind === "default-cleared") {
    const name = readName(reversible.before);
    return <StudioActionNotice key={reversible.id} message={`Cleared the default${name ? ` of ${name}` : ""}, because it doesn't fit the new type.`}
      actionLabel="Undo" onAction={() => onUndo(reversible)} onDismiss={onDismiss} />;
  }
  const { item, usedIn } = reversible;
  const uses = usedIn?.names ?? [];
  const message = [`Deleted ${readName(item)}.`, uses.length ? `Still used in: ${uses.join(", ")}.` : "", usedIn?.scriptsChecked === false ? scriptsNotChecked : ""].filter(Boolean).join(" ");
  // What still needs the variable is worth the time to read it, also when the server takes long to tell.
  const isWorthTime = uses.length > 0 || (usedIn !== null && usedIn.scriptsChecked === undefined);
  return <StudioActionNotice key={readKey(item)} message={message} actionLabel="Undo" durationMs={isWorthTime ? 60_000 : undefined}
    onAction={() => onUndo(reversible)} onDismiss={onDismiss} />;
}
