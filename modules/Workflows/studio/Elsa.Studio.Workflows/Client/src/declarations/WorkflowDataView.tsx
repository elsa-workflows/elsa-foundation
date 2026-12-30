import type { StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import { isPlainRecord } from "../workflow-model/workflowProperties";
import type { VariableDefinition, WorkflowDefinitionState } from "../workflow-model/workflowTypes";
import type { DeclarationNoun } from "./declarations";
import { DeclarationsEditor } from "./DeclarationsEditor";
import { useDeclarationOptions, type DeclarationOptions } from "./useDeclarationOptions";

type WorkflowDataSection = "variables" | "inputs" | "outputs";

const sections: Record<WorkflowDataSection, { noun: DeclarationNoun; description: string }> = {
  variables: { noun: "variable", description: "Values that the steps of this workflow can read and change." },
  inputs: { noun: "input", description: "Values that this workflow receives when it starts." },
  outputs: { noun: "output", description: "Values that this workflow returns when it finishes." }
};

/** The declarations of a workflow. Changes go through the draft's save and undo path. */
export function WorkflowDataView({ section, state, options, readOnly, onStateChange }: {
  section: WorkflowDataSection;
  state: WorkflowDefinitionState;
  /** Loaded once for all sections, so that opening one does not wait for the types again. */
  options: DeclarationOptions;
  readOnly: boolean;
  onStateChange(producer: (state: WorkflowDefinitionState) => WorkflowDefinitionState): void;
}) {
  return <div className="wf-data-view">
    <DeclarationsEditor {...sections[section]} items={(state[section] ?? []).filter(isPlainRecord)} options={options} readOnly={readOnly}
      onChange={next => onStateChange(current => ({ ...current, [section]: next }))} />
  </div>;
}

/** The variables that something other than a workflow declares. It loads the types itself. */
export function ScopedVariablesEditor({ context, variables, onChange, ...rest }: {
  context: StudioEndpointContext;
  variables: unknown[];
  description: string;
  readOnly?: boolean;
  warnings?: Map<string, string>;
  reveal?: { index: number };
  onChange(next: VariableDefinition[]): void;
}) {
  return <DeclarationsEditor {...rest} noun="variable" items={variables.filter(isPlainRecord)} options={useDeclarationOptions(context)}
    onChange={next => onChange(next as VariableDefinition[])} />;
}
