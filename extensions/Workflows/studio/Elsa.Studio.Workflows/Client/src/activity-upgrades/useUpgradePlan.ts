import { useState } from "react";
import { useQuery, useQueryClient } from "@tanstack/react-query";
import { StudioHttpError, type StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import { observeActivityDefinitions } from "../activity-definitions/activityDefinitionObservability";
import {
  createActivityUpgradeReceiptId, errorCode, isOutdatedPlan, mayHaveApplied, upgradeErrorMessage
} from "./activityUpgradeModel";
import { applyActivityUpgradeStage, getActivityUpgradePlan, getActivityUpgradeReceipt } from "./activityUpgradesApi";
import type { ActivityUpgradeApplyResult } from "./activityUpgradeTypes";
import { readStepKeys, rememberStepKey } from "./stepKeys";

/** Why a step didn't end normally. */
export type StepProblem = { stageId: string } & (
  | { kind: "failed"; message: string }
  /** The plan can't be used any more. */
  | { kind: "outdated" }
  /** The answer got lost. The step can be sent again once the server says that it never received it. */
  | { kind: "unknown"; canRepeat: boolean }
);

/** Loads a plan with the results of its steps, and applies steps so that a lost answer never applies one twice. */
export function useUpgradePlan(context: StudioEndpointContext, planId: string) {
  const queryClient = useQueryClient();
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState<StepProblem | null>(null);
  const plan = useQuery({
    queryKey: ["activity-upgrades", context.baseUrl, planId],
    queryFn: ({ signal }) => getActivityUpgradePlan(context, planId, signal)
  });
  const receiptIds = plan.data?.stages.flatMap(stage => stage.receiptId ?? []) ?? [];
  const results = useQuery({
    queryKey: ["activity-upgrades", context.baseUrl, planId, "results", receiptIds],
    queryFn: async ({ signal }): Promise<ActivityUpgradeApplyResult[]> =>
      (await Promise.all(receiptIds.map(receiptId => getActivityUpgradeReceipt(context, planId, receiptId, signal)))).flatMap(receipt => receipt.result ?? []),
    enabled: receiptIds.length > 0,
    // The drafts of earlier steps stay while those of the next one load, so the page doesn't jump.
    placeholderData: (previous, query) => query?.queryKey[2] === planId ? previous : undefined
  });

  async function run(work: () => Promise<StepProblem | null>) {
    setBusy(true);
    setProblem(null);
    observeActivityDefinitions({ event: "upgrade-apply", surface: "upgrades", outcome: "pending" });
    const found = await work();
    if (!found) await queryClient.invalidateQueries({ queryKey: ["activity-upgrades", context.baseUrl, planId], exact: true });
    observeActivityDefinitions({ event: "upgrade-apply", surface: "upgrades", outcome: found ? "failed" : "completed" });
    setProblem(found);
    setBusy(false);
  }

  async function apply(stageId: string): Promise<StepProblem | null> {
    const key = readStepKeys(planId)[stageId] ?? crypto.randomUUID?.() ?? `${Date.now()}-${Math.random()}`;
    rememberStepKey(planId, stageId, key);
    try {
      await applyActivityUpgradeStage(context, planId, stageId, key);
      return null;
    } catch (cause) {
      if (mayHaveApplied(cause)) return check(stageId, key);
      return refused(stageId, errorCode(cause), upgradeErrorMessage(cause, "apply this step"));
    }
  }

  async function check(stageId: string, key = readStepKeys(planId)[stageId]): Promise<StepProblem | null> {
    try {
      const receipt = await getActivityUpgradeReceipt(context, planId, await createActivityUpgradeReceiptId(planId, key));
      if (receipt.status === "preparing") return { kind: "unknown", stageId, canRepeat: false };
      if (!receipt.result) return refused(stageId, receipt.rejectionCode, "The server refused this step. Nothing was changed.");
      return null;
    } catch (cause) {
      return { kind: "unknown", stageId, canRepeat: cause instanceof StudioHttpError && cause.status === 404 };
    }
  }

  /** The server keeps its answer to a key, so a next attempt needs a new one. */
  function refused(stageId: string, code: string | null | undefined, message: string): StepProblem {
    rememberStepKey(planId, stageId, null);
    return isOutdatedPlan(code) ? { kind: "outdated", stageId } : { kind: "failed", stageId, message };
  }

  return {
    plan, results, busy, problem,
    apply: (stageId: string) => run(() => apply(stageId)),
    check: (stageId: string) => run(() => check(stageId))
  };
}
