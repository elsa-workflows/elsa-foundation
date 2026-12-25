import { expect, test, type Page, type Route } from "@playwright/test";
import type {
  ActivityUpgradeApplyReceipt,
  ActivityUpgradeApplyResult,
  ActivityUpgradePlan
} from "../../../extensions/Workflows/studio/Elsa.Studio.Workflows/Client/src/activity-upgrades/activityUpgradeTypes";

const upgrades = "/workflows/activity-definitions/upgrades";

test("upgrades an activity and the workflow that uses it, across a reload and a visit to the draft", async ({ page }) => {
  const server = await mockServer(page);
  await page.goto(`${upgrades}?definition=dependency`);
  await expect(page.getByLabel("From version")).toHaveValue("dependency-v1");
  await expect(page.getByLabel("To version")).toHaveValue("dependency-v2");
  await page.getByRole("checkbox", { name: "Send invoice", exact: true }).check();
  await page.getByRole("button", { name: "Review upgrade", exact: true }).click();

  await expect(page).toHaveURL(/plan=plan-1/);
  await page.getByRole("button", { name: "Apply", exact: true }).click();
  await expect(page.getByRole("heading", { name: "Publish before you continue" })).toBeVisible();
  // The button is gone, so the keyboard goes on from the step that it applied.
  await expect(page.getByRole("listitem").filter({ hasText: "Send invoice" }).filter({ hasText: "Applied" })).toBeFocused();

  await page.reload();
  const draftLink = page.getByRole("region", { name: "Publish before you continue" }).getByRole("link", { name: "Open the draft" });
  await draftLink.click();
  await expect(page).toHaveURL(/draft=activity-child-draft.*returnPlan=plan-1/);
  await page.goBack();
  await expect(page.getByText("Not published yet", { exact: true })).toBeVisible();
  server.childPublished = true;
  await page.getByRole("button", { name: "Check again", exact: true }).click();
  await expect(page.getByText("Version 2.0.0 is published", { exact: true })).toBeVisible();
  await page.getByRole("button", { name: "Continue", exact: true }).click();

  await expect(page).toHaveURL(/plan=plan-2/);
  await page.getByRole("button", { name: "Apply", exact: true }).click();
  await expect(page.getByText("All steps are applied. Open the drafts to test and publish them.", { exact: true })).toBeVisible();
  await expect(page.getByRole("link", { name: "Open the draft", exact: true })).toHaveAttribute("href", /^\/workflows\/definitions\?/);
});

for (const width of [320, 1440]) test(`fits a ${width}px wide page`, async ({ page }) => {
  await mockServer(page);
  await page.setViewportSize({ width, height: 900 });
  await page.goto(`${upgrades}?definition=dependency`);
  await expect(page.getByRole("checkbox", { name: "Invoice approval", exact: true })).toBeChecked();
  expect(await scrollsSideways(page)).toBe(false);
  await page.getByRole("button", { name: "Review upgrade", exact: true }).click();
  await expect(page.getByRole("button", { name: "Apply", exact: true })).toBeVisible();
  expect(await scrollsSideways(page)).toBe(false);
});

for (const [width, height] of [[390, 700], [1280, 800]]) test(`keeps the step that is worked on in view in a long plan, ${width}px wide`, async ({ page }) => {
  await mockServer(page);
  await page.setViewportSize({ width, height });
  const plan = firstPlan(false);
  const stages = Array.from({ length: 14 }, (_, order) => ({
    ...plan.stages[0], stageId: `stage-${order}`, order, status: order < 11 ? "applied" as const : "ready" as const, receiptId: order < 11 ? `receipt-${order}` : null
  }));
  let result: "refuse" | "lose" | "apply" = "refuse";
  await page.route("**/upgrade-plans/plan-1", route => route.fulfill({ json: { ...plan, stages } }));
  await page.route("**/upgrade-plans/plan-1/receipts/*", async route => {
    const stage = stages.find(item => item.receiptId && route.request().url().endsWith(`/${item.receiptId}`));
    if (!stage) return route.fulfill({ status: 404, json: { title: "Not found" } });
    // The drafts of the steps arrive later than the plan.
    await new Promise(resolve => setTimeout(resolve, 100));
    return route.fulfill({ json: { receiptId: stage.receiptId, stageId: stage.stageId, status: "applied", result: {
      stageId: stage.stageId, drafts: [{ kind: "ActivityDraft", draftId: `draft-${stage.order}`, definitionId: "activity-child" }], awaitingPublications: []
    } } });
  });
  await page.route("**/upgrade-plans/plan-1/apply", route => {
    if (result === "lose") return route.abort();
    if (result === "refuse") return route.fulfill({ status: 403, json: { title: "Forbidden" } });
    Object.assign(stages[11], { status: "applied", receiptId: "receipt-11" });
    return route.fulfill({ json: {} });
  });
  await page.goto(`${upgrades}?plan=plan-1`);
  await expect(page.getByRole("link", { name: "Open the draft" })).toHaveCount(11);
  const step = page.getByRole("region", { name: "Steps" }).getByRole("listitem").nth(11);
  const apply = page.getByRole("button", { name: "Apply", exact: true });

  await apply.focus();
  await apply.press("Enter");
  await expect(step.getByRole("alert")).toHaveText("You don't have permission to apply this step.");
  await expect(step).toBeInViewport({ ratio: 1 });
  await expect(apply).toBeFocused();

  result = "lose";
  await apply.press("Enter");
  await expect(step.getByRole("alert")).toHaveText("The server never received this step.");
  await expect(step).toBeInViewport({ ratio: 1 });
  const retry = step.getByRole("button", { name: "Try again", exact: true });
  await expect(retry).toBeFocused();

  result = "apply";
  await retry.press("Enter");
  await expect(page.getByRole("link", { name: "Open the draft" })).toHaveCount(12);
  await expect(step).toBeFocused();
  await expect(step).toBeInViewport({ ratio: 1 });
});

