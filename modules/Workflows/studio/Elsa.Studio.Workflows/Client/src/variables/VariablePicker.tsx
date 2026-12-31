import { useState } from "react";
import { describeType } from "../declarations/declarations";
import { SearchablePicker, type PickerChoice } from "../shared/SearchablePicker";
import type { ScopedVariableAnalysisStatus } from "../workflow-model/workflowDesignApi";
import { createVariable } from "../workflow-model/workflowProperties";
import type { VisibleVariableView } from "../workflow-model/workflowTypes";
import { formatArgumentType } from "../expressions/workflowReferenceAuthoring";
import { readReferenceKey, variableKey, WORKFLOW_SCOPE_ID } from "./scopedVariables";
import { useVariableCreation, variableTypeFor, type VariableValue } from "./variableCreation";

export interface PickedVariable {
  referenceKey: string;
  scopeId: string;
  name: string;
}

const newVariable = "new-variable";
const noVariable = "";
const isSameName = (one: string, other: string) => one.toLowerCase() === other.toLowerCase();

/**
 * Chooses a variable that is visible from the selected step (ADR-0027), or declares a new one by typing its name.
 * A chosen variable that is not offered stays the choice until the author picks another, and says why it is not.
 */
export function VariablePicker({ label, labelledBy, describedBy, variables, unfit = [], takenNames = [], value, status, retry, selected, onSelect, clearLabel, disabled = false, unlistedLabel, emptyLabel }: {
  label: string;
  labelledBy?: string;
  describedBy?: string;
  variables: VisibleVariableView[];
  /** Visible variables that can't be chosen here, because their type doesn't fit. */
  unfit?: VisibleVariableView[];
  /** Names of visible variables that are not listed, which a new variable can't have either. */
  takenNames?: string[];
  /** What the variable is for; decides the type of a new one. Without it, any type will do. */
  value?: VariableValue;
  status: ScopedVariableAnalysisStatus;
  retry?: () => void;
  /** The key of the chosen variable, or empty. */
  selected: string;
  onSelect(variable: PickedVariable | null): void;
  /** Names the choice for no variable, where the author can go back to that. */
  clearLabel?: string;
  disabled?: boolean;
  /** The text of a chosen variable that is not among the variables; its key by default. */
  unlistedLabel?: string;
  /** The note when there is nothing to choose. */
  emptyLabel?: string;
}) {
  const creation = useVariableCreation();
  const [created, setCreated] = useState<{ key: string; name: string; type: string } | null>(null);
  const isCreated = created !== null && created.key === selected;
  const newType = creation && variableTypeFor(value, creation.options);
  const newTypeLabel = newType && describeType(newType, creation.options);
  const key = (variable: VisibleVariableView) => variableKey(variable.referenceKey, variable.scopeId);
  const chosen = variables.find(variable => key(variable) === selected);
  const text = selected === noVariable ? clearLabel ?? "Choose a variable"
    : chosen?.name ?? (isCreated ? created.name
      : unlistedLabel ?? `${readReferenceKey(selected)}${status === "ready" ? " (not visible from this scope)" : ""}`);

  const isTaken = (name: string) => [...creation?.names ?? [], ...takenNames, ...[...variables, ...unfit].map(variable => variable.name)].some(taken => isSameName(taken, name));
  // The first choice is the one that Enter takes: the variable the author may be typing the name of, or else a new one.
  const choicesFor = (search: string): PickerChoice[] => {
    const found = variables.filter(variable => variable.name.toLowerCase().includes(search.toLowerCase()));
    const startsWithSearch = (variable: VisibleVariableView) => variable.name.toLowerCase().startsWith(search.toLowerCase());
    const toChoice = (variable: VisibleVariableView) => ({
      value: key(variable),
      label: variable.name,
      detail: [variable.type && (creation ? describeType(variable.type, creation.options) : formatArgumentType(variable.type)), variable.isWorkflowScope ? null : "container"].filter(Boolean).join(" · ")
    });
    return [
      ...clearLabel && selected && !search ? [{ value: noVariable, label: clearLabel }] : [],
      ...found.filter(variable => isSameName(variable.name, search)).map(toChoice),
      ...found.filter(variable => startsWithSearch(variable) && !isSameName(variable.name, search)).map(toChoice),
      ...newTypeLabel && search && !isTaken(search) ? [{ value: newVariable, label: `New variable “${search}”`, detail: newTypeLabel }] : [],
      ...found.filter(variable => !startsWithSearch(variable)).map(toChoice)
    ];
  };
  const noteFor = (search: string) => {
    if (search) {
      if (choicesFor(search).length > 0) return null;
      const other = unfit.find(variable => isSameName(variable.name, search));
      if (other) return `${other.name} has another type, so it doesn't fit here.`;
      return newType && isTaken(search) ? "That name is taken by a variable that can't be chosen here." : "No variable with that name.";
    }
    return [
      variables.length + unfit.length === 0 ? "No variables yet." : null,
      unfit.length === 1 ? "1 variable has another type." : unfit.length > 1 ? `${unfit.length} variables have another type.` : null,
      newType ? "Type a name to create one." : null
    ].filter(Boolean).join(" ") || null;
  };

  return <div className="wf-variable-picker">
    <SearchablePicker label={label} labelledBy={labelledBy} describedBy={describedBy} text={text} dialogLabel="Choose a variable"
      searchLabel={newType ? "Find, or type a new name" : "Find a variable"} listLabel="Variables" value={selected}
      disabled={disabled || status === "error" || status === "unavailable"} busy={status === "loading"}
      choicesFor={choicesFor} noteFor={noteFor}
      onChoose={(choice, search) => {
        const variable = variables.find(candidate => key(candidate) === choice.value);
        if (variable) onSelect({ referenceKey: variable.referenceKey, scopeId: variable.scopeId, name: variable.name });
        else if (choice.value === noVariable) onSelect(null);
        else if (creation && newType && newTypeLabel) {
          const declared = { ...createVariable({ name: search }), type: newType };
          creation.add(declared);
          setCreated({ key: variableKey(declared.referenceKey, WORKFLOW_SCOPE_ID), name: search, type: newTypeLabel });
          onSelect({ referenceKey: declared.referenceKey, scopeId: WORKFLOW_SCOPE_ID, name: search });
        }
      }} />
    {isCreated ? <p className="wf-variable-picker-note" role="status">Created {created.name} as {created.type}. Change its type or default in Variables.</p>
      : status === "loading" ? <p className="wf-variable-picker-note" role="status">Loading visible variables… The current variable is preserved.</p>
      : null}
    {status === "error" ? <div className="wf-variable-picker-error" role="alert">
      <span>Variable scope information could not be loaded. The current variable is preserved.</span>
      {retry ? <button type="button" onClick={retry}>Retry</button> : null}
    </div> : status === "unavailable" ? <p className="wf-variable-picker-note">Variable scope information is unavailable. The current variable is preserved.</p>
      : status === "ready" && variables.length === 0 && !newType ? <p className="wf-variable-picker-note">{emptyLabel ?? "No variables are visible here."}</p>
      : null}
  </div>;
}
