import { useState } from "react";
import { qualifyStudioBackendPath, type StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import { getWorkflowDefinitionVersion } from "../workflow-model/workflowDesignApi";
import { listActivationStrategies } from "../editor/activationStrategiesApi";
import { listExecutables, runExecutable } from "../runs/runtimeApi";
import { readActivationStrategy } from "../workflow-model/workflowProperties";
import type {
  WorkflowDefinitionState,
  WorkflowExecutableReference,
  WorkflowExecutableRunResponse,
  WorkflowExecutableSummary,
  WorkflowExecutionInputs,
  WorkflowInput
} from "../workflow-model/workflowTypes";
import { readWorkflowInputs } from "../expressions/workflowReferenceAuthoring";
import { rememberAcceptedPublishedRun } from "./acceptedPublishedRun";
import { describeExecutableRunError, getExecutableReferenceStatus, readExecutableRunWorkflowExecutionId } from "./executableRunHelpers";
import type { ExecutableRunState } from "../editor/editorTypes";
import { getNotifications } from "../shared/notifications";

export interface ExecutableWorkflowRunTarget {
  artifactId: string;
  definitionVersionId: string;
  sourceReferenceId: string;
}

export function createExecutableWorkflowRunTarget(executable: WorkflowExecutableSummary): ExecutableWorkflowRunTarget | null {
  const reference = findPublishedRunReference(executable.references);
  if (!reference) return null;
  return {
    artifactId: executable.artifactId,
    definitionVersionId: reference.definitionVersionId,
    sourceReferenceId: reference.sourceReferenceId
  };
}

export async function resolvePublishedDefinitionRunTarget(
  context: StudioEndpointContext,
  definitionId: string
): Promise<ExecutableWorkflowRunTarget | null> {
  const executables = await listExecutables(context, { scope: "published", includeRetired: false });
  const candidates = executables.flatMap(executable => {
    const references = (executable.references ?? []).filter(reference => reference.definitionId === definitionId);
    const reference = findPublishedRunReference(references);
    const target = reference ? createExecutableWorkflowRunTarget({ ...executable, references }) : null;
    return target && reference ? [{ target, reference }] : [];
  });
  candidates.sort((left, right) => {
    const leftDate = Date.parse(left.reference.publishedAt ?? left.reference.createdAt);
    const rightDate = Date.parse(right.reference.publishedAt ?? right.reference.createdAt);
    const leftTimestamp = Number.isFinite(leftDate) ? leftDate : Number.NEGATIVE_INFINITY;
    const rightTimestamp = Number.isFinite(rightDate) ? rightDate : Number.NEGATIVE_INFINITY;
    return rightTimestamp - leftTimestamp
      || left.target.artifactId.localeCompare(right.target.artifactId)
      || left.target.sourceReferenceId.localeCompare(right.target.sourceReferenceId);
  });
  return candidates[0]?.target ?? null;
}

function describePublishedRun(name: string, result: WorkflowExecutableRunResponse): {
  level: ExecutableRunState["severity"];
  title: string;
  summary: string;
} {
  if (result.persistenceOutcome === "Volatile" || result.persistenceOutcome === "Committed") {
    switch (result.actorStatus) {
      case "Finished": return result.persistenceOutcome === "Volatile"
        ? { level: "success", title: "Run completed in memory", summary: `${name} completed in memory` }
        : { level: "success", title: "Run completed", summary: `${name} completed` };
      case "Faulted": return { level: "error", title: "Run faulted", summary: `${name} faulted` };
      case "Cancelled": return { level: "info", title: "Run cancelled", summary: `${name} was cancelled` };
    }
  }

  return { level: "success", title: "Run started", summary: `Started ${name}` };
}

export function notifyPublishedRunOutcome(name: string, result: WorkflowExecutableRunResponse): void {
  const workflowExecutionId = readExecutableRunWorkflowExecutionId(result);
  const { level, title, summary } = describePublishedRun(name, result);
  getNotifications().notify({
    level,
    title,
    message: `${summary}.`,
    ...(workflowExecutionId ? {
      link: {
        label: "Open run",
        path: qualifyStudioBackendPath(`/workflows/instances/${encodeURIComponent(workflowExecutionId)}`)
      }
    } : {})
  });
}

export function notifyUnknownRunOutcome(message: string): void {
  getNotifications().notify({ level: "info", title: "Run outcome unavailable", message });
}

export function findPublishedRunReference(
  references: WorkflowExecutableReference[] | undefined,
  now: Date = new Date()
): WorkflowExecutableReference | null {
  return (references ?? [])
    .filter(reference => reference.scope.trim().toLowerCase() === "published" && getExecutableReferenceStatus(reference, now) === "live")
    .sort((left, right) => {
      const rightDate = Date.parse(right.publishedAt ?? right.createdAt);
      const leftDate = Date.parse(left.publishedAt ?? left.createdAt);
      const rightTimestamp = Number.isFinite(rightDate) ? rightDate : Number.NEGATIVE_INFINITY;
      const leftTimestamp = Number.isFinite(leftDate) ? leftDate : Number.NEGATIVE_INFINITY;
      return rightTimestamp - leftTimestamp || left.sourceReferenceId.localeCompare(right.sourceReferenceId);
    })[0] ?? null;
}

interface PendingExecutableRun {
  target: ExecutableWorkflowRunTarget;
  inputs: WorkflowInput[];
  requiresCorrelationId: boolean;
  opener: HTMLElement | null;
}

export function createExecutableWorkflowRunFeedback({ setStatus, setLastRun, setError, nameOf }: {
  setStatus(value: string): void;
  setLastRun(value: ExecutableRunState | null): void;
  setError(value: string, artifactId?: string): void;
  nameOf(artifactId: string): string;
}) {
  return {
    onDispatchStart: () => {
      setStatus("");
      setLastRun(null);
      setError("");
    },
    onStarted: (target: ExecutableWorkflowRunTarget, result: WorkflowExecutableRunResponse) => {
      const { level, summary } = describePublishedRun(nameOf(target.artifactId), result);
      setLastRun({ artifactId: target.artifactId, workflowExecutionId: readExecutableRunWorkflowExecutionId(result), severity: level });
      setStatus(summary);
    },
    onError: (error: unknown, artifactId: string) => {
      const { message, outcomeUnknown } = describeExecutableRunError(error);
      if (outcomeUnknown) {
        setError("");
        setLastRun({ artifactId, workflowExecutionId: null, severity: "info" });
        setStatus(`Run outcome unavailable. ${message}`);
      } else {
        setError(message, artifactId);
      }
    }
  };
}

async function activationRequiresCorrelationId(context: StudioEndpointContext, state: WorkflowDefinitionState | undefined): Promise<boolean> {
  const alias = readActivationStrategy(state?.strategyOptions);
  if (!alias) return false;
  const strategies = await listActivationStrategies(context);
  return strategies.some(strategy => strategy.alias === alias && strategy.requiresCorrelationId);
}

export function useExecutableWorkflowRun({ context, onDispatchStart, onStarted, onError }: {
  context: StudioEndpointContext;
  onDispatchStart(): void;
  onStarted(target: ExecutableWorkflowRunTarget, result: WorkflowExecutableRunResponse): void;
  onError(error: unknown, artifactId: string): void;
}) {
  const [pending, setPending] = useState<PendingExecutableRun | null>(null);
  const [runningArtifactId, setRunningArtifactId] = useState<string | null>(null);

  const dispatch = async (target: ExecutableWorkflowRunTarget, inputs: WorkflowExecutionInputs, correlationId?: string) => {
    setRunningArtifactId(target.artifactId);
    onDispatchStart();
    try {
      const result = await runExecutable(context, target.artifactId, inputs, target.sourceReferenceId, correlationId);
      const workflowExecutionId = readExecutableRunWorkflowExecutionId(result);
      if (workflowExecutionId) rememberAcceptedPublishedRun(context, workflowExecutionId);
      onStarted(target, result);
    } catch (error) {
      onError(error, target.artifactId);
    } finally {
      setRunningArtifactId(null);
    }
  };

  const request = async (target: ExecutableWorkflowRunTarget) => {
    if (runningArtifactId) return;
    // Loading the input contract disables Run and can move browser focus to body.
    // Retain the invoking control before that asynchronous state change.
    const opener = document.activeElement instanceof HTMLElement ? document.activeElement : null;
    setRunningArtifactId(target.artifactId);
    try {
      const version = await getWorkflowDefinitionVersion(context, target.definitionVersionId);
      const inputs = readWorkflowInputs(version.state?.inputs);
      const requiresCorrelationId = await activationRequiresCorrelationId(context, version.state);
      setRunningArtifactId(null);
      if (inputs.length > 0 || requiresCorrelationId) setPending({ target, inputs, requiresCorrelationId, opener });
      else await dispatch(target, {});
    } catch (error) {
      setRunningArtifactId(null);
      onError(error, target.artifactId);
    }
  };

  const confirm = async (inputs: WorkflowExecutionInputs, correlationId?: string) => {
    const run = pending;
    if (!run) return;
    setPending(null);
    await dispatch(run.target, inputs, correlationId);
  };

  return {
    pending,
    runningArtifactId,
    request,
    confirm,
    cancel: () => setPending(null)
  };
}
