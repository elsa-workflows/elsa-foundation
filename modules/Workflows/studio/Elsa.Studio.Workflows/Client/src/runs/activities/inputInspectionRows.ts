import type { StudioActivityInputDescriptor } from "@elsa-workflows/studio-sdk";
import type {
  ActivityExecutionInspectionValueSnapshot,
  WorkflowExecutableAuthoredInput,
  WorkflowExecutableInputBinding
} from "../../workflow-model/workflowTypes";
import { runtimeValueTypeLabel } from "./runtimeValueFormatting";
import { isMaskedInput } from "../../activity-properties/maskedInput";

export function readDeclaredActivityInputs(inputs: unknown[] | undefined): StudioActivityInputDescriptor[] {
  return (inputs ?? []).filter((input): input is StudioActivityInputDescriptor => {
    if (!input || typeof input !== "object") return false;
    const record = input as Record<string, unknown>;
    return typeof record.name === "string" && typeof record.typeName === "string";
  });
}

/** Rendering and background preparation must enforce the same effective sensitivity. */
export function inputRuntimeSnapshot(row: InputInspectionRow) {
  const latest = row.latestEvaluation;
  const sensitive = row.declaration && isMaskedInput(row.declaration) || row.authoredSource?.isSensitive || row.compiledBinding?.isSensitive;
  return latest && sensitive && !latest.isSensitive ? { ...latest, isSensitive: true } : latest;
}

export type InputInspectionState =
  | "missingDeclaration"
  | "missingAuthoredSource"
  | "missingCompiledBinding"
  | "noEvaluation"
  | "orphanEvidence"
  | "compiledOnly"
  | "sourceUnavailable"
  | "duplicateKey"
  | "legacyIdentity"
  | "redacted"
  | "permissionHidden"
  | "unavailable";

export interface InputInspectionRow {
  rowKey: string;
  inputKey?: string;
  name: string;
  declaredType?: string;
  declaration?: StudioActivityInputDescriptor;
  authoredSource?: WorkflowExecutableAuthoredInput;
  compiledBinding?: WorkflowExecutableInputBinding;
  evaluations: ActivityExecutionInspectionValueSnapshot[];
  latestEvaluation?: ActivityExecutionInspectionValueSnapshot;
  states: InputInspectionState[];
}

export interface BuildInputInspectionRowsOptions {
  declarations?: StudioActivityInputDescriptor[];
  authoredSources?: WorkflowExecutableAuthoredInput[];
  compiledBindings?: WorkflowExecutableInputBinding[];
  evaluations?: ActivityExecutionInspectionValueSnapshot[];
  authoredSourceAccess?: string | null;
}

interface InputBucket {
  inputKey: string;
  declarations: StudioActivityInputDescriptor[];
  authoredSources: WorkflowExecutableAuthoredInput[];
  compiledBindings: WorkflowExecutableInputBinding[];
  evaluations: ActivityExecutionInspectionValueSnapshot[];
}

/**
 * Correlates records by the stable activity input ReferenceKey. A declaration or binding without one
 * gets its own row; display names are never a join key.
 */
