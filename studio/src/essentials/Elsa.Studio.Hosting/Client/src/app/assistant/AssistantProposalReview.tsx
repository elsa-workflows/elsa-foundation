import { StudioButton, StudioTimestamp } from "@elsa-workflows/studio-ui";
import React, { Suspense } from "react";
import { AlertTriangle, Check, Loader2, Play, X } from "lucide-react";
import { presentsResourceModule, type StudioAssistantResultControlContribution, type StudioAssistantResultRendererContribution, type StudioAssistantResultRendererProps } from "@elsa-workflows/studio-sdk";
import { AssistantResultBoundary } from "./AssistantResultBoundary";
import type { AssistantActionProposal, AssistantOwnerResolutionClaim } from "./assistantTypes";

const RESOLUTION_LABELS: Record<AssistantOwnerResolutionClaim, string> = {
  "applied": "It was applied",
  "not-applied": "It was not applied",
  "unknown": "I can't tell"
};

const RESOLUTION_STATEMENTS: Record<AssistantOwnerResolutionClaim, string> = {
  "applied": "You stated that this change was applied.",
  "not-applied": "You stated that this change was not applied.",
  "unknown": "You stated that you cannot tell whether this change was applied."
};

export function AssistantProposalReview({
  proposals,
  disabled,
  pendingProposalIds,
  resultRenderers = [],
  resultControls = [],
  onApprove,
  onDeny,
  onExecute,
  onRetryConfirmation,
  onResolve,
  resolveDisabled
}: {
  proposals: AssistantActionProposal[];
  disabled?: boolean;
  pendingProposalIds?: ReadonlySet<string>;
  resultRenderers?: StudioAssistantResultRendererContribution[];
  /** The resource-owning modules' controls for a result type, rendered after its renderer. */
  resultControls?: StudioAssistantResultControlContribution[];
  onApprove(proposal: AssistantActionProposal): void;
  onDeny(proposal: AssistantActionProposal): void;
  onExecute(proposal: AssistantActionProposal): void;
  onRetryConfirmation?(proposal: AssistantActionProposal): void;
  /** Preview (#3441): records the owner's statement about an uncertain client operation. */
  onResolve?(proposal: AssistantActionProposal, claim: AssistantOwnerResolutionClaim): void;
  /** True while a resolution must wait, for example while a mode change is unconfirmed. */
  resolveDisabled?: boolean;
}) {
  if (proposals.length === 0) {
    return null;
  }

  return (
    <section className="assistant-proposals" aria-label="Assistant proposals">
      {proposals.map(proposal => {
        const reviewable = isReviewable(proposal);
        const pending = pendingProposalIds?.has(proposal.id) ?? false;
        const controlsDisabled = disabled || pending || proposal.isLoading || Boolean(proposal.disabledReason);
        const resolvable = Boolean(onResolve) && proposal.status === "uncertain" && !proposal.confirmationPending && !proposal.ownerResolution
          && proposal.preparedInvocation?.executionLocation === "clientWorkingState";
        return (
          <article key={proposal.id} tabIndex={-1} className="assistant-proposal" data-risk={proposal.risk} data-status={proposal.status}>
            <header>
              <div className="assistant-proposal-kicker">
                <span className="assistant-proposal-risk"><AlertTriangle size={14} /> {formatStatus(proposal.risk)}</span>
                <span>{formatStatus(proposal.status)}</span>
              </div>
              <strong>{proposal.title}</strong>
            </header>
            <p>{proposal.summary}</p>
            {proposal.resourceTarget ? <ResourceTargetDetails proposal={proposal} /> : null}
            {proposal.operations && proposal.operations.length > 0 ? (
              <ul aria-label="Proposal operations">
                {proposal.operations.map((operation, index) => (
                  <li key={`${operation.op}-${index}`}>{operation.op}</li>
                ))}
              </ul>
            ) : null}
            {proposal.audit ? <AuditDetails proposal={proposal} /> : null}
            <AssistantResultBoundary key={`${proposal.id}:${proposal.status}`} fallback={<GenericResultFallback proposal={proposal} />}><ProposalPresentation proposal={proposal} renderers={resultRenderers} controls={resultControls} /></AssistantResultBoundary>
            {proposal.risks && proposal.risks.length > 0 ? (
              <ul aria-label="Proposal risks">
                {proposal.risks.map((risk, index) => <li key={`${risk}-${index}`}>{risk}</li>)}
              </ul>
            ) : null}
            {proposal.rollback ? <small>Rollback: {proposal.rollback}</small> : null}
            {proposal.error ? <small className="assistant-proposal-error">{proposal.error}</small> : null}
            {proposal.isLoading ? <small className="assistant-proposal-loading"><Loader2 size={14} /> Loading review state.</small> : null}
            {proposal.disabledReason ? <small className="assistant-proposal-disabled">{proposal.disabledReason}</small> : null}
            {proposal.ownerResolution ? (
              <small className="assistant-proposal-resolution" data-claim={proposal.ownerResolution.claim}>
                {RESOLUTION_STATEMENTS[proposal.ownerResolution.claim]} This is your statement, not a receipt; a later receipt from the module still takes precedence.
              </small>
            ) : null}
            {resolvable ? (
              <div className="assistant-proposal-resolve" role="group" aria-label="Resolve uncertain change">
                <small>The assistant cannot confirm whether this change was applied, and it will not run it again. Check the resource, then say what you found.</small>
                {(Object.keys(RESOLUTION_LABELS) as AssistantOwnerResolutionClaim[]).map(claim => (
                  <StudioButton key={claim} type="button" disabled={disabled || pending || resolveDisabled} onClick={() => onResolve!(proposal, claim)}>{RESOLUTION_LABELS[claim]}</StudioButton>
                ))}
              </div>
            ) : null}
            {!reviewable ? <small>Proposal details are still loading. Approval is available after review details arrive.</small> : null}
            <footer>
              {proposal.confirmationPending && onRetryConfirmation ? <StudioButton type="button" disabled={controlsDisabled} onClick={() => onRetryConfirmation(proposal)}>Retry confirmation</StudioButton> : null}
              <StudioButton type="button" variant={proposal.status === "awaiting-approval" ? "primary" : "default"} disabled={controlsDisabled || proposal.status !== "awaiting-approval" || !reviewable} onClick={() => onApprove(proposal)}>
                <Check size={14} /> Approve
              </StudioButton>
              <StudioButton type="button" disabled={controlsDisabled || proposal.status !== "awaiting-approval" || !reviewable} onClick={() => onDeny(proposal)}>
                <X size={14} /> Deny
              </StudioButton>
              <StudioButton type="button" variant={proposal.status === "approved" ? "primary" : "default"} disabled={controlsDisabled || proposal.status !== "approved" || !reviewable} onClick={() => onExecute(proposal)}>
                <Play size={14} /> Apply
              </StudioButton>
            </footer>
          </article>
        );
      })}
    </section>
  );
}

