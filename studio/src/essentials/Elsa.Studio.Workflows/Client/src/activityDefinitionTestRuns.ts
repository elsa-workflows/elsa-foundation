import { typeAllowsNull } from "./typeNullability";
import type { StudioWorkflowRunInputEditorContribution } from "@elsa-workflows/studio-sdk";
import type { ActivityContractTypeCapability, ActivityInputContract } from "./activityDefinitionTypes";
import type {
  ActivityDraftTestRunInput,
  ActivityDraftTestRunView
} from "./api/publishing";
import {
  parseWorkflowRunInputs,
  type WorkflowRunInputContributionFailure
} from "./workflowRunInputs";
import type { WorkflowInput } from "./workflowTypes";
import { readArgumentType } from "./workflowProperties";

export type ActivityTestRunInputPresence = "Absent" | "Null" | "Value";
export type ActivityTestRunStage =
  | "accepted"
  | "waiting"
  | "running"
  | "suspended"
  | "completed"
  | "faulted"
  | "cancelled"
  | "validation-rejected"
  | "dispatch-rejected"
  | "dispatch-ambiguous"
  | "expired";

export interface ActivityTestRunInputDraft {
  presence: ActivityTestRunInputPresence;
  draft: string;
}

export interface ActivityTestRunInputParseResult {
  inputs: Record<string, ActivityDraftTestRunInput>;
  errors: Record<string, string>;
  contributionFailures?: Record<string, WorkflowRunInputContributionFailure>;
}

export function toWorkflowRunInput(input: ActivityInputContract): WorkflowInput {
  return {
    ...input,
    displayName: input.displayName?.trim() || input.name,
    description: input.description ?? "",
    category: input.category ?? "",
    uiHint: input.uiHint ?? "",
    storageDriverType: input.storageDriverKey || null,
    type: { ...readArgumentType({ type: input.type }), ...(typeof input.type.supportsNull === "boolean" ? { supportsNull: input.type.supportsNull } : {}) },
    isRequired: input.isRequired
  };
}

export function parseActivityTestRunInputs(
  contractInputs: ActivityInputContract[],
  drafts: Record<string, ActivityTestRunInputDraft>,
  editors: StudioWorkflowRunInputEditorContribution[] = [],
  fallbackInputKeys: ReadonlySet<string> = new Set(),
  types: readonly ActivityContractTypeCapability[] = []
): ActivityTestRunInputParseResult {
  const inputs: Record<string, ActivityDraftTestRunInput> = {};
  const errors: Record<string, string> = {};
  const contributionFailures: Record<string, WorkflowRunInputContributionFailure> = {};

  for (const contractInput of contractInputs) {
    const input = toWorkflowRunInput(contractInput);
    input.type = { ...input.type, supportsNull: typeAllowsNull(input.type, types) };
    const current = drafts[input.referenceKey] ?? { presence: "Absent", draft: "" };
    if (current.presence === "Absent") {
      if (input.isRequired) {
        errors[input.referenceKey] = `${input.displayName || input.name} is required.`;
      } else {
        inputs[input.referenceKey] = { state: "Absent" };
      }
      continue;
    }
    if (current.presence === "Null") {
      if (!typeAllowsNull(contractInput.type, types)) {
        errors[input.referenceKey] = `${input.displayName || input.name} does not allow null.`;
      } else {
        inputs[input.referenceKey] = { state: "Present", value: null };
      }
      continue;
    }

    const parsed = parseWorkflowRunInputs(
      [input],
      { [input.referenceKey]: current.draft },
      editors,
      fallbackInputKeys);
    if (parsed.errors[input.referenceKey]) {
      errors[input.referenceKey] = parsed.errors[input.referenceKey];
    } else if (Object.prototype.hasOwnProperty.call(parsed.values, input.name)) {
      inputs[input.referenceKey] = {
        state: "Present",
        value: parsed.values[input.name]
      };
    }
    if (parsed.contributionFailures?.[input.referenceKey]) {
      contributionFailures[input.referenceKey] = parsed.contributionFailures[input.referenceKey];
    }
  }

  return {
    inputs,
    errors,
    ...(Object.keys(contributionFailures).length > 0 ? { contributionFailures } : {})
  };
}