export function buildInputInspectionRows({
  declarations = [],
  authoredSources = [],
  compiledBindings = [],
  evaluations = [],
  authoredSourceAccess
}: BuildInputInspectionRowsOptions): InputInspectionRow[] {
  const buckets = new Map<string, InputBucket>();
  const legacyRows: InputInspectionRow[] = [];
  let legacyIndex = 0;

  const bucketFor = (inputKey: string) => {
    let bucket = buckets.get(inputKey);
    if (!bucket) {
      bucket = { inputKey, declarations: [], authoredSources: [], compiledBindings: [], evaluations: [] };
      buckets.set(inputKey, bucket);
    }
    return bucket;
  };

  for (const declaration of declarations) {
    const inputKey = normalizeKey(declaration.referenceKey);
    if (inputKey) bucketFor(inputKey).declarations.push(declaration);
    else legacyRows.push(legacyRow(`declaration:${legacyIndex++}`, declaration.displayName || declaration.name, declaration.typeName, { declaration }));
  }

  for (const source of authoredSources) {
    const inputKey = normalizeKey(source.inputKey);
    if (inputKey) bucketFor(inputKey).authoredSources.push(source);
    else legacyRows.push(legacyRow(`source:${legacyIndex++}`, "Unknown input", undefined, { authoredSource: source }));
  }

  for (const binding of compiledBindings) {
    const inputKey = normalizeKey(binding.inputKey);
    if (inputKey) bucketFor(inputKey).compiledBindings.push(binding);
    else legacyRows.push(legacyRow(`binding:${legacyIndex++}`, binding.inputName || "Unknown input", undefined, { compiledBinding: binding }));
  }

  for (const evaluation of evaluations) {
    const inputKey = normalizeKey(evaluation.inputKey);
    if (inputKey) bucketFor(inputKey).evaluations.push(evaluation);
  }

  const rows: InputInspectionRow[] = [];
  for (const bucket of buckets.values()) {
    const duplicateCount = Math.max(bucket.declarations.length, bucket.authoredSources.length, bucket.compiledBindings.length, 1);
    const orderedEvaluations = orderEvaluations(bucket.evaluations);
    for (let index = 0; index < duplicateCount; index++) {
      const declaration = bucket.declarations[index];
      const authoredSource = bucket.authoredSources[index];
      const compiledBinding = bucket.compiledBindings[index];
      const primary = index === 0;
      const rowEvaluations = primary ? orderedEvaluations : [];
      const latestEvaluation = rowEvaluations.at(-1);
      const states = deriveStates({
        declaration,
        authoredSource,
        compiledBinding,
        evaluations: rowEvaluations,
        hasDuplicate: duplicateCount > 1,
        authoredSourceAccess
      });

      rows.push({
        rowKey: index === 0 ? bucket.inputKey : `${bucket.inputKey}:duplicate:${index}`,
        inputKey: bucket.inputKey,
        name: declaration?.displayName || declaration?.name || compiledBinding?.inputName || latestEvaluation?.name || bucket.inputKey,
        declaredType: declaration?.typeName || runtimeType(latestEvaluation),
        declaration,
        authoredSource,
        compiledBinding,
        evaluations: rowEvaluations,
        latestEvaluation,
        states
      });
    }
  }

  return [...rows, ...legacyRows];
}

function legacyRow(
  rowKey: string,
  name: string,
  declaredType: string | undefined,
  values: Partial<InputInspectionRow>
): InputInspectionRow {
  return {
    rowKey: `legacy:${rowKey}`,
    name,
    declaredType,
    evaluations: [],
    ...values,
    states: uniqueStates(["legacyIdentity", ...(values.states ?? [])])
  };
}

function deriveStates({
  declaration,
  authoredSource,
  compiledBinding,
  evaluations,
  hasDuplicate,
  authoredSourceAccess
}: {
  declaration?: StudioActivityInputDescriptor;
  authoredSource?: WorkflowExecutableAuthoredInput;
  compiledBinding?: WorkflowExecutableInputBinding;
  evaluations: ActivityExecutionInspectionValueSnapshot[];
  hasDuplicate: boolean;
  authoredSourceAccess?: string | null;
}): InputInspectionState[] {
  const states: InputInspectionState[] = [];
  if (!declaration) states.push("missingDeclaration");
  if (!authoredSource) states.push("missingAuthoredSource");
  if (!compiledBinding) states.push("missingCompiledBinding");
  if (!authoredSource && compiledBinding) states.push("compiledOnly");
  if (evaluations.length === 0) states.push("noEvaluation");
  if (evaluations.length > 0 && !declaration && !authoredSource && !compiledBinding) states.push("orphanEvidence");
  if (hasDuplicate) states.push("duplicateKey");

  const sourceAccess = authoredSourceAccess?.toLowerCase();
  if (!authoredSource && sourceAccess && sourceAccess !== "visible" && sourceAccess !== "allowed") {
    states.push("sourceUnavailable");
    if (sourceAccess === "redacted") states.push("redacted");
    if (sourceAccess === "unavailable") states.push("unavailable");
    if (sourceAccess === "permissionhidden" || sourceAccess === "permission-hidden") states.push("permissionHidden");
  }

  states.push(...evaluationStates(evaluations));
  return uniqueStates(states);
}

function evaluationStates(evaluations: ActivityExecutionInspectionValueSnapshot[]): InputInspectionState[] {
  return evaluations.flatMap(({ accessState }) => accessState === "redacted" || accessState === "unavailable" ? [accessState] : []);
}

function orderEvaluations(evaluations: ActivityExecutionInspectionValueSnapshot[]) {
  return [...evaluations].sort((left, right) => Date.parse(left.capturedAt) - Date.parse(right.capturedAt));
}

function runtimeType(evaluation: ActivityExecutionInspectionValueSnapshot | undefined) {
  return runtimeValueTypeLabel(evaluation?.type);
}

function normalizeKey(value: string | null | undefined) {
  const key = value?.trim();
  return key || undefined;
}

function uniqueStates(states: InputInspectionState[]) {
  return [...new Set(states)];
}
