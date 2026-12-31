import type { ValidationError } from "../workflow-model/workflowTypes";

/** Designer-side structural fault types. Kept here, on the panel's own import path, so rendering a
 * fault does not pull the whole structural analyser into the eager bundles. */
export const STRUCTURAL_DANGLING_TYPE = "Structure/DisconnectedNode";
export const STRUCTURAL_NO_START_TYPE = "Structure/NoStartConnection";
/**
 * Advisory guidance for start-capable activities with an incoming edge outside the selected start.
 * Actual start registration depends on the provider, so only a backend Placement refusal is an error.
 */
export const STRUCTURAL_START_TRIGGER_TYPE = "Structure/StartTriggerNotStart";
/** An input holds something that can't be saved yet, such as invalid JSON. Only the open editor knows it. */
export const UNSAVED_INPUT_TYPE = "Studio/UnsavedInput";
export const START_TRIGGER_PLACEMENT_TYPE = "workflow.trigger.placement";

/**
 * Draft validation diagnostics, focused on the scoped-variable repair surface (ADR-0027).
 *
 * Invalid scoped references surface as backend `ValidationError`s of type
 * `Expressions/UnresolvedVariable` ("...is not visible from this activity's scope") through the
 * normal draft-validation results the Studio already consumes (`WorkflowDraft.validationErrors`).
 * Copy/import remapping is handled backend-side; the Studio lists the resulting invalid references
 * so the author can navigate to the offending input and re-pick a variable deliberately — it never
 * auto-retargets by name.
 */

// The backend serializes ValidationError.Type as `type`; `code` is tolerated for older payloads.
export function errorType(error: ValidationError): string {
  return String(error.type ?? error.code ?? "");
}

/** Suggestions are keyed to stable diagnostic codes and never change the authored binding. */
export function validationHint(error: ValidationError): string | null {
  const type = errorType(error);
  switch (type) {
    case "InputOutput/MissingRequired":
      return "Set a value for this required input.";
    case "Expressions/UnresolvedVariable":
      return "Choose a variable that is visible from this activity’s scope.";
    case "Structure/DisconnectedNode":
      return "Connect this activity to the workflow or remove it if it is not needed.";
    case "Structure/NoStartConnection":
      return "Connect this activity to the workflow start, or make it the start activity.";
    case "Structure/StartTriggerNotStart":
      return "Make this start-trigger activity the workflow’s start activity.";
    case UNSAVED_INPUT_TYPE:
      return "Correct or remove it. Until then the last saved value stays in use.";
    case "VF-ACT-003":
      return "Review this input’s binding and ensure it has exactly one value.";
    default:
      return type.startsWith("ValueConversion/")
        ? "Review the Conversion setting against the source and target types. Auto is suitable for compatible values; use JSON conversion only when the source is declared as JSON content."
        : null;
  }
}

export interface ParsedValidationPath {
  // Authored node id the concern is bound to, or null for a workflow-scope ($workflow) concern.
  nodeId: string | null;
  isWorkflowScope: boolean;
  // The argument bag the reference lives in, when the path carries one.
  bag: "inputs" | "outputs" | "variables" | null;
  // The input/output reference key or variable name suffix, when present.
  referenceKey: string | null;
}

/**
 * Parses a backend validation `Path` (slash-delimited with an optional input/output/variable
 * suffix). Examples: `{nodeId}`, `{nodeId}/inputs/{key}`, `$workflow/variables/{name}`, `$workflow`.
 */
export function parseValidationErrorPath(path: string | null | undefined): ParsedValidationPath {
  const segments = String(path ?? "").trim().split("/").filter(Boolean);
  const [head, bag, ...rest] = segments;
  const isWorkflowScope = head === "$workflow";
  const knownBag = bag === "inputs" || bag === "outputs" || bag === "variables" ? bag : null;
  return {
    nodeId: !head || isWorkflowScope ? null : head,
    isWorkflowScope,
    bag: knownBag,
    referenceKey: rest.length > 0 ? rest.join("/") : null
  };
}