function ProposalPresentation({ proposal, renderers, controls = [] }: { proposal: AssistantActionProposal; renderers: StudioAssistantResultRendererContribution[]; controls?: StudioAssistantResultControlContribution[] }) {
  const renderer = findResultRenderer(proposal, renderers);
  const Component = renderer?.component;
  const props: StudioAssistantResultRendererProps = { proposal, resourceTarget: proposal.resourceTarget, result: proposal.result, resultType: proposal.resultType,
    preparedInvocation: proposal.preparedInvocation, toolResult: proposal.toolResult };
  const presentation = Component ? <div className="assistant-proposal-result" aria-label={renderer.displayName}><Suspense fallback={<div><p>Loading module presentation…</p><GenericResultFallback proposal={proposal} /></div>}><Component {...props} /></Suspense></div> : <GenericResultFallback proposal={proposal} />;
  const payload = proposal.toolResult?.payload ?? proposal.preparedInvocation?.preview;
  return <>{presentation}<ResultControls controls={controls} props={props} resourceModuleId={proposal.resourceTarget?.moduleId} typeId={payload?.typeId ?? proposal.resultType} schemaVersion={payload?.schemaVersion} /></>;
}

/** Every control the resource-owning module contributes for this result type, after the renderer, each isolated. */
export function ResultControls({ controls, props, resourceModuleId, typeId, schemaVersion }: {
  controls: StudioAssistantResultControlContribution[]; props: StudioAssistantResultRendererProps; resourceModuleId?: string | null; typeId?: string; schemaVersion?: string;
}) {
  const matching = controls.filter(control => !!typeId && control.resultTypes.includes(typeId) && presentsResourceModule(control, resourceModuleId)
    && (!control.schemaVersions || control.schemaVersions.includes(schemaVersion ?? "")))
    .sort((left, right) => (left.order ?? 500) - (right.order ?? 500) || left.displayName.localeCompare(right.displayName));
  return <>{matching.map(control => {
    const Control = control.component;
    return <AssistantResultBoundary key={control.id} fallback={null}><Suspense fallback={null}><div className="assistant-result-control" aria-label={control.displayName}><Control {...props} /></div></Suspense></AssistantResultBoundary>;
  })}</>;
}

