import { useEffect, useLayoutEffect, useRef } from "react";
import { formatStudioDate, useStudioTimeZone, type StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import {
  StatusChip, StudioAlert, StudioButton, StudioDetailPage, StudioFactList, StudioPageSection, StudioShellBreadcrumbs, TechnicalDetails,
  type StudioStatusTone
} from "@elsa-workflows/studio-ui";
import { displayActivityDefinitionVersion } from "../activity-definitions/activityDefinitionDraftManagementShared";
import { StudioLink } from "../shared/StudioLink";
import { useMayManageActivities } from "../shared/useMayManageActivities";
import {
  blockingProblems, isBreakingChange, nextReadyActivityUpgradeStage, planProblems, upgradeErrorMessage
} from "./activityUpgradeModel";
import type {
  ActivityUpgradeAppliedDraft, ActivityUpgradePlan, ActivityUpgradeStage, ActivityUpgradeStep
} from "./activityUpgradeTypes";
import { PublishDraftsSection } from "./PublishDraftsSection";
import { newUpgradePath, upgradesPath } from "./upgradePaths";
import { useDefinitionNames, type DefinitionName } from "./useDefinitionNames";
import { useUpgradePlan, type StepProblem } from "./useUpgradePlan";

type Navigate = (path: string) => void;

export function UpgradePlanPage({ context, planId, navigate }: { context: StudioEndpointContext; planId: string; navigate: Navigate }) {
  useStudioTimeZone();
  const { plan: query, results: resultsQuery, busy, problem: lastProblem, apply, check } = useUpgradePlan(context, planId);
  const plan = query.data;
  const mayApply = useMayManageActivities();
  const results = resultsQuery.data ?? [];
  const failed = query.isError ? upgradeErrorMessage(query.error, "load it")
    : resultsQuery.isError ? upgradeErrorMessage(resultsQuery.error, "load the drafts of the applied steps") : null;
  const names = useDefinitionNames(context, plan ? [
    ...plan.replacements.map(item => ({ kind: "ActivityVersion", definitionId: item.from.definitionId })), ...plan.steps.map(step => step.target)
  ] : []);
  const stages = [...plan?.stages ?? []].sort((left, right) => left.order - right.order);
  // A reload of the plan can show that the step was applied after all.
  const problem = stages.some(stage => stage.stageId === lastProblem?.stageId && stage.status !== "applied") ? lastProblem : null;
  const finished = stages.length > 0 && stages.every(stage => stage.status === "applied");
  const blocked = plan ? planProblems(plan) : [];
  const next = mayApply && plan && blocked.length === 0 && problem?.kind !== "outdated" ? nextReadyActivityUpgradeStage(plan) : null;
  const awaiting = !mayApply || finished || next || resultsQuery.isPlaceholderData ? [] : results.filter(result => result.awaitingPublications.length > 0);
  const drafts = results.flatMap(result => result.drafts.map(draft => ({ ...draft, stageId: result.stageId })));

  const first = plan?.replacements[0];
  const restart = plan?.replacements.length === 1 && first ? newUpgradePath(first.from.definitionId, first.from.versionId, first.to.versionId) : upgradesPath;
  // Without an answer, applying again could change the draft twice. The server says first what became of the step.
  const mustCheck = problem?.kind === "unknown" && !problem.canRepeat;

  return <StudioDetailPage title="Upgrade plan" subject="upgrade plan"
    description={mayApply || !plan ? "Each step changes one draft. Nothing is published for you." : "You can view this plan, but you don't have permission to apply it."}
    breadcrumbs={<StudioShellBreadcrumbs items={[{ href: restart, label: "Activity upgrades" }]} current="Upgrade plan"
      renderLink={item => <StudioLink href={item.href} navigateToStudioPath={navigate}>{item.label}</StudioLink>} />}
    loading={query.isFetching || resultsQuery.isFetching} error={failed}
    onRefresh={async () => { await Promise.all([query.refetch(), resultsQuery.isError ? resultsQuery.refetch() : null]); }}
    status={finished ? <StatusChip tone="success">Done</StatusChip> : undefined}>
    {plan ? <>
      <StudioPageSection title="Changes" description={finished ? undefined : `You can use this plan until ${formatStudioDate(new Date(plan.expiresAt))}.`}>
        <StudioFactList>
          {plan.replacements.map(({ from, to }) => <div key={from.versionId}>
            <dt>{names.get(from.definitionId)?.name ?? from.definitionId}</dt>
            <dd>{displayActivityDefinitionVersion(from.version)} to {displayActivityDefinitionVersion(to.version)}</dd>
          </div>)}
        </StudioFactList>
      </StudioPageSection>
      <StudioPageSection title="Steps">
        <div className="activity-upgrade-steps">
          {blocked.map(text => <StudioAlert key={text} tone="danger">{text}</StudioAlert>)}
          {stages.length === 0 ? <p>There is nothing to upgrade.</p> : <ol>
            {stages.map(stage => <Step key={stage.stageId} stage={stage} plan={plan} names={names} navigate={navigate}
              drafts={drafts.filter(draft => draft.stageId === stage.stageId)}
              problem={problem?.stageId === stage.stageId ? problem : null} onRestart={() => navigate(restart)}
              onApply={stage === next ? () => void (mustCheck ? check : apply)(stage.stageId) : undefined} busy={busy} />)}
          </ol>}
          {finished ? <p role="status">All steps are applied.{mayApply ? " Open the drafts to test and publish them." : ""}</p> : null}
        </div>
      </StudioPageSection>
      {awaiting.length > 0 ? <PublishDraftsSection context={context} planId={planId} results={awaiting} names={names} navigate={navigate} /> : null}
      <TechnicalDetails><pre className="activity-upgrade-raw">{JSON.stringify(plan, null, 2)}</pre></TechnicalDetails>
    </> : null}
  </StudioDetailPage>;
}

function Problem({ problem, onRestart }: { problem: StepProblem; onRestart(): void }) {
  if (problem.kind === "failed") return <StudioAlert tone="danger">{problem.message}</StudioAlert>;
  if (problem.kind === "outdated") return <StudioAlert tone="warning"><div className="studio-page-alert">
    <span>Something in this plan changed, or its time ran out. The step was not applied. Prepare the upgrade again to continue.</span>
    <StudioButton onClick={onRestart}>Prepare again</StudioButton>
  </div></StudioAlert>;
  return <StudioAlert tone="warning">
    {problem.canRepeat ? "The server never received this step." : "Studio could not find out whether the step was applied."}
  </StudioAlert>;
}

const stageLabels: Record<ActivityUpgradeStage["status"], { label: string; tone: StudioStatusTone }> = {
  ready: { label: "To do", tone: "neutral" },
  awaitingPublication: { label: "Waits for an earlier step", tone: "neutral" },
  applied: { label: "Applied", tone: "success" },
  blocked: { label: "Not possible", tone: "danger" }
};

function Step({ stage, plan, names, drafts, navigate, problem, onRestart, onApply, busy }: {
  stage: ActivityUpgradeStage;
  plan: ActivityUpgradePlan;
  names: Map<string, DefinitionName>;
  /** What the step produced, once it is applied. */
  drafts: ActivityUpgradeAppliedDraft[];
  navigate: Navigate;
  problem: StepProblem | null;
  onRestart(): void;
  /** Set on the step to do now. */
  onApply?(): void;
  busy: boolean;
}) {
  const status = stageLabels[stage.status];
  const steps = plan.steps.filter(step => stage.stepIds.includes(step.stepId));
  const applyLabel = problem?.kind !== "unknown" ? "Apply" : problem.canRepeat ? "Try again" : "Check again";
  const itemRef = useRef<HTMLLIElement>(null);
  const pressed = useRef(false);
  // The button goes away once the step is applied or the plan is outdated. The step then takes the focus, so that its draft and the next step are near.
  // The page would otherwise move a lost focus to its first section, in an effect that runs after this one.
  useLayoutEffect(() => {
    if (!pressed.current || onApply) return;
    pressed.current = false;
    if (document.activeElement === document.body) itemRef.current?.focus();
  });
  // A message or a draft makes the step longer, which can push it out of view.
  useEffect(() => {
    if (problem || document.activeElement === itemRef.current) itemRef.current?.scrollIntoView?.({ block: "nearest" });
  }, [problem, drafts.length]);
  return <li ref={itemRef} tabIndex={-1}><div className="activity-upgrade-step">
    <div className="activity-upgrade-step-text">
      {steps.map(step => <div key={step.stepId}>
        <strong>{names.get(step.target.definitionId)?.name ?? step.target.definitionId}</strong>
        <p>{describeStep(step)}</p>
        {isBreakingChange(step) ? <p><StatusChip tone="warning">Breaking change</StatusChip> Check its inputs and outputs, and what uses it.</p> : null}
        {stage.status === "awaitingPublication" ? null
          : blockingProblems(step.diagnostics).map(text => <StudioAlert key={text} tone="danger">{text}</StudioAlert>)}
      </div>)}
      {drafts.map(draft => <StudioLink key={draft.draftId} className="studio-button" data-variant="default" data-size="sm" href={draftPath(draft, plan.planId)} navigateToStudioPath={navigate}>Open the draft</StudioLink>)}
      {problem ? <Problem problem={problem} onRestart={onRestart} /> : null}
    </div>
    {onApply
      ? <StudioButton variant="primary" aria-disabled={busy} onClick={() => { if (busy) return; pressed.current = true; onApply(); }}>{busy ? "Applying…" : applyLabel}</StudioButton>
      : <StatusChip tone={status.tone}>{status.label}</StatusChip>}
  </div></li>;
}

function describeStep(step: ActivityUpgradeStep) {
  const places = step.replacements.length > 1 ? ` in ${step.replacements.length} places` : "";
  return {
    updateDraft: `${step.target.kind.startsWith("Workflow") ? "Workflow" : "Activity"}. Changes its draft${places}.`,
    cloneActivityVersion: `Activity. Makes a new draft from the published version${places ? ` and changes it${places}` : ""}.`,
    cloneWorkflowVersion: `Workflow. Makes a new draft from the published version${places ? ` and changes it${places}` : ""}.`
  }[step.action];
}

/** The editors lead back to the plan. */
export function draftPath(draft: { definitionId: string; draftId: string; kind: string }, planId: string) {
  const parameters = new URLSearchParams({ definition: draft.definitionId, draft: draft.draftId, returnPlan: planId });
  if (draft.kind === "WorkflowDraft") return `/workflows/definitions?${parameters}`;
  parameters.set("section", "editor");
  return `/workflows/activity-definitions?${parameters}`;
}
