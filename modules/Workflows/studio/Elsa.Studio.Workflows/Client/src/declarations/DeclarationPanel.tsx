import { useEffect, useId, useRef, useState, type ReactNode } from "react";
import { X } from "lucide-react";
import { StudioButton, StudioField, StudioIconButton } from "@elsa-workflows/studio-ui";
import { memoryOnlyNote } from "../activity-definitions/contract/activityContractAuthoring";
import { readArgumentType, readStringField, storageDriverKeys } from "../workflow-model/workflowProperties";
import { changeType, readName, type Declaration, type DeclarationNoun } from "./declarations";
import { InputDefaultField, VariableDefaultField } from "./DefaultFields";
import { TypeField } from "./TypeField";
import type { DeclarationOptions } from "./useDeclarationOptions";

/** A change to the declaration. `defaultCleared` tells that a new type dropped its default. */
export type ChangeDeclaration = (patch: Declaration, defaultCleared?: boolean) => void;

/** The settings of one declaration, beside the list or in place of it where there is little room. */
export function DeclarationPanel({ title, readOnly, onClose, children }: {
  title: string;
  readOnly: boolean;
  onClose(): void;
  children: ReactNode;
}) {
  const heading = useId();
  const panel = useRef<HTMLElement>(null);
  useEffect(() => {
    (panel.current?.querySelector<HTMLElement>("input:not(:disabled)") ?? panel.current)?.focus();
  }, []);
  return <section ref={panel} className="wf-declaration-panel" aria-labelledby={heading} tabIndex={-1} onKeyDown={event => {
    if (event.key !== "Escape" || event.defaultPrevented) return;
    event.preventDefault();
    onClose();
  }}>
    <header>
      <h3 id={heading}>{title}</h3>
      <StudioIconButton variant="ghost" aria-label="Close" onClick={onClose}><X size={16} /></StudioIconButton>
    </header>
    <fieldset disabled={readOnly}>{children}</fieldset>
  </section>;
}

/** The name is saved when the author leaves the field, so a half-typed name never reaches the steps that use it. */
export function CommittedName({ value, validate, onCommit }: {
  value: string;
  validate(name: string): string | undefined;
  onCommit(name: string): void;
}) {
  const [draft, setDraft] = useState<string | null>(null);
  const [error, setError] = useState<string>();
  const commit = () => {
    if (draft === null) return;
    const name = draft.trim();
    const problem = validate(name);
    setError(problem);
    if (problem) return;
    setDraft(null);
    if (name !== value) onCommit(name);
  };
  // Leaving the view removes the field without a blur.
  const commitLatest = useRef(commit);
  commitLatest.current = commit;
  useEffect(() => () => commitLatest.current(), []);
  return <StudioField label="Name" error={error} errorRole="alert">
    <input value={draft ?? value} autoComplete="off" spellCheck={false}
      onChange={event => { setDraft(event.target.value); setError(undefined); }}
      onBlur={commit}
      onKeyDown={event => {
        if (event.key === "Enter") commit();
        else if (event.key === "Escape" && draft !== null) {
          event.preventDefault();
          setDraft(null);
          setError(undefined);
        }
      }} />
  </StudioField>;
}

export function DeclarationFields({ noun, item, options, onChange }: {
  noun: DeclarationNoun;
  item: Declaration;
  options: DeclarationOptions;
  onChange: ChangeDeclaration;
}) {
  const type = readArgumentType(item);
  return <>
    <TypeField type={type} options={options} onChange={next => {
      const { patch, defaultCleared } = changeType(noun, item, next, options);
      onChange(patch, defaultCleared);
    }} />
    {noun === "output" ? null : <div className="wf-declaration-default" data-declaration-default="">
      {noun === "input" ? <InputDefaultField item={item} options={options} onChange={onChange} /> : <VariableDefaultField item={item} options={options} onChange={onChange} />}
    </div>}
    {noun === "input" ? <>
      <StudioField label="Required"><input type="checkbox" checked={item.isRequired === true} onChange={event => onChange({ isRequired: event.target.checked })} /></StudioField>
      <StudioField label="Sensitive" description="Runs never record this input, and run details hide it. A workflow output that you copy it to is still shown.">
        <input type="checkbox" checked={item.isSensitive === true} onChange={event => onChange({ isSensitive: event.target.checked })} />
      </StudioField>
    </> : null}
    <StorageField noun={noun} item={item} alias={type.alias} options={options} onChange={onChange} />
  </>;
}

function StorageField({ noun, item, alias, options, onChange }: {
  noun: DeclarationNoun;
  item: Declaration;
  alias: string;
  options: DeclarationOptions;
  onChange: ChangeDeclaration;
}) {
  const value = readStringField(item, storageDriverKeys);
  const choices = options.storageFor(alias);
  const empty = options.storageStatus === "loading" ? "Loading storage…" : options.storageStatus === "unavailable" ? "Storage unavailable"
    : choices.length === 0 ? "No compatible storage" : "Default";
  return <StudioField label="Storage" description={memoryOnlyNote(value, noun === "output" ? "output" : "input")}>
    <select value={value} disabled={choices.length === 0} onChange={event => onChange({ storageDriverType: event.target.value || null })}>
      <option value="">{empty}</option>
      {value && !choices.some(choice => choice.value === value) ? <option value={value} disabled>{value} (unresolved)</option> : null}
      {choices.map(choice => <option key={choice.value} value={choice.value}>{choice.label}</option>)}
    </select>
  </StudioField>;
}

/** Adds one declaration after another: Enter adds it and the form is ready for the next name. */
export function NewDeclarationForm({ noun, item, options, validateName, onChange, onAdd }: {
  noun: DeclarationNoun;
  item: Declaration;
  options: DeclarationOptions;
  validateName(name: string): string | undefined;
  onChange: ChangeDeclaration;
  onAdd(): void;
}) {
  const form = useRef<HTMLFormElement>(null);
  const [error, setError] = useState<string>();
  const [added, setAdded] = useState("");
  const name = readName(item);
  return <form ref={form} noValidate onSubmit={event => {
    event.preventDefault();
    const problem = validateName(name.trim());
    setError(problem);
    // The default shows its own problem.
    const invalidDefault = problem ? null : form.current?.querySelector<HTMLElement>("[data-declaration-default] [aria-invalid='true']");
    if (!problem && !invalidDefault) {
      onAdd();
      setAdded(name.trim());
    }
    (invalidDefault ?? form.current?.querySelector("input"))?.focus();
  }}>
    <StudioField label="Name" error={error} errorRole="alert">
      <input value={name} autoComplete="off" spellCheck={false} onChange={event => { onChange({ name: event.target.value }); setError(undefined); }} />
    </StudioField>
    <DeclarationFields noun={noun} item={item} options={options} onChange={onChange} />
    <div className="wf-declaration-actions">
      <StudioButton type="submit" variant="primary">Add {noun}</StudioButton>
      <span role="status" className="wf-muted">{added && !name && !error ? `Added ${added}. Type the next name, or close.` : ""}</span>
    </div>
  </form>;
}
