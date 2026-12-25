import { StudioHttpError } from "@elsa-workflows/studio-sdk";
import { ApiCapabilityUnavailableError } from "../shared/capabilities";
import type {
  ActivityUpgradeDiagnostic,
  ActivityUpgradePlan,
  ActivityUpgradeStage,
  ActivityUpgradeStep
} from "./activityUpgradeTypes";

export function nextReadyActivityUpgradeStage(plan: ActivityUpgradePlan): ActivityUpgradeStage | null {
  const applied = new Set(
    plan.stages
      .filter(stage => stage.status === "applied")
      .map(stage => stage.stageId)
  );
  return [...plan.stages]
    .sort((left, right) => left.order - right.order)
    .find(stage =>
      stage.status === "ready" &&
      stage.dependsOnStageIds.every(stageId => applied.has(stageId))
    ) ?? null;
}

const problems: Record<string, string> = {
  "activity.upgrade.diff-unavailable": "The server could not build this activity with the new version. Check its inputs and outputs.",
  "activity.upgrade.owner-unavailable": "Something you selected can't be changed, or you don't have access to it.",
  "activity.upgrade.root-not-affected": "Something you selected no longer uses the old version. Select again what to upgrade.",
  "activity.upgrade.target-not-active": "The new version can't be used any more. Choose another version."
};

/** What stops an upgrade, in words for the user. The technical details have what the server said. */
export function blockingProblems(diagnostics: ActivityUpgradeDiagnostic[]): string[] {
  return [...new Set(diagnostics.filter(item => item.severity === "error")
    .map(item => problems[item.code] ?? "The server found a problem. The technical details say more."))];
}

/** The problems of the plan as a whole. The server refuses every step while there are any. */
export function planProblems(plan: ActivityUpgradePlan): string[] {
  const ofSteps = new Set(plan.steps.flatMap(step => step.diagnostics.map(item => `${item.code}:${item.subject.id}`)));
  return blockingProblems(plan.diagnostics.filter(item => !ofSteps.has(`${item.code}:${item.subject.id}`)));
}

export function isBreakingChange(step: ActivityUpgradeStep) {
  return step.resultingDiff?.compatibility === "breaking";
}

/** The server may have applied a step even though its answer never arrived. */
export function mayHaveApplied(error: unknown) {
  return !(error instanceof StudioHttpError) || error.status >= 500 || errorCode(error) === "activity.upgrade.outcome-unknown";
}

/** The plan can't be used any more, because something in it changed or its time ran out. */
export function isOutdatedPlan(code: string | null | undefined) {
  return code === "activity.upgrade.stale-plan" || code === "activity.upgrade.plan-expired";
}

export function errorCode(error: unknown): string | undefined {
  return error instanceof StudioHttpError ? (error.payload as { errorCode?: string } | null)?.errorCode : undefined;
}

export function upgradeErrorMessage(error: unknown, action: string): string {
  if (error instanceof ApiCapabilityUnavailableError) return "This server does not support activity upgrades.";
  if (error instanceof StudioHttpError && [401, 403].includes(error.status)) return `You don't have permission to ${action}.`;
  if (error instanceof StudioHttpError && error.status === 404) return "It no longer exists, or you don't have access to it.";
  return `The server could not ${action}. Try again.`;
}

/** The receipt that the server names when it lost track of a step. */
export function unknownOutcomeReceiptId(error: unknown): string | null {
  if (errorCode(error) !== "activity.upgrade.outcome-unknown") return null;
  const payload = (error as StudioHttpError).payload as { diagnostics?: ActivityUpgradeDiagnostic[] };
  return payload.diagnostics?.find(item => item.code === "activity.upgrade.outcome-unknown")?.metadata?.receiptId ?? null;
}

/** The receipt's id follows from the request, so it is known even when the server's answer got lost. */
export async function createActivityUpgradeReceiptId(planId: string, idempotencyKey: string) {
  const keyHash = await sha256(idempotencyKey);
  return `activity-upgrade-receipt-${await sha256(`${planId}\u001f${keyHash}`)}`;
}

async function sha256(value: string) {
  // eslint-disable-next-line no-restricted-syntax -- hashes opaque ids, not JSON
  const digest = await globalThis.crypto.subtle.digest("SHA-256", new TextEncoder().encode(value));
  return [...new Uint8Array(digest)]
    .map(byte => byte.toString(16).padStart(2, "0"))
    .join("");
}
