import { StudioField } from "@elsa-workflows/studio-ui";
import type { StudioExpressionEditorProps } from "@elsa-workflows/studio-sdk";
import { readArgumentType } from "../workflow-model/workflowProperties";
import type { VisibleVariableView } from "../workflow-model/workflowTypes";
import { useWorkflowReferenceAuthoring } from "../expressions/workflowReferenceAuthoring";
import { indexVariableDeclarations, makeVariableReference, readVariableReference, referencedVariableKey, variableKey } from "./scopedVariables";
import { convertibleValue } from "./variableCreation";
import { VariablePicker } from "./VariablePicker";

/** Edits an input value that is a variable. */
export function VariableReferenceEditor({ descriptor, value: reference, disabled, onChange }: StudioExpressionEditorProps) {
  const authoring = useWorkflowReferenceAuthoring();
  const label = descriptor.displayName || descriptor.name;
  if (!authoring) {
    return <StudioField label={label}><p className="wf-variable-picker-note">Variable authoring context is unavailable. The current reference is preserved.</p></StudioField>;
  }

  const declarations = indexVariableDeclarations(authoring.workflowState);
  const value = convertibleValue(descriptor.typeName, descriptor.collectionKind);
  const visible = authoring.visibleVariables.map(variable => {
    const declaration = declarations.get(variableKey(variable.referenceKey, variable.scopeId));
    return declaration ? { ...variable, type: readArgumentType(declaration) } : { ...variable, type: undefined };
  });
  const fits = ({ type }: VisibleVariableView) => type !== undefined && value.fits(type);

  const current = readVariableReference(reference);
  const currentKey = referencedVariableKey(current);
  const unfit = visible.filter(variable => !fits(variable));
  const isUnfit = unfit.some(variable => variableKey(variable.referenceKey, variable.scopeId) === currentKey);
  const currentName = declarations.get(currentKey)?.name;

  return <VariablePicker label={label} variables={visible.filter(fits)} unfit={unfit} value={value}
    status={authoring.status} retry={authoring.retry} selected={currentKey} disabled={disabled}
    unlistedLabel={currentName && `${currentName}${isUnfit ? " (type does not fit)" : authoring.status === "ready" ? " (not visible from this scope)" : ""}`}
    onSelect={picked => { if (picked) onChange(makeVariableReference(picked.referenceKey, picked.scopeId)); }} />;
}
