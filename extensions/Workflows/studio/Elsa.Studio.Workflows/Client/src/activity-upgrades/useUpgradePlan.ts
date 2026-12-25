import { useState } from "react";
import { useQuery, useQueryClient } from "@tanstack/react-query";
import { StudioHttpError, type StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import { observeActivityDefinitions } from "../activity-definitions/activityDefinitionObservability";
import {
  createActivityUpgradeReceiptId, errorCode, isOutdatedPlan, mayHaveApplied, unknownOutcomeReceiptId, upgradeErrorMessage
} from "./activityUpgradeModel";
import { applyActivityUpgradeStage, getActivityUpgradePlan, getActivityUpgradeReceipt } from "./activityUpgradesApi";
import type { ActivityUpgradeApplyResult } from "./activityUpgradeTypes";
import { readStepRequests, rememberStepRequest, type StepRequest } from "./stepRequests";

/** Why the last step didn't end normally. */
export type StepProblem =
  | { kind: "failed"; message: string }
  /** The plan can't be used any more. */
  | { kind: "outdated" }
  /** The answer got lost. The step can be sent again once the server says that it never received it. */
  | { kind: "unknown"; stageId: string; canRepeat: boolean };

/** Loads a plan with the results of its steps, and applies steps so that a lost answer never applies one twice. */
export function useUpgradePlan(context: StudioEndpointContext, planId: string) {
  const queryClient = useQueryClient();
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState<StepProblem | null>(null);
  const plan = useQuery({
    queryKey: ["activity-upgrades", context.baseUrl, planId],
    queryFn: ({ signal }) => getActivityUpgradePlan(context, planId, signal)
  });
  const applied = plan.data?.stages.filter(stage => stage.status === "applied").map(stage => stage.stageId) ?? [];
  const resultsKey = ["activity-upgrades", context.baseUrl, planId, "results", applied] as const;
  const results = useQuery({
    queryKey: resultsKey,
    queryFn: ({ signal }) => loadResults(context, planId, applied, signal),
    enabled: applied.length > 0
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
    const request = readStepRequests(planId)[stageId] ?? { idempotencyKey: crypto.randomUUID?.() ?? `${Date.now()}-${Math.random()}` };
    rememberStepRequest(planId, stageId, request);
    try {
      const result = await applyActivityUpgradeStage(context, planId, stageId, request.idempotencyKey);
      rememberStepRequest(planId, stageId, { ...request, receiptId: result.receiptId ?? undefined });
      return null;
    } catch (cause) {
      if (mayHaveApplied(cause)) return check(stageId, { ...request, receiptId: unknownOutcomeReceiptId(cause) ?? undefined });
      return refused(stageId, errorCode(cause), upgradeErrorMessage(cause, "apply this step"));
    }
  }

  async function check(stageId: string, request: StepRequest = readStepRequests(planId)[stageId]): Promise<StepProblem | null> {
    try {
      const receiptId = request.receiptId ?? await createActivityUpgradeReceiptId(planId, request.idempotencyKey);
      const receipt = await getActivityUpgradeReceipt(context, planId, receiptId);
      if (receipt.status === "preparing") return { kind: "unknown", stageId, canRepeat: false };
      if (!receipt.result) return refused(stageId, receipt.rejectionCode, "The server refused this step. Nothing was changed.");
      rememberStepRequest(planId, stageId, { ...request, receiptId });
      return null;
    } catch (cause) {
      return { kind: "unknown", stageId, canRepeat: cause instanceof StudioHttpError && cause.status === 404 };
    }
  }

  /** The server keeps its answer to a key, so a next attempt needs a new one. */
  function refused(stageId: string, code: string | null | undefined, message: string): StepProblem {
    rememberStepRequest(planId, stageId, null);
    return isOutdatedPlan(code) ? { kind: "outdated" } : { kind: "failed", message };
  }

  return {
    plan, results: results.data ?? [], busy, problem,
    apply: (stageId: string) => run(() => apply(stageId)),
    check: (stageId: string) => run(() => check(stageId))
  };
}

/** Only this browser tab knows the receipts. Without one, a step still shows as done, but not with its draft. */
async function loadResults(context: StudioEndpointContext, planId: string, stageIds: string[], signal: AbortSignal): Promise<ActivityUpgradeApplyResult[]> {
  const requests = readStepRequests(planId);
  const receipts = await Promise.all(stageIds.map(stageId => {
    const receiptId = requests[stageId]?.receiptId;
    return receiptId ? getActivityUpgradeReceipt(context, planId, receiptId, signal) : null;
  }));
  return receipts.flatMap(receipt => receipt?.result ? [receipt.result] : []);
}