const scrollsSideways = (page: Page) => page.evaluate(() => document.documentElement.scrollWidth > document.documentElement.clientWidth);

/** A workflow uses the activity "Send invoice", which uses "Create invoice", which has a second version. */
async function mockServer(page: Page) {
  const state = { childApplied: false, childPublished: false, workflowApplied: false };
  const childResult: ActivityUpgradeApplyResult = {
    planId: "plan-1", stageId: "stage-child", receiptId: "receipt-child", status: "awaitingPublication", appliedAt: "2026-07-19T04:10:00Z", diagnostics: [],
    drafts: [{ kind: "ActivityDraft", draftId: "activity-child-draft", definitionId: "activity-child", revision: 1, created: true, sourceVersionId: "activity-child-v1" }],
    awaitingPublications: [{
      draftKind: "ActivityDraft", draftId: "activity-child-draft", definitionId: "activity-child", revision: 1,
      sourceVersionId: "activity-child-v1", requiredByStageIds: ["stage-workflow"]
    }]
  };
  const workflowResult: ActivityUpgradeApplyResult = {
    planId: "plan-2", stageId: "stage-workflow", receiptId: "receipt-workflow", status: "applied", appliedAt: "2026-07-19T04:20:00Z", diagnostics: [],
    drafts: [{ kind: "WorkflowDraft", draftId: "workflow-draft", definitionId: "workflow", revision: 8, created: false }], awaitingPublications: []
  };
  const receipt = (result: ActivityUpgradeApplyResult): ActivityUpgradeApplyReceipt => ({
    receiptId: result.receiptId!, planId: result.planId, stageId: result.stageId!, status: "applied",
    createdAt: result.appliedAt, updatedAt: result.appliedAt, result, diagnostics: []
  });
  const child = { kind: "ActivityVersion", definitionId: "activity-child", versionId: "activity-child-v1", version: "1.0.0" };
  const activity = (definitionId: string, displayName: string) => ({
    definition: { definitionId, displayName, contentAuthority: { kind: "design" } }, lifecycle: { draftCount: 0, versionCount: 2 }, actions: []
  });
  const version = (definitionId: string, number: number, publishedAt: string) => ({
    version: { versionId: `${definitionId}-v${number}`, definitionId, version: `${number}.0.0`, lifecycle: "active", publishedAt }, actions: []
  });
  const items = (...values: unknown[]) => ({ items: values, hasMore: false, continuation: null });
  const answers: Record<string, () => unknown> = {
    "GET /capabilities": () => ({ capabilities: [{ id: "elsa.api.activity-design", contractVersion: "1", links: [
      { rel: "activity-definitions", href: "design/activities/definitions" },
      { rel: "activity-definition", href: "design/activities/definitions/{definitionId}", templated: true },
      { rel: "activity-definition-versions", href: "design/activities/definitions/{definitionId}/versions", templated: true },
      { rel: "activity-definition-version", href: "design/activities/versions/{versionId}", templated: true },
      { rel: "activity-upgrade-plans", href: "design/activities/upgrade-plans" },
      { rel: "activity-upgrade-plan", href: "design/activities/upgrade-plans/{planId}", templated: true },
      { rel: "activity-upgrade-plan-apply", href: "design/activities/upgrade-plans/{planId}/apply", templated: true },
      { rel: "activity-upgrade-apply-receipt", href: "design/activities/upgrade-plans/{planId}/receipts/{receiptId}", templated: true },
      { rel: "activity-upgrade-plan-refresh", href: "design/activities/upgrade-plans/{planId}/refresh", templated: true }
    ] }, { id: "elsa.api.workflow-design", contractVersion: "1", links: [{ rel: "workflow-definitions", href: "design/workflows/definitions" }] }] }),
    "GET /design/activities/definitions": () => items(activity("dependency", "Create invoice")),
    "GET /design/activities/definitions/dependency": () => activity("dependency", "Create invoice"),
    "GET /design/activities/definitions/activity-child": () => activity("activity-child", "Send invoice"),
    "GET /design/workflows/definitions/workflow": () => ({ definition: { id: "workflow", name: "Invoice approval" }, draft: null, versions: [] }),
    "GET /design/activities/definitions/dependency/versions": () => items(version("dependency", 1, "2026-07-01T00:00:00Z"), version("dependency", 2, "2026-07-02T00:00:00Z")),
    "GET /design/activities/definitions/activity-child/versions": () => items(version("activity-child", 1, "2026-07-01T00:00:00Z"),
      ...state.childPublished ? [version("activity-child", 2, "2026-07-19T04:15:00Z")] : []),
    "GET /design/activities/versions/activity-child-v2": () => ({ versionId: "activity-child-v2", version: "2.0.0", sourceDraftId: "activity-child-draft" }),
    "GET /design/activities/versions/dependency-v1/dependencies": () => ({ nextCursor: null, items: [
      { owner: child, path: [] }, { owner: { kind: "WorkflowDraft", definitionId: "workflow", draftId: "workflow-draft" }, path: [child] }
    ] }),
    "POST /design/activities/upgrade-plans": () => firstPlan(false),
    "GET /design/activities/upgrade-plans/plan-1": () => firstPlan(state.childApplied),
    "POST /design/activities/upgrade-plans/plan-1/apply": () => { state.childApplied = true; return childResult; },
    "GET /design/activities/upgrade-plans/plan-1/receipts/receipt-child": () => receipt(childResult),
    "POST /design/activities/upgrade-plans/plan-1/refresh": () => secondPlan(false),
    "GET /design/activities/upgrade-plans/plan-2": () => secondPlan(state.workflowApplied),
    "POST /design/activities/upgrade-plans/plan-2/apply": () => { state.workflowApplied = true; return workflowResult; },
    "GET /design/activities/upgrade-plans/plan-2/receipts/receipt-workflow": () => receipt(workflowResult)
  };
  const answer = (route: Route) => {
    const request = route.request();
    const found = answers[`${request.method()} ${new URL(request.url()).pathname}`];
    return found ? route.fulfill({ json: found() }) : route.fulfill({ status: 404, json: { title: "Not found" } });
  };
  await page.route("**/capabilities", answer);
  await page.route("**/design/**", (route, request) => request.resourceType() === "fetch" ? answer(route) : route.fallback());
  return state;
}

