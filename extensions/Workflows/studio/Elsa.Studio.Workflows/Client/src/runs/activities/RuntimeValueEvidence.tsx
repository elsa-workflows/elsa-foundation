import { createContext, useContext, useEffect, useState, type ReactNode } from "react";
import type { StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import { getActivityExecutionValuePayload } from "./activityExecutionValuePayloadApi";
import type { ActivityExecutionInspectionValueSnapshot } from "../../workflow-model/workflowTypes";
import { runtimeValueTypeLabel } from "./runtimeValueFormatting";

export interface RuntimeValueEvidenceResolutionScope {
  context: StudioEndpointContext;
  workflowExecutionId: string;
  activityExecutionId: string;
  preparedValues?: ReadonlyMap<string, PreparedRuntimeValue>;
}

export type PreparedRuntimeValue = { status: "ready"; payload: unknown } | { status: "failed"; error: string };

function isResolvable(snapshot: ActivityExecutionInspectionValueSnapshot) {
  return snapshot.accessState === "resolutionAvailable";
}

export function canAutomaticallyResolveValue(snapshot: ActivityExecutionInspectionValueSnapshot) {
  return !snapshot.isSensitive && isResolvable(snapshot);
}

const RuntimeValueEvidenceResolutionContext = createContext<RuntimeValueEvidenceResolutionScope | null>(null);
const runtimeValueContextIds = new WeakMap<object, number>();
let nextRuntimeValueContextId = 1;

export function runtimeValueContextId(context: StudioEndpointContext | null | undefined) {
  if (!context) return "no-context";
  let id = runtimeValueContextIds.get(context);
  if (!id) {
    id = nextRuntimeValueContextId++;
    runtimeValueContextIds.set(context, id);
  }
  return id;
}

export function RuntimeValueEvidenceResolutionProvider({
  scope,
  children
}: {
  scope: RuntimeValueEvidenceResolutionScope | null;
  children: ReactNode;
}) {
  return (
    <RuntimeValueEvidenceResolutionContext.Provider value={scope}>
      {children}
    </RuntimeValueEvidenceResolutionContext.Provider>
  );
}

type RuntimeValueResolutionState = {
  identity: string;
  status: "loading" | "ready" | "failed";
  payload?: unknown;
  error?: string;
};

export function RuntimeValueEvidenceCard({
  snapshot,
  listItem = true,
  showCaptureMode = true
}: {
  snapshot: ActivityExecutionInspectionValueSnapshot;
  listItem?: boolean;
  showCaptureMode?: boolean;
}) {
  const typeName = runtimeValueTypeLabel(snapshot.type) || "Unknown";
  return (
    <article className="wf-runtime-input" role={listItem ? "listitem" : undefined}>
      <header>
        <span>
          <strong>{snapshot.name}</strong>
          <small>{typeName}</small>
        </span>
        {showCaptureMode ? <small className="wf-runtime-capture-mode">{formatCaptureMode(snapshot.captureMode)}</small> : null}
      </header>
      <RuntimeValueEvidenceContent snapshot={snapshot} />
    </article>
  );
}

export function RuntimeValueEvidenceContent({
  snapshot,
  presentation = "card"
}: {
  snapshot: ActivityExecutionInspectionValueSnapshot;
  presentation?: "card" | "input";
}) {
  const scope = useContext(RuntimeValueEvidenceResolutionContext);
  const { evidenceId } = snapshot;
  const canResolve = !!scope && isResolvable(snapshot);
  const resolutionIdentity = JSON.stringify([runtimeValueContextId(scope?.context), scope?.workflowExecutionId, scope?.activityExecutionId, evidenceId]);
  const [requestedSensitiveIdentity, setRequestedSensitiveIdentity] = useState<string | null>(null);
  const [retryRequest, setRetryRequest] = useState({ identity: resolutionIdentity, sequence: 0 });
  const [resolution, setResolution] = useState<RuntimeValueResolutionState | null>(null);
  // Forget local reveal, payload and retry state when leaving an occurrence, including A → B → A.
  if (retryRequest.identity !== resolutionIdentity) {
    setRetryRequest({ identity: resolutionIdentity, sequence: 0 });
    setRequestedSensitiveIdentity(null);
    setResolution(null);
  }
  const retrySequence = retryRequest.identity === resolutionIdentity ? retryRequest.sequence : 0;
  const retryResolution = () => setRetryRequest(previous => ({ identity: resolutionIdentity,
    sequence: (previous.identity === resolutionIdentity ? previous.sequence : 0) + 1 }));
  const shouldResolve = canResolve && (!snapshot.isSensitive || requestedSensitiveIdentity === resolutionIdentity);
  const preparedValue = shouldResolve && !snapshot.isSensitive && retrySequence === 0 ? scope.preparedValues?.get(evidenceId) : undefined;

  useEffect(() => {
    if (!shouldResolve || !scope || preparedValue) return;

    const controller = new AbortController();
    setResolution({ identity: resolutionIdentity, status: "loading" });
    getActivityExecutionValuePayload(
      scope.context,
      scope.workflowExecutionId,
      scope.activityExecutionId,
      evidenceId,
      controller.signal
    ).then(
      value => {
        if (!controller.signal.aborted) setResolution({ identity: resolutionIdentity, status: "ready", payload: value.payload });
      },
      error => {
        if (!controller.signal.aborted) {
          setResolution({
            identity: resolutionIdentity,
            status: "failed",
            error: error instanceof Error ? error.message : String(error)
          });
        }
      }
    );

    return () => controller.abort();
  }, [evidenceId, preparedValue, resolutionIdentity, retrySequence, scope, shouldResolve]);

  const currentResolution: RuntimeValueResolutionState | null = preparedValue ? { identity: resolutionIdentity, ...preparedValue }
    : resolution?.identity === resolutionIdentity ? resolution : null;

  return (
    <>
      <div className="wf-runtime-input-content">
        {shouldResolve && currentResolution?.status === "ready" ? (
          <>
            {presentation === "card" ? <small>Captured value</small> : null}
            <RuntimeCapturedValue value={currentResolution.payload} />
          </>
        ) : !canResolve ? (
          <p>{unavailableValueMessage(snapshot)}</p>
        ) : snapshot.isSensitive ? (
          <>
            <p title="Runtime value is protected because this input is sensitive.">{presentation === "input" ? "Protected value" : "Runtime value is protected because this input is sensitive."}</p>
            <button
              type="button"
              disabled={currentResolution?.status === "loading"}
              onClick={() => {
                setRequestedSensitiveIdentity(resolutionIdentity);
                if (currentResolution?.status === "failed") retryResolution();
              }}
            >
              {currentResolution?.status === "failed" ? "Retry captured value" : "Show captured value"}
            </button>
          </>
        ) : null}
        {canResolve && currentResolution?.status === "loading" ? <p role="status">Resolving captured value...</p> : null}
        {canResolve && currentResolution?.status === "failed" ? (
          <p role="alert">
            Could not resolve captured value: {currentResolution.error}
            {snapshot.isSensitive ? null : <> <button type="button" onClick={retryResolution}>Retry</button></>}
          </p>
        ) : null}
      </div>
      {snapshot.isSensitive && presentation === "card" ? <p className="wf-instance-note">Marked sensitive by run data.</p> : null}
    </>
  );
}

export function RuntimeCapturedValue({ value }: { value: unknown }) {
  const text = formatCapturedPayload(value);
  const displayText = text.length === 0 ? '""' : text;
  const compact = text.length <= 160 && !text.includes("\n");

  return compact ? (
    <code className="wf-runtime-input-value">{displayText}</code>
  ) : (
    <details className="wf-runtime-input-value-details">
      <summary>{previewCapturedPayload(displayText)}</summary>
      <pre>{displayText}</pre>
    </details>
  );
}

export function formatCaptureMode(mode: string) {
  return mode.replace(/([a-z])([A-Z])/g, "$1 $2");
}

function unavailableValueMessage({ accessState, captureReason }: ActivityExecutionInspectionValueSnapshot) {
  if (accessState === "redacted") return "Captured run data is redacted.";
  if (accessState === "resolutionPermissionRequired") return "Additional permission is required to resolve this captured value.";
  return captureReason;
}

function previewCapturedPayload(text: string) {
  const firstLine = text.split("\n", 1)[0] || text;
  return firstLine.length > 120 ? `${firstLine.slice(0, 117)}...` : firstLine;
}

export function formatCapturedPayload(payload: unknown) {
  if (payload === null) return "null";
  if (payload === undefined) return "undefined";
  if (typeof payload === "string") return payload;
  if (typeof payload === "number" || typeof payload === "boolean" || typeof payload === "bigint") return String(payload);

  try {
    return JSON.stringify(payload, null, 2);
  } catch {
    return String(payload);
  }
}
