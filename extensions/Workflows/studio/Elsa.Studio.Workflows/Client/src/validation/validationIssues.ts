import type { StudioEditorIssue } from "@elsa-workflows/studio-ui";
import type { ValidationError } from "../workflow-model/workflowTypes";
import { isWarningSeverity } from "../publishing/publicationReview";
import type { ValidationActivityLabels } from "./validationActivityLabels";
import { parseValidationErrorPath, STRUCTURAL_NO_START_TYPE, STRUCTURAL_START_TRIGGER_TYPE, validationHint } from "./validationDiagnostics";

/** Turns the findings on a draft into the issues that the editor page lists. */
export function toEditorIssues(errors: readonly ValidationError[], { activityLabels, onSelectNode, onSetAsStartNode }: {
  activityLabels: ValidationActivityLabels;
  onSelectNode(nodeId: string, path?: string): void;
  /** Present on a canvas that has a start activity. */
  onSetAsStartNode?(nodeId: string): void;
}): StudioEditorIssue[] {
  return errors.map((error, index) => {
    const path = parseValidationErrorPath(error.path);
    const { nodeId } = path;
    const startFixes = error.type === STRUCTURAL_START_TRIGGER_TYPE || error.type === STRUCTURAL_NO_START_TYPE;
    return {
      id: `${index}:${error.path ?? ""}`,
      message: error.message ?? "This workflow has a problem.",
      tone: isWarningSeverity(error.severity) ? "warning" : undefined,
      detail: [formatLocation(path, activityLabels), validationHint(error)].filter(Boolean).join(". ") || undefined,
      onSelect: nodeId ? () => onSelectNode(nodeId, error.path ?? undefined) : undefined,
      fix: nodeId && startFixes && onSetAsStartNode ? { label: "Set as start", onFix: () => onSetAsStartNode(nodeId) } : undefined
    };
  });
}

function formatLocation(path: ReturnType<typeof parseValidationErrorPath>, activityLabels: ValidationActivityLabels) {
  const place = path.isWorkflowScope ? "Workflow" : path.nodeId ? activityLabels.labelFor(path.nodeId) ?? path.nodeId : null;
  const member = path.referenceKey && path.bag === "inputs"
    ? activityLabels.inputLabelFor(path.nodeId ?? undefined, path.referenceKey) ?? path.referenceKey
    : path.referenceKey;
  return [place, member].filter(Boolean).join(", ");
}