export function classifyActivityTestRun(
  view: ActivityDraftTestRunView,
  reconciledAfterAcceptance = false
): ActivityTestRunStage {
  const status = view.status.toLowerCase();
  if (isExpiredActivityTestRun(view)) return "expired";
  if (status === "validationrejected") return "validation-rejected";
  if (status === "dispatchrejected") return "dispatch-rejected";
  if (status === "completed" || status === "finished") return "completed";
  if (status === "faulted" || status === "failed") return "faulted";
  if (status === "cancelled" || status === "canceled") return "cancelled";
  if (view.commandDispatchStatus?.toLowerCase() === "acceptedbutfaulted") return "faulted";
  if (status === "dispatchambiguous") return "dispatch-ambiguous";
  if (status === "suspended") return "suspended";
  if (status === "running") return "running";
  if (status === "pending" || status === "scheduled" || status === "dispatchdeferred") return "waiting";
  if (status === "dispatchaccepted") {
    return reconciledAfterAcceptance ? "waiting" : "accepted";
  }
  return view.outerActivityExecutionId ? "running" : "waiting";
}

export function isTerminalActivityTestRun(stage: ActivityTestRunStage) {
  return stage === "completed" ||
    stage === "faulted" ||
    stage === "cancelled" ||
    stage === "validation-rejected" ||
    stage === "dispatch-rejected" ||
    stage === "expired";
}

export function isExpiredActivityTestRun(view: ActivityDraftTestRunView) {
  return view.expiration.sourceReferenceExpired &&
    !view.expiration.sourceReferenceRetained &&
    !view.expiration.evidenceRetained &&
    !view.expiration.runStillActive;
}

export function activityTestRunWorkbenchUrl(view: ActivityDraftTestRunView) {
  if (!view.workflowExecutionId?.trim()) return null;
  const base = `/workflows/instances/${encodeURIComponent(view.workflowExecutionId)}`;
  return view.outerActivityExecutionId
    ? `${base}?activityExecutionId=${encodeURIComponent(view.outerActivityExecutionId)}`
    : base;
}

export function activityTestRunWorkflowUrl(view: ActivityDraftTestRunView) {
  if (!hasInspectableActivityTestRunEvidence(view) || !view.workflowExecutionId?.trim()) return null;
  return `/workflows/instances/${encodeURIComponent(view.workflowExecutionId)}`;
}

export function activityTestRunActivityUrl(view: ActivityDraftTestRunView) {
  if (!view.outerActivityExecutionId || !activityTestRunWorkflowUrl(view)) return null;
  return activityTestRunWorkbenchUrl(view);
}

export function activityTestRunExecutableUrl(view: ActivityDraftTestRunView) {
  if (!hasInspectableActivityTestRunEvidence(view) || !view.artifactId?.trim()) return null;
  if (!view.sourceReferenceId || !view.expiration.sourceReferenceRetained || view.expiration.sourceReferenceExpired) return null;
  return `/workflows/executables/${encodeURIComponent(view.artifactId)}?ref=${encodeURIComponent(view.sourceReferenceId)}`;
}

export function shortenActivityTestRunIdentifier(value: string, maxLength = 36) {
  if (value.length <= maxLength || maxLength < 4) return value;
  const visibleLength = maxLength - 1;
  const prefixLength = Math.ceil(visibleLength / 2);
  const suffixLength = Math.floor(visibleLength / 2);
  return `${value.slice(0, prefixLength)}…${value.slice(-suffixLength)}`;
}

function hasInspectableActivityTestRunEvidence(view: ActivityDraftTestRunView) {
  const stage = classifyActivityTestRun(view);
  return stage !== "validation-rejected" && stage !== "dispatch-rejected" && stage !== "dispatch-ambiguous" && stage !== "expired";
}