function firstPlan(applied: boolean): ActivityUpgradePlan {
  return {
    ...planBase("plan-1", applied ? "awaitingPublication" : "ready"),
    steps: [{
      ...step("stage-child", 10), target: { kind: "ActivityDraft", definitionId: "activity-child", sourceVersionId: "activity-child-v1" }, action: "cloneActivityVersion",
      resultingDiff: { compatibility: "breaking", requiredBump: "major", behaviorChanged: true, summary: { breaking: 1, additive: 0, nonBehavioral: 0, warnings: 0 } }
    }, step("stage-workflow", 20)],
    stages: [
      { stageId: "stage-child", order: 10, status: applied ? "applied" : "ready", receiptId: applied ? "receipt-child" : null, stepIds: ["step-stage-child"], dependsOnStageIds: [] },
      { stageId: "stage-workflow", order: 20, status: "awaitingPublication", stepIds: ["step-stage-workflow"], dependsOnStageIds: ["stage-child"] }
    ]
  };
}

function secondPlan(applied: boolean): ActivityUpgradePlan {
  return {
    ...planBase("plan-2", applied ? "applied" : "ready"),
    steps: [step("stage-workflow", 10)],
    stages: [{ stageId: "stage-workflow", order: 10, status: applied ? "applied" : "ready", receiptId: applied ? "receipt-workflow" : null, stepIds: ["step-stage-workflow"], dependsOnStageIds: [] }],
    predecessorPlanId: "plan-1"
  };
}

function planBase(planId: string, status: ActivityUpgradePlan["status"]): ActivityUpgradePlan {
  return {
    planId, status, createdAt: "2026-07-19T04:00:00Z", expiresAt: "2026-07-19T04:30:00Z",
    replacements: [{
      from: { definitionId: "dependency", versionId: "dependency-v1", version: "1.0.0", templateHash: "hash-1" },
      to: { definitionId: "dependency", versionId: "dependency-v2", version: "2.0.0", templateHash: "hash-2" }
    }],
    expectedSnapshots: [], steps: [], stages: [], diagnostics: [], predecessorPlanId: null, successorPlanId: null
  };
}

function step(stageId: string, order: number): ActivityUpgradePlan["steps"][number] {
  return {
    stepId: `step-${stageId}`, stageId, order, action: "updateDraft",
    target: { kind: "WorkflowDraft", definitionId: "workflow", draftId: "workflow-draft", revision: 7 },
    dependsOnStepIds: [], replacements: [{ occurrenceId: "node", fromVersionId: "dependency-v1", toVersionId: "dependency-v2" }],
    expectedRevision: 7, expectedDefinitionHeadVersionId: "workflow-v3", resultingDiff: null, diagnostics: []
  };
}