function findResultRenderer(
  proposal: AssistantActionProposal,
  renderers: StudioAssistantResultRendererContribution[]
) {
  const props = {
    proposal,
    resourceTarget: proposal.resourceTarget,
    result: proposal.result,
    resultType: proposal.resultType,
    preparedInvocation: proposal.preparedInvocation,
    toolResult: proposal.toolResult
  };
  const explicitRenderer = renderers.find(renderer => renderer.id === proposal.resultRendererId);
  if (explicitRenderer && presentsResourceModule(explicitRenderer, proposal.resourceTarget?.moduleId)
    && (!explicitRenderer.schemaVersions || explicitRenderer.schemaVersions.includes(proposal.toolResult?.payload?.schemaVersion ?? proposal.preparedInvocation?.preview.schemaVersion ?? ""))) {
    return explicitRenderer;
  }

  return [...renderers]
    .filter(renderer => presentsResourceModule(renderer, proposal.resourceTarget?.moduleId)
      && (!renderer.schemaVersions || renderer.schemaVersions.includes(proposal.toolResult?.payload?.schemaVersion ?? proposal.preparedInvocation?.preview.schemaVersion ?? "")))
    .sort((left, right) => (left.order ?? 500) - (right.order ?? 500) || left.displayName.localeCompare(right.displayName))
    .find(renderer => (!!proposal.resourceTarget?.resourceType && renderer.resourceTypes?.includes(proposal.resourceTarget.resourceType))
      || (!!proposal.resultType && renderer.resultTypes?.includes(proposal.resultType))
      || renderer.supports?.(props));
}

function GenericResultFallback({ proposal }: { proposal: AssistantActionProposal }) {
  const result = proposal.result ?? proposal.toolResult?.payload ?? proposal.toolResult?.receipt?.evidence ?? proposal.preparedInvocation?.preview;
  if (result === undefined) return null;

  return (
    <div className="assistant-proposal-result" aria-label="Structured result">
      <span>Structured result</span>
      {proposal.toolResult?.receipt ? <small>Observed revision: {proposal.toolResult.receipt.after.revision ?? "unversioned"}</small> : null}
      <pre>{formatStructuredValue(result)}</pre>
    </div>
  );
}

function ResourceTargetDetails({ proposal }: { proposal: AssistantActionProposal }) {
  const target = proposal.resourceTarget;
  if (!target) {
    return null;
  }

  return (
    <dl className="assistant-proposal-details" aria-label="Resource target">
      <div>
        <dt>Target</dt>
        <dd>{target.displayName ?? target.resourceId ?? target.resourceType}</dd>
      </div>
      <div>
        <dt>Type</dt>
        <dd>{target.resourceType}</dd>
      </div>
      {target.resourceId ? (
        <div>
          <dt>ID</dt>
          <dd>{target.resourceId}</dd>
        </div>
      ) : null}
      {target.revision ? <div><dt>Revision</dt><dd>{target.revision}</dd></div> : null}
      {target.moduleId ? (
        <div>
          <dt>Module</dt>
          <dd>{target.moduleId}</dd>
        </div>
      ) : null}
      {target.summary ? (
        <div>
          <dt>Impact</dt>
          <dd>{target.summary}</dd>
        </div>
      ) : null}
    </dl>
  );
}

function AuditDetails({ proposal }: { proposal: AssistantActionProposal }) {
  const audit = proposal.audit;
  if (!audit) {
    return null;
  }

  return (
    <dl className="assistant-proposal-details" aria-label="Audit state">
      <div>
        <dt>Audit</dt>
        <dd>{formatStatus(audit.state)}</dd>
      </div>
      {audit.outcome ? (
        <div>
          <dt>Outcome</dt>
          <dd>{audit.outcome}</dd>
        </div>
      ) : null}
      {audit.toolId ? (
        <div>
          <dt>Tool</dt>
          <dd>{audit.toolId}</dd>
        </div>
      ) : null}
      {audit.invocationMode ? (
        <div>
          <dt>Mode</dt>
          <dd>{formatStatus(audit.invocationMode)}</dd>
        </div>
      ) : null}
      {audit.policyResult ? (
        <div>
          <dt>Policy</dt>
          <dd>{formatStatus(audit.policyResult)}</dd>
        </div>
      ) : null}
      {audit.actor ? (
        <div>
          <dt>Actor</dt>
          <dd>{audit.actor}</dd>
        </div>
      ) : null}
      {audit.sessionId ? (
        <div>
          <dt>Session</dt>
          <dd>{audit.sessionId}</dd>
        </div>
      ) : null}
      {audit.recordedAt ? (
        <div>
          <dt>Recorded</dt>
          <dd><StudioTimestamp value={audit.recordedAt} format="date-time" /></dd>
        </div>
      ) : null}
    </dl>
  );
}

/** "awaiting-approval" becomes "Awaiting approval". */
function formatStatus(status: string) {
  return (status.charAt(0).toUpperCase() + status.slice(1)).replaceAll("-", " ");
}

function formatStructuredValue(value: unknown) {
  if (typeof value === "string") {
    return value;
  }

  try {
    return JSON.stringify(value, null, 2);
  } catch {
    return String(value);
  }
}

function isReviewable(proposal: AssistantActionProposal) {
  return proposal.reviewReady !== false
    && Boolean(proposal.revision)
    && Boolean(proposal.title.trim())
    && Boolean(proposal.summary.trim())
    && ((proposal.operations?.length ?? 0) > 0 || Boolean(proposal.resourceTarget));
}
