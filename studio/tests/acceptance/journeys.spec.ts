import { memoryOnlyStorageJourney } from "./memoryOnlyStorageJourney";
import { nullPoliciesJourney } from "./nullPoliciesJourney";
import { standaloneHttpTriggerJourney } from "./standaloneHttpTriggerJourney";
import { timelineDiagnosticsJourney } from "./timelineDiagnosticsJourney";
import { scopedExpressionReferencesJourney } from "./scopedExpressionReferencesJourney";
import { activityValidationReportingJourney } from "./activityValidationReportingJourney";
import { nativeBlockValidationJourney } from "./nativeBlockValidationJourney";
import { setOutputJourney } from "./setOutputJourney";
import { namedBlocksJourney } from "./namedBlocksJourney";
import { blockPromotionJourney } from "./blockPromotionJourney";
import { bpmnNamedBlocksJourney } from "./bpmnNamedBlocksJourney";
import { authoredActivityNamesJourney } from "./authoredActivityNamesJourney";
import { cleanupDashboardJourney } from "./dashboardJourneySupport";
import { nativeDashboardsJourney } from "./nativeDashboardsJourney";
import { dashboardComparisonJourney } from "./dashboardComparisonJourney";
import { dashboardHomeJourney } from "./dashboardHomeJourney";
import { homeRunHealthJourney } from "./homeRunHealthJourney";
import { activityDefinitionTitleJourney } from "./activityDefinitionTitleJourney";
import { activityVersionChangeJourney } from "./activityVersionChangeJourney";
import { collectionVariableDefaultsJourney } from "./collectionVariableDefaultsJourney";
import { installedActivityTestRunJourney } from "./installedActivityTestRunJourney";
import { publishedActivityTestRunJourney } from "./publishedActivityTestRunJourney";
import { tabbedSecretsJourney } from "./tabbedSecretsJourney";
import { templateToastJourney } from "./templateToastJourney";
import { executableActivityBindingsJourney, executableDesignerJourney } from "./executableDesignerJourney";
import { compactInputsJourney } from "./compactInputsJourney";
import { workflowFoldersJourney } from "./workflowFoldersJourney";
import { executionNavigationJourney } from "./executionNavigationJourney";
import { historyOccurrenceQualificationJourney } from "./historyOccurrenceQualificationJourney";
import { nativeHistoryOwnersJourney } from "./nativeHistoryOwnersJourney";
import { timerHistoryJourney } from "./timerHistoryJourney";
import { runCancellationJourney } from "./runCancellationJourney";
import { timelineSelectionJourney } from "./timelineSelectionJourney";
import { playbackTransportJourney, playbackSeekingJourney, playbackLiveWaitJourney, playbackCoverageJourney } from "./activityPlaybackJourney";
import { writeFileSync } from "node:fs";
import { expect, test, type APIRequestContext, type Locator, type Page, type TestInfo } from "@playwright/test";
import { userTaskAuthoringJourney } from "./userTaskAuthoringJourney";
import { userTaskGroupedInputsJourney } from "./userTaskGroupedInputsJourney";
import { userTasksJourney } from "./userTasksJourney";
import { userTaskFormsJourney } from "./userTaskFormsJourney";
import { decisionsJourney } from "./decisionsJourney";
import { startTriggerPlacementJourney } from "./startTriggerPlacementJourney";
import { settingsTabsJourney } from "./settingsTabsJourney";
import { assertToastPlacementHolds, holdToastForPlacement, releaseToastPlacementHolds } from "./toastPlacementControl";
import { structuredLogsJourney } from "./structuredLogsJourney";
import { activityDataCopyJourney } from "./activityDataCopyJourney";
import { activityDataMembersJourney } from "./activityDataMembersJourney";
import { activityDataSourcesJourney } from "./activityDataSourcesJourney";
import { activityExpressionInsertionJourney, expressionModulePreservationJourney } from "./activityExpressionInsertionJourney";
import { numericBindingJourney } from "./numericBindingJourney";
import { objectVariableDefaultJourney } from "./objectVariableDefaultJourney";
import { typedVariableCompletionJourney } from "./typedVariableCompletionJourney";
import { typedCollectionCompletionJourney } from "./typedCollectionCompletionJourney";
import { chooseDataJourney } from "./chooseDataJourney";
import { variableRenameJourney } from "./variableRenameJourney";
import { variableLifecycleJourney } from "./variableLifecycleJourney";
import { hiddenInstalledActivityJourney } from "./installedActivityJourney";
import { structuredLogsReadabilityJourney } from "./structuredLogsReadabilityJourney";
import { phoneContentJourney } from "./phoneContentJourney";
import { scriptVariableWritesJourney } from "./scriptVariableWritesJourney";
import { timeZoneJourney } from "./timeZoneJourney";
import { stepWorkflowStateJourney } from "./stepWorkflowStateJourney";
import { logStepJourney } from "./logStepJourney";
import { runErrorStepNamesJourney } from "./runErrorStepNamesJourney";
import { switchMatchAnyJourney } from "./switchMatchAnyJourney";

async function capture(page: Page, info: TestInfo, name: string) {
  await assertToastPlacementHolds(page);
  await expect.poll(() => page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true);
  const viewportWidth = page.viewportSize()?.width ?? await page.evaluate(() => innerWidth);
  if (viewportWidth <= 1024) {
    const overlaps = await page.locator(".sidebar .nav-section a, .sidebar .nav-group-toggle").evaluateAll(nodes => {
      const bounds = nodes.map(node => ({ label: node.textContent?.trim(), box: node.getBoundingClientRect() })).filter(item => item.box.width > 0 && item.box.height > 0).sort((a, b) => a.box.left - b.box.left);
      return bounds.slice(1).flatMap((item, index) => item.box.left < bounds[index].box.right - 1 ? [`${bounds[index].label} overlaps ${item.label}`] : []);
    });
    expect(overlaps, "Horizontal navigation destinations must not overlap").toEqual([]);
  }
  const screenshot = info.outputPath(`${name}.png`);
  await page.screenshot({ path: screenshot, fullPage: true, animations: "disabled" });
  await info.attach(`${name}.png`, { path: screenshot, contentType: "image/png" });
  const aria = info.outputPath(`${name}.aria.yml`);
  writeFileSync(aria, await page.locator("body").ariaSnapshot());
  await info.attach(`${name}.aria.yml`, { path: aria, contentType: "text/yaml" });
  await assertToastPlacementHolds(page);
}

async function expectToastBelowModal(toast: Locator, modalSelector: string) {
  await expect(toast).toBeVisible();
  expect(await toast.evaluate((element, selector) => {
    const bounds = element.getBoundingClientRect();
    const hit = document.elementFromPoint(bounds.x + bounds.width / 2, bounds.y + bounds.height / 2);
    return hit !== null && hit.closest(selector) !== null && hit.closest(".studio-toast") === null;
  }, modalSelector)).toBe(true);
}

/** Connections has loaded: the table when the store holds connections, otherwise the collection's empty state. */
async function expectConnectionsSettled(page: Page) {
  const table = page.getByRole("table", { name: "Connections", exact: true });
  const empty = page.getByRole("heading", { name: "No connections yet", exact: true });
  await expect(table.or(empty)).toBeVisible();
}

async function signIn(page: Page) {
  await page.goto("/workflows/definitions");
  const form = page.locator('form[action="/_elsa/identity/login"]');
  await form.getByLabel(/username/i).fill("admin");
  await form.getByLabel(/password/i).fill("Password123!");
  await form.getByRole("button", { name: /sign in/i }).click();
  await expect(page.getByRole("heading", { name: "Workflow definitions", exact: true })).toBeVisible({ timeout: 60_000 });
}

const browserErrors = new WeakMap<Page, string[]>();
type CreatedWorkflow = { url: string; authorization?: string; id: string };
const createdWorkflows = new WeakMap<Page, CreatedWorkflow[]>();
const ownedCleanups = new WeakMap<Page, Array<() => Promise<void>>>();
const designerDefinitions = new WeakMap<Page, string[]>();

test("native child and compensation history navigation", async ({ page }, info) => nativeHistoryOwnersJourney(page, info, capture, cleanup => ownedCleanups.get(page)!.push(cleanup)));

test("durable timer history and bookmark resumption", async ({ page }, info) => timerHistoryJourney(page, info, capture, cleanup => ownedCleanups.get(page)!.push(cleanup)));
test("cancel waiting runs from the run header and the Runs list", async ({ page }, info) => runCancellationJourney(page, info, capture, cleanup => ownedCleanups.get(page)!.push(cleanup)));

test("recorded activity playback transport", async ({ page }, info) => playbackTransportJourney(page, info, capture, cleanup => ownedCleanups.get(page)!.push(cleanup)));
test("recorded activity playback ordinal seeking", async ({ page }, info) => playbackSeekingJourney(page, info, capture, cleanup => ownedCleanups.get(page)!.push(cleanup)));
test("recorded activity playback live bounds and waits", async ({ page }, info) => playbackLiveWaitJourney(page, info, capture, cleanup => ownedCleanups.get(page)!.push(cleanup)));
test("recorded activity playback coverage and access", async ({ page }, info) => playbackCoverageJourney(page, info, capture, cleanup => ownedCleanups.get(page)!.push(cleanup)));

test("open the user task inbox and publish a reusable form", async ({ page }, info) => userTaskFormsJourney(page, info, capture));
test("user tasks inbox and response", async ({ page }, info) => userTasksJourney(page, info, capture));
test("native dashboard questions and sharing", async ({ page }, info) => nativeDashboardsJourney(page, info, capture));
test("saved dashboard period comparison and membership", async ({ page }, info) => dashboardComparisonJourney(page, info, capture));
test("existing home widgets and layout defaults", async ({ page }, info) => dashboardHomeJourney(page, info, capture));
test("user task authoring and workflow result", async ({ page }, info) => {
  const creations: CreatedWorkflow[] = [];
  createdWorkflows.set(page, creations);
  await userTaskAuthoringJourney(page, info, capture, id => {
    creations.push({ url: `${process.env.UX_BACKEND_URL}/design/workflows/definitions`, id });
  }, cleanup => { ownedCleanups.get(page)!.push(cleanup); });
});

test("user task grouped inputs persist and reopen", async ({ page }, info) => {
  await userTaskGroupedInputsJourney(page, info, capture, cleanup => { ownedCleanups.get(page)!.push(cleanup); });
});
test("activity validation explains and locates graph settings", async ({ page }, info) => activityValidationReportingJourney(page, info, capture));
test("native block validation errors and retry", async ({ page }, info) => nativeBlockValidationJourney(page, info, capture));
test("set output assigns reusable activity output", async ({ page }, info) => {
  const creations: CreatedWorkflow[] = [];
  createdWorkflows.set(page, creations);
  await setOutputJourney(page, info, capture, id => {
    creations.push({ url: `${process.env.UX_BACKEND_URL}/design/workflows/definitions`, id });
  });
});

test("nullability defaults and execution diagnostics", async ({ page }, info) => {
  test.setTimeout(360_000);
  const creations: CreatedWorkflow[] = [];
  createdWorkflows.set(page, creations);
  await nullPoliciesJourney(page, info, capture, id => creations.push({ url: `${process.env.UX_BACKEND_URL}/design/workflows/definitions`, id }));
});

test("exact published activity Test Run shows committed results", async ({ page }, info) => publishedActivityTestRunJourney(page, info, capture));
test("installed activity runs on its own from Studio", async ({ page }, info) => installedActivityTestRunJourney(page, info, capture));

test("activity definition identity survives reopening", async ({ page }, info) => activityDefinitionTitleJourney(page, info, capture));
test("review and apply an exact activity version change", async ({ page }, info) => {
  const creations: CreatedWorkflow[] = [];
  createdWorkflows.set(page, creations);
  await activityVersionChangeJourney(page, info, capture, id => creations.push({ url: `${process.env.UX_BACKEND_URL}/design/workflows/definitions`, id }));
});
test("collection variable defaults", async ({ page }, info) => collectionVariableDefaultsJourney(page, info, capture));

test("business decisions authoring and explanations", async ({ page }, info) => decisionsJourney(page, info, capture));
test("start trigger placement and recovery", async ({ page }, info) => startTriggerPlacementJourney(page, info, capture));
test("settings tabs and preserved edits", async ({ page }, info) => settingsTabsJourney(page, info, capture));
test("structured logs table accessibility", async ({ page }, info) => structuredLogsJourney(page, info, capture));
test("structured logs readability and recovery", async ({ page }, info) => structuredLogsReadabilityJourney(page, info, capture));
test("phone authoring and settings content priority", async ({ page }, info) => phoneContentJourney(page, info, capture));
test("executable activity bindings fit the inspector", async ({ page }, info) => {
  await executableActivityBindingsJourney(page, info, capture, id => designerDefinitions.get(page)!.push(id));
});

test.afterEach(async ({ page, playwright }, info) => {
  const failures: string[] = [];
  // Auxiliary releases fail independently so every owned record still receives cleanup.
  try { await cleanupDashboardJourney(page); } catch { failures.push("dashboard-cleanup-failed"); }
  try { await releaseToastPlacementHolds(page); } catch { failures.push("toast-release-failed"); }
  const creations = createdWorkflows.get(page) ?? [];
  const designerIds = designerDefinitions.get(page) ?? [];
  const base = process.env.ELSA_WORKBENCH_URL!;
  const owned: CreatedWorkflow[] = [
    ...creations,
    ...designerIds.map(id => ({ id, url: `${base}/design/workflows/definitions` }))
  ];
  // Close journey-owned records before deleting their workflow definitions.
  for (const cleanup of ownedCleanups.get(page) ?? []) {
    try { await cleanup(); } catch { failures.push("request-failed"); }
  }
  const receipts: Array<{ id: string; status?: number; error?: string }> = [];
  let context: APIRequestContext | undefined;
  try {
    if (owned.length) context = await playwright.request.newContext({ storageState: await page.context().storageState(), timeout: 5_000 });
    for (const item of owned) {
      try {
        const removed = await context!.delete(`${item.url}/${encodeURIComponent(item.id)}`, {
          timeout: 5_000,
          headers: item.authorization ? { Authorization: item.authorization } : undefined
        });
        receipts.push({ id: item.id, status: removed.status() });
      } catch {
        receipts.push({ id: item.id, error: "request-failed" });
      }
    }
  } catch {
    receipts.push(...owned.map(item => ({ id: item.id, error: "request-failed" })));
  } finally {
    if (context) {
      try { await context.dispose(); } catch { failures.push("request-failed"); }
    }
  }
  try {
    await info.attach("owned-definition-cleanup", { body: JSON.stringify({ ownedIds: owned.map(item => item.id), receipts }), contentType: "application/json" });
  } catch {
    failures.push("receipt-attachment-failed");
  }
  expect(receipts.filter(item => item.error || !item.status || item.status < 200 || item.status >= 300), "Every owned definition cleanup succeeds").toEqual([]);
  expect(failures, "Journey cleanup").toEqual([]);
  expect(browserErrors.get(page), "Uncaught browser errors").toEqual([]);
});

test.beforeEach(async ({ page }, info) => {
  const reportedAppearance = ["feature filtering and settings dialogs", "executable activity bindings fit the inspector"].includes(info.title);
  const authoredNamesTheme = ["explicit authored activity names survive publication and execution", "named blocks across graph authoring", "named blocks preserve declared expression results", "named blocks promote to reusable activities"].includes(info.title)
    ? info.project.use.colorScheme === "dark" ? "builtin:graphite" : "builtin:porcelain"
    : undefined;
  await page.addInitScript(({ mode, reportedAppearance, authoredNamesTheme }) => {
    if (reportedAppearance) localStorage.setItem("elsa-studio-theme", "classic");
    else if (authoredNamesTheme) localStorage.setItem("elsa-studio-theme", authoredNamesTheme);
    else localStorage.removeItem("elsa-studio-theme");
    if (authoredNamesTheme) {
      localStorage.removeItem("elsa-studio-workspace-style");
      localStorage.removeItem("elsa-studio-color-scheme");
    } else localStorage.setItem("elsa-studio-workspace-style", reportedAppearance ? "minimal" : "linen");
    localStorage.setItem("elsa-studio-theme-mode", mode);
  }, { mode: info.project.use.colorScheme ?? "light", reportedAppearance, authoredNamesTheme });
  designerDefinitions.set(page, []);
  const errors: string[] = [];
  browserErrors.set(page, errors);
  ownedCleanups.set(page, []);
  const observeErrors = (owned: Page) => owned.on("pageerror", error => errors.push(`${owned.url()}: ${error.message}`));
  page.context().pages().forEach(observeErrors);
  page.context().on("page", observeErrors);
  // Keep browser runtime errors actionable without accepting an assertion-only green result.
  await info.attach("source", { body: process.env.UX_SOURCE_SHA ?? "unknown", contentType: "text/plain" });
  await signIn(page);
  if (reportedAppearance) {
    await expect(page.locator("html")).toHaveAttribute("data-theme", "classic");
    await expect(page.locator("html")).toHaveAttribute("data-color-scheme", "classic");
    await expect(page.locator("html")).toHaveAttribute("data-workspace-style", "minimal");
  }
  if (authoredNamesTheme) {
    await expect(page.locator("html")).toHaveAttribute("data-theme", authoredNamesTheme);
    await expect(page.locator("html")).toHaveAttribute("data-color-scheme", authoredNamesTheme);
    await expect(page.locator("html")).toHaveAttribute("data-workspace-style", "minimal");
    await expect(page.locator("html")).toHaveAttribute("data-theme-mode", info.project.use.colorScheme ?? "light");
    await info.attach("authored-name-appearance", { body: JSON.stringify({
      theme: await page.locator("html").getAttribute("data-theme"),
      colorScheme: await page.locator("html").getAttribute("data-color-scheme"),
      workspaceStyle: await page.locator("html").getAttribute("data-workspace-style"),
      mode: await page.locator("html").getAttribute("data-theme-mode"),
      viewport: page.viewportSize()
    }), contentType: "application/json" });
  }
  const main = page.getByRole("main");
  await expect(page).toHaveURL(url => url.pathname === "/workflows/definitions");
  const empty = main.getByRole("heading", { name: "No active workflow definitions in All workflows", exact: true });
  const populated = main.getByRole("table", { name: "Workflow definitions", exact: true });
  await expect(empty.or(populated)).toBeVisible();
  if (await populated.isVisible()) {
    await expect(populated).toHaveAttribute("aria-busy", "false");
    expect(await populated.getByRole("row").count(), "Populated readiness includes a real data row").toBeGreaterThan(1);
  }
  // This first journey in each serial project still owns the strict empty-store fixture proof.
  if (info.title === "user tasks inbox and response") await expect(empty).toBeVisible();
  await capture(page, info, "reference");
});

test("feature filtering and settings dialogs", async ({ page }, info) => {
  await page.goto("/features");
  const list = page.locator(".feature-management-list");
  const filter = page.getByRole("searchbox", { name: "Filter features", exact: true });
  const allFeatures = page.getByRole("navigation", { name: "Feature views", exact: true })
    .getByRole("button", { name: "All features", exact: true });
  for (const host of ["Server", "Studio"]) {
    await page.getByRole("tablist", { name: "Hosts" }).getByRole("tab", { name: new RegExp(`^${host}`) }).click();
    await allFeatures.click();
    await expect(list.locator(".feature-management-card").first()).toBeVisible();
    await filter.fill("no-such-feature-acceptance");
    const message = list.getByText("No features match this filter.", { exact: true });
    await expect(message).toBeVisible();
    await message.scrollIntoViewIfNeeded();
    const alignment = await message.evaluate(element => {
      const heading = document.querySelector(".feature-management-list-heading strong");
      if (!heading) throw new Error("Feature list heading is missing.");
      const text = document.createRange();
      text.selectNodeContents(element);
      return {
        messageLeft: text.getBoundingClientRect().left,
        headingLeft: heading.getBoundingClientRect().left
      };
    });
    expect(Math.abs(alignment.messageLeft - alignment.headingLeft)).toBeLessThanOrEqual(1);
    await capture(page, info, `features-${host.toLowerCase()}-no-matches`);
    await filter.fill("");
    await expect(message).toBeHidden();
    await expect(list.locator(".feature-management-card").first()).toBeVisible();
    await list.locator(".feature-management-card").first().scrollIntoViewIfNeeded();
    await capture(page, info, `features-${host.toLowerCase()}-populated`);
  }

  await page.getByRole("tablist", { name: "Hosts" }).getByRole("tab", { name: /^Server/ }).click();
  await allFeatures.click();
  await filter.fill("Workflows Runtime EF Core Executable Artifact Persistence");
  await list.getByRole("button", { name: /^Workflows Runtime EF Core Executable Artifact Persistence/ }).click();
  const edit = page.getByRole("button", { name: "Edit settings", exact: true });
  await edit.click();
  const settings = page.getByRole("dialog", { name: "Workflows Runtime EF Core Executable Artifact Persistence", exact: true });
  await expect(settings).toBeVisible();
  await capture(page, info, "feature-settings-dialog");
  await settings.getByRole("button", { name: "Close dialog", exact: true }).click({ timeout: 10_000 });
  await expect(settings).toBeHidden();
  await edit.click();
  await settings.getByLabel(/^Workflow executable cache capacity/).fill("96");
  await settings.getByRole("button", { name: "Save", exact: true }).click();
  await expect(settings).toBeHidden();
  await edit.click();
  await expect(settings.getByLabel(/^Workflow executable cache capacity/)).toHaveValue("96");
  await settings.getByRole("button", { name: "Close dialog", exact: true }).click({ timeout: 10_000 });
  await page.getByRole("button", { name: "Review changes", exact: true }).click();
  const review = page.getByRole("dialog", { name: "Review changes", exact: true });
  await expect(review).toBeVisible();
  await capture(page, info, "feature-impact-dialog");
  await review.getByRole("button", { name: "Cancel", exact: true }).click();
  await expect(review).toBeHidden();
});

test("collections and connection creation", async ({ page }, info) => {
  const stamp = `${info.project.name}-${Date.now()}`;
  await page.goto("/workflows/activity-definitions");
  await expect(page.getByRole("table", { name: "Activity Definitions", exact: true }).or(page.getByRole("heading", { name: "No designed activities yet", exact: true }))).toBeVisible();
  await capture(page, info, "library-initial");
  await page.goto("/security/connections");
  await expect(page.getByRole("region", { name: "Connections management", exact: true }).getByRole("heading", { name: "Connections", exact: true })).toBeVisible();
  // A fresh run starts with no connections; later projects use the same disposable store and exercise search recovery.
  const search = page.getByRole("searchbox", { name: /search connections/i });
  await expect(search).toBeVisible();
  await search.fill(`absent-${stamp}`);
  await expect(page.getByRole("button", { name: /clear search/i })).toBeVisible();
  await capture(page, info, "no-matches");
  await page.getByRole("button", { name: /clear search/i }).press("Enter");
  await expect(search).toHaveValue("");
  // An empty store shows the collection's empty state with its own New connection action. desktop-light runs first on the
  // fresh store, so it must show it; a project that runs after one that created a connection shows the table.
  const connectionsEmpty = page.getByRole("region", { name: "Connections management", exact: true }).getByRole("status")
    .filter({ has: page.getByRole("heading", { name: "No connections yet", exact: true }) });
  await expectConnectionsSettled(page);
  await capture(page, info, "connections-list");
  if (info.project.name === "desktop-light" || await connectionsEmpty.isVisible()) {
    await expect(connectionsEmpty).toBeVisible();
    await expect(connectionsEmpty.getByText("Connect a service to use it in your workflows.", { exact: true })).toBeVisible();
    await expect(connectionsEmpty.getByRole("button", { name: "New connection", exact: true })).toBeVisible();
  }

  await page.goto("/security/secrets");
  const secretName = `DbConnectionString-${stamp}`;
  await page.getByRole("button", { name: "New secret", exact: true }).first().click();
  const secret = page.getByRole("dialog", { name: "New secret", exact: true });
  const technicalName = secret.getByLabel("Technical name", { exact: true });
  await technicalName.fill(` ${secretName} `);
  await technicalName.press("Tab");
  await expect(technicalName).toHaveValue(secretName);
  await capture(page, info, "secret-create");
  await secret.getByLabel("Value", { exact: true }).fill("disposable-acceptance-value");
  await secret.getByRole("button", { name: "Create", exact: true }).click();
  await expect(secret).toBeHidden();
  await expect(page.locator(".studio-toast").filter({ hasText: "Secret created." })).toBeVisible();
  const secretHold = await holdToastForPlacement(page, page.locator(".studio-toast").filter({ hasText: "Secret created." }));
  await expect(page.locator(".studio-alert-dismissible")).toHaveCount(0);
  await capture(page, info, "secret-created-toast");
  // Secrets and Connections open the shared Studio dialog; the shared toast must stay below it and its overlay, which
  // Radix renders as the dialog's sibling.
  const createdSecretRow = page.getByRole("row").filter({ hasText: secretName });
  await createdSecretRow.getByRole("button", { name: `Actions for ${secretName}`, exact: true }).click();
  await page.getByRole("menuitem", { name: "Rotate", exact: true }).click();
  const rotate = page.getByRole("dialog", { name: "Rotate secret", exact: true });
  await expect(rotate).toBeVisible();
  await expectToastBelowModal(page.locator(".studio-toast").filter({ hasText: "Secret created." }), ".studio-dialog-overlay, .studio-dialog");
  await capture(page, info, "secret-dialog-over-toast");
  await rotate.getByRole("button", { name: "Cancel", exact: true }).click();
  await expect(rotate).toBeHidden();

  // Follow the shell navigation so notification history stays in the same mounted host session.
  const integrations = page.locator(".sidebar").getByRole("button", { name: "Integrations", exact: true });
  await expect(integrations).toBeVisible();
  if (await integrations.getAttribute("aria-expanded") === "false") await integrations.press("Enter");
  await page.getByRole("link", { name: "Connections", exact: true }).press("Enter");
  const openConnection = page.getByRole("button", { name: "New connection", exact: true }).first();
  await expect(openConnection).toBeEnabled();
  await openConnection.press("Enter");
  const dialog = page.getByRole("dialog", { name: "New connection", exact: true });
  const name = dialog.getByLabel("Name", { exact: true });
  await expect(name).toBeFocused();
  await name.fill("invalid name");
  await dialog.getByLabel("Auth scheme", { exact: true }).selectOption("api-key");
  await dialog.getByLabel("Existing secret for API key", { exact: true }).selectOption(secretName);
  await dialog.getByLabel("Base URL", { exact: true }).fill("https://example.invalid");
  await expect(dialog.getByRole("button", { name: "Create", exact: true })).toBeDisabled();
  await expect(name).toHaveAttribute("aria-invalid", "true");
  await name.scrollIntoViewIfNeeded();
  // Visibility alone cannot detect a toast painting over the dialog or intercepting its footer.
  await expectToastBelowModal(page.locator(".studio-toast").filter({ hasText: "Secret created." }), ".studio-dialog-overlay, .studio-dialog");
  await name.click();
  await expect(name).toBeFocused();
  await capture(page, info, "invalid-name");
  await secretHold.release();
  await name.fill(`qa-${stamp}`);
  await dialog.getByRole("button", { name: "Create", exact: true }).click();
  await expect(dialog).toBeHidden();
  await expect(page.getByRole("dialog")).toHaveCount(0);
  await expect(page.locator(".studio-toast").filter({ hasText: `Connection 'qa-${stamp}' created.` })).toBeVisible();
  const connectionHold = await holdToastForPlacement(page, page.locator(".studio-toast").filter({ hasText: `Connection 'qa-${stamp}' created.` }));
  await expect(page.locator(".studio-alert-dismissible")).toHaveCount(0);
  const createdRow = page.getByRole("row").filter({ hasText: `qa-${stamp}` });
  await expect(createdRow).toBeVisible();
  // The whole row opens the connection (shared row activation), so the name is plain text in its cell.
  const createdName = createdRow.getByRole("cell").first().getByText(`qa-${stamp}`, { exact: true });
  // A table can stay inside the viewport while its flexible name column collapses to one character.
  expect((await createdName.boundingBox())!.width).toBeGreaterThan(100);
  expect((await createdRow.boundingBox())!.height).toBeLessThan(160);
  await expect(page.getByRole("dialog")).toHaveCount(0);
  await expect(page.getByRole("button", { name: "New connection", exact: true }).first()).toBeFocused();
  await capture(page, info, "completed");
  // A toast must not obscure the primary action or the shell chrome. Keyboard focus alone
  // cannot detect the pointer obstruction caused by the former top-right placement.
  const toastHost = page.locator(".studio-toast-host");
  await expect(toastHost).toBeVisible();
  const assertToastPlacement = async () => expect.poll(() => openConnection.evaluate(button => {
    const action = button.getBoundingClientRect();
    const stack = document.querySelector(".studio-toast-host")!.getBoundingClientRect();
    const dock = document.querySelector(".bottom-panel")!.getBoundingClientRect();
    const header = document.querySelector(".topbar")!.getBoundingClientRect();
    const hit = document.elementFromPoint(action.x + action.width / 2, action.y + action.height / 2);
    return {
      clickable: hit !== null && button.contains(hit),
      overlapsAction: stack.left < action.right && stack.right > action.left && stack.top < action.bottom && stack.bottom > action.top,
      aboveDock: stack.bottom <= dock.top - 10,
      belowHeader: stack.top >= header.bottom,
      withinViewport: stack.left >= 0 && stack.right <= innerWidth && stack.top >= 0
    };
  })).toEqual({ clickable: true, overlapsAction: false, aboveDock: true, belowHeader: true, withinViewport: true });
  await assertToastPlacement();
  await capture(page, info, "primary-action-with-toasts");
  await page.getByRole("button", { name: "Expand bottom panel", exact: true }).click();
  await assertToastPlacement();
  await expect(page.locator(".studio-toast").filter({ hasText: `Connection 'qa-${stamp}' created.` })).toBeVisible();
  await capture(page, info, "toasts-above-expanded-dock");
  await page.getByRole("button", { name: "Collapse bottom panel", exact: true }).click();
  await assertToastPlacement();
  await openConnection.click();
  await expect(dialog).toBeVisible();
  await expect(name).toBeFocused();
  await dialog.getByRole("button", { name: "Cancel", exact: true }).click();
  await expect(dialog).toBeHidden();
  await expect(page.getByRole("dialog")).toHaveCount(0);
  const confirmation = page.locator(".studio-toast").filter({ hasText: `Connection 'qa-${stamp}' created.` });
  await expect(page.locator('.studio-toast-live[aria-live="polite"]')).toContainText(`Connection 'qa-${stamp}' created.`);
  await page.getByRole("button", { name: "Expand bottom panel", exact: true }).click();
  await page.getByRole("button", { name: "Maximize bottom panel", exact: true }).click();
  await expect(confirmation).toBeVisible();
  await expect.poll(() => toastHost.evaluate(host => {
    const stack = host.getBoundingClientRect();
    const header = document.querySelector(".topbar")!.getBoundingClientRect();
    return stack.top >= header.bottom && stack.bottom <= innerHeight && stack.left >= 0 && stack.right <= innerWidth;
  })).toBe(true);
  await capture(page, info, "toasts-over-maximized-dock");
  await connectionHold.release();
  while (await page.locator(".studio-toast").count()) {
    await page.locator(".studio-toast").first().getByRole("button", { name: "Dismiss notification", exact: true }).press("Enter");
  }
  await expect(confirmation).toHaveCount(0);
  const restoreDock = page.getByRole("button", { name: "Restore bottom panel", exact: true });
  await expect(restoreDock).toBeFocused();
  await restoreDock.press("Enter");
  await page.getByRole("button", { name: "Collapse bottom panel", exact: true }).click();
  await page.getByRole("button", { name: /^Notifications, \d+ unread$/ }).press("Enter");
  const history = page.getByRole("dialog", { name: "Notifications", exact: true });
  await expect(history).toBeVisible();
  await expect(history).toContainText("Secret created.");
  await expect(history).toContainText(`Connection 'qa-${stamp}' created.`);
  await expect(page.locator(".studio-toast")).toHaveCount(0);
  await capture(page, info, "notification-history");
  await history.press("Escape");
  await expect(history).toBeHidden();
  await expect(page.getByRole("button", { name: /^Notifications, \d+ unread$/ })).toBeFocused();

  // Verify transient toast behavior before reloading for persisted Secret casing.
  await page.goto("/security/secrets");
  await page.reload();
  const secretRow = page.getByRole("row").filter({ hasText: secretName });
  await expect(secretRow).toBeVisible();
  await capture(page, info, "secret-list");
  await page.context().grantPermissions(["clipboard-read", "clipboard-write"], { origin: new URL(page.url()).origin });
  await secretRow.getByRole("button", { name: `Copy technical name ${secretName}`, exact: true }).click();
  await expect.poll(() => page.evaluate(() => navigator.clipboard.readText())).toBe(secretName);
  await secretRow.locator(`a[data-secret-open="${secretName}"]`).click();
  const editor = page.getByRole("region", { name: "Edit secret", exact: true });
  // The editor names the secret through the shared copyable identifier, which keeps the whole name in its copy action.
  await expect(editor.getByRole("button", { name: `Copy technical name ${secretName}`, exact: true })).toBeVisible();
  await capture(page, info, "secret-detail");
  await page.getByRole("navigation", { name: "Breadcrumb", exact: true }).getByRole("button", { name: "Secrets", exact: true }).click();
  await page.getByRole("button", { name: "New secret", exact: true }).first().click();
  await technicalName.fill(secretName.toUpperCase());
  await secret.getByLabel("Value", { exact: true }).fill("disposable-duplicate-value");
  await secret.getByRole("button", { name: "Create", exact: true }).click();
  await expect(secret.getByRole("alert")).toHaveText("A secret with the same name already exists.");
  await expect(technicalName).toHaveValue(secretName.toUpperCase());
  await capture(page, info, "secret-duplicate");
  await secret.getByRole("button", { name: "Cancel", exact: true }).click();
  // The failed duplicate leaves an unsaved draft, so leaving asks before discarding it.
  await page.getByRole("dialog", { name: "Discard secret edits?", exact: true }).getByRole("button", { name: "Discard changes", exact: true }).click();
  await expect(secret).toBeHidden();
  await expect(page.getByRole("button", { name: "New secret", exact: true }).first()).toBeFocused();

});

test("agent authoring and navigation", async ({ page }, info) => {
  await page.goto("/agents");
  await expect(page.getByTestId("agents-page").getByRole("heading", { name: "Agents", exact: true })).toBeVisible();
  await expect(page.getByRole("status").filter({ hasText: /^\d[\d,]* agents?$/ })).toBeVisible();
  await capture(page, info, "agents-list");
  const create = page.getByRole("button", { name: "New agent", exact: true });
  await create.press("Enter");
  await expect(page.getByRole("searchbox", { name: "Search agents", exact: true })).toHaveCount(0);
  await expect(page.getByRole("textbox", { name: "Name", exact: true })).toBeFocused();
  await page.keyboard.press("Escape");
  await expect(create).toBeFocused();
  await create.press("Enter");
  await page.getByRole("textbox", { name: "Name", exact: true }).fill(`Acceptance ${info.project.name} ${Date.now()}`);
  await page.getByRole("textbox", { name: /^Purpose/ }).fill("Proofread a supplied text.");
  await capture(page, info, "agent-create");
  await page.getByRole("dialog", { name: "New agent", exact: true }).getByRole("button", { name: "Create", exact: true }).click();
  const editor = page.getByTestId("agent-editor");
  const instructions = editor.getByRole("textbox", { name: /^Instructions/ });
  await expect(instructions).toBeVisible();
  await instructions.fill("Proofread the supplied text and return concise suggestions.");
  await instructions.press("Tab");
  await expect(page.locator(".wf-editor-save-status")).toHaveText("Saved", { timeout: 30_000 });
  await page.reload();
  await expect(instructions).toHaveValue("Proofread the supplied text and return concise suggestions.");
  // Advanced settings is the shared collapsed disclosure (AdvancedSection), closed until asked for.
  const advanced = editor.getByRole("button", { name: /^Advanced settings/ });
  await expect(advanced).toHaveAttribute("aria-expanded", "false");
  await page.getByRole("tab", { name: "Designer", exact: true }).scrollIntoViewIfNeeded();
  await capture(page, info, "agent-designer");
  await editor.getByRole("combobox", { name: /^Model connection/ }).scrollIntoViewIfNeeded();
  await capture(page, info, "agent-model");
  await advanced.press("Enter");
  await expect(advanced).toHaveAttribute("aria-expanded", "true");
  await editor.getByRole("textbox", { name: /^Maximum model calls/ }).scrollIntoViewIfNeeded();
  await capture(page, info, "advanced-settings");
  await advanced.press("Enter");
  await expect(advanced).toHaveAttribute("aria-expanded", "false");
  const tabs = page.getByRole("tablist", { name: "Activity Definition authoring views" });
  await expect(tabs.getByRole("tab")).toHaveText(["Designer", "Inputs (0)", "Outputs (0)", "Outcomes (1)"]);
  for (const kind of ["input", "output"] as const) {
    await tabs.getByRole("tab", { name: kind === "input" ? "Inputs (0)" : "Outputs (0)", exact: true }).click();
    await expect(page.getByText(`No ${kind}s defined.`, { exact: true })).toBeVisible();
    await capture(page, info, `${kind}s`);
    const view = page.locator(".ad-public-interface-view");
    await view.getByRole("button", { name: `Add ${kind}`, exact: true }).click();
    await expect(view.getByRole("textbox", { name: `${kind === "input" ? "Input" : "Output"} name`, exact: true })).toBeFocused();
    await view.getByRole("button", { name: "Cancel", exact: true }).click();
    await view.getByRole("button", { name: `Add ${kind}`, exact: true }).click();
    await view.getByRole("textbox", { name: `${kind === "input" ? "Input" : "Output"} name`, exact: true }).fill(kind === "input" ? "Topic" : "Result");
    await view.getByRole("button", { name: `Add ${kind}`, exact: true }).last().click();
    const member = view.locator(`[data-contract-kind="${kind}"][data-contract-selected="true"]`);
    const settings = member.getByRole("tablist", { name: "Member settings", exact: true });
    const nameControl = kind === "input" ? member.getByRole("textbox", { name: "Name", exact: true }) : view.locator("tr[data-contract-row-kind='output']").getByRole("textbox", { name: "Name", exact: true });
    await expect(nameControl).toBeFocused();
    await expect(page.locator(".wf-editor-save-status")).toHaveText("Saved", { timeout: 30_000 });
    const key = member.getByRole("textbox", { name: "Stable reference key", exact: true });
    if (kind === "input") {
      await member.getByRole("combobox", { name: "Default", exact: true }).selectOption("literal");
      await member.getByRole("textbox", { name: "Value", exact: true }).fill("A retained topic");
    }
    await capture(page, info, `${kind}-general`);
    if (kind === "input") {
      await settings.getByRole("tab", { name: "General", exact: true }).focus();
      await page.keyboard.press("ArrowRight");
      await expect(settings.getByRole("tab", { name: "Presentation", exact: true })).toBeFocused();
    } else {
      await member.getByRole("button", { name: "Presentation", exact: true }).click();
    }
    await member.getByRole("textbox", { name: /^Display name/ }).fill(kind === "input" ? "Writing topic" : "Written result");
    await member.getByRole("combobox", { name: /^Category/ }).fill("Writing");
    await member.getByRole("spinbutton", { name: "Order", exact: true }).fill("2");
    await capture(page, info, `${kind}-presentation`);
    if (kind === "input") await settings.getByRole("tab", { name: "Advanced", exact: true }).click();
    else await member.getByRole("button", { name: "Advanced", exact: true }).click();
    if (kind === "input") await expect(member.getByRole("combobox", { name: "Storage provider", exact: true })).toBeVisible();
    await expect(member.getByText("Type alias", { exact: true })).toHaveCount(0);
    await capture(page, info, `${kind}-advanced`);
    if (kind === "input") await expect(key).toHaveValue("topic");
    await key.fill(`${kind}-writing`);
    await member.getByRole("button", { name: "Apply key", exact: true }).click();
    await expect(member.getByRole("button", { name: "Apply key", exact: true })).toBeDisabled();
    if (kind === "input") {
      await settings.getByRole("tab", { name: "General", exact: true }).click();
      await expect(member.getByRole("textbox", { name: "Value", exact: true })).toHaveValue("A retained topic");
      await member.getByRole("button", { name: "Apply default", exact: true }).click();
    }
    await expect(page.locator(".wf-editor-save-status")).toHaveText("Saved", { timeout: 30_000 });
    await page.reload();
    await page.getByRole("tablist", { name: "Activity Definition authoring views" }).getByRole("tab", { name: kind === "input" ? "Inputs (1)" : "Outputs (1)", exact: true }).click();
    await view.locator(`button[data-member-kind="${kind}"][data-member-reference-key="${kind}-writing"]`).click();
    const saved = page.locator(`[data-contract-kind="${kind}"][data-contract-selected="true"]`);
    if (kind === "input") await expect(saved.getByRole("textbox", { name: "Value", exact: true })).toHaveValue("A retained topic");
    if (kind === "input") await saved.getByRole("tab", { name: "Presentation", exact: true }).click();
    else await saved.getByRole("button", { name: "Presentation", exact: true }).click();
    await expect(saved.getByRole("combobox", { name: /^Category/ })).toHaveValue("Writing");
    await expect(saved.getByRole("spinbutton", { name: "Order", exact: true })).toHaveValue("2");
    if (kind === "input") await saved.getByRole("tab", { name: "Advanced", exact: true }).click();
    else await saved.getByRole("button", { name: "Advanced", exact: true }).click();
    await expect(saved.getByRole("textbox", { name: "Stable reference key", exact: true })).toHaveValue(`${kind}-writing`);
  }
  await tabs.getByRole("tab", { name: "Outcomes (1)", exact: true }).click();
  // An agent always emits its one Done outcome: the contract table shows it emitted and locked, with no name field.
  const outcome = page.getByRole("region", { name: "Outcomes editor", exact: true }).getByRole("row")
    .filter({ has: page.getByRole("checkbox", { name: "Done emitted", exact: true }) });
  const emitted = outcome.getByRole("checkbox", { name: "Done emitted", exact: true });
  await expect(emitted).toBeChecked();
  await expect(emitted).toBeDisabled();
  await expect(outcome.getByRole("textbox", { name: "Name", exact: true })).toHaveCount(0);
  if ((info.project.use.viewport?.width ?? 0) >= 1440) {
    for (const [label, icon] of [["Agents", "bot"], ["Secrets", "key-round"], ["Connections", "cable"]]) {
      const entry = page.locator(".sidebar").getByRole("link", { name: label, exact: true });
      if (!await entry.isVisible()) await page.getByRole("button", { name: label === "Agents" ? "Build" : "Integrations", exact: true }).click();
      await expect(entry.locator(`svg.lucide-${icon}`)).toBeVisible();
    }
  }
  await outcome.scrollIntoViewIfNeeded();
  await capture(page, info, "completed");
});

test("grouped navigation and moved destinations", async ({ page }, info) => {
  const sidebar = page.locator(".sidebar");
  const navLink = (name: string) => sidebar.getByRole("link", { name, exact: true });
  const desktop = (info.project.use.viewport?.width ?? 0) >= 1025;
  for (const name of ["Build", "Operate", "Integrations"]) await expect(sidebar.getByRole("button", { name, exact: true })).toHaveAttribute("aria-expanded", "true");
  await expect(sidebar.getByRole("button", { name: "More tools" })).toHaveCount(0);
  await navLink("Connections").click();
  await expect(navLink("Connections")).toHaveAttribute("aria-current", "page");
  await expectConnectionsSettled(page);
  await capture(page, info, "groups");
  await sidebar.getByRole("navigation", { name: "Build", exact: true }).getByRole("link", { name: "Workflows", exact: true }).click();
  // Workflows lists its destinations as sidebar child links (childDisplay "links"); the parent marks the active child.
  await navLink("Executables").click();
  await expect(page).toHaveURL(/\/workflows\/executables(?:\?|$)/);
  await expect(navLink("Executables")).toHaveAttribute("aria-current", "page");
  await expect(navLink("Workflows")).toHaveClass(/(^|\s)has-active-child(\s|$)/);
  await expect(page.getByRole("main").getByRole("heading", { name: "Executables", level: 2, exact: true })).toBeVisible();
  const executableList = page.getByRole("table", { name: "Workflow executables", exact: true });
  const emptyExecutables = page.getByRole("heading", { name: "No workflow executables", exact: true });
  await expect(executableList.or(emptyExecutables)).toBeVisible();
  await capture(page, info, "executables-list");
  await page.evaluate(() => localStorage.setItem("elsa-studio.ui.nav.groups", JSON.stringify({ build: false })));
  await page.goto("/workflows/tags");
  const build = sidebar.getByRole("button", { name: "Build", exact: true });
  await expect(build).toHaveAttribute("aria-expanded", "true");
  await expect(navLink("Workflows")).toHaveAttribute("aria-current", "page");
  await expect(page.getByRole("main").getByRole("heading", { name: "Workflow tags", exact: true })).toBeVisible();
  await capture(page, info, "tags-list");
  await page.getByRole("button", { name: "New tag", exact: true }).click();
  await expect(page).toHaveURL(/\/workflows\/tags\/new(?:\?|$)/);
  await page.reload();
  await expect(build).toHaveAttribute("aria-expanded", "true");
  await expect(navLink("Workflows")).toHaveAttribute("aria-current", "page");
  await expect(page.getByRole("main").getByRole("heading", { name: "New workflow tag", exact: true })).toBeVisible();
  await capture(page, info, "tags-create");
  await page.getByRole("textbox", { name: "Tag name", exact: true }).fill(`navigation-${info.project.name}-${Date.now()}`);
  await page.getByRole("button", { name: "Create", exact: true }).click();
  await expect(page.getByRole("main").getByRole("heading", { name: "Edit workflow tag", exact: true })).toBeVisible();
  // A real saved tag bookmark must also reveal the group after a fresh document load.
  await page.reload();
  await expect(build).toHaveAttribute("aria-expanded", "true");
  await expect(navLink("Workflows")).toHaveAttribute("aria-current", "page");
  await expect(page.getByRole("main").getByRole("heading", { name: "Edit workflow tag", exact: true })).toBeVisible();
  const tagUrl = page.url();
  const tagDocument = await page.evaluate(() => performance.timeOrigin);
  await build.click();
  await expect(build).toHaveAttribute("aria-expanded", "false");
  await navLink("Home").click();
  await expect(navLink("Home")).toHaveAttribute("aria-current", "page");
  await page.goBack();
  await expect(page).toHaveURL(tagUrl);
  await expect(build).toHaveAttribute("aria-expanded", "true");
  await expect(navLink("Workflows")).toHaveAttribute("aria-current", "page");
  const tagTabId = await page.getByRole("tablist", { name: "Open screens", exact: true }).getByRole("tab", { selected: true }).getAttribute("id");
  expect(tagTabId).toBeTruthy();
  await build.click();
  await expect(build).toHaveAttribute("aria-expanded", "false");
  await navLink("Home").click({ modifiers: ["Alt"] });
  await expect(navLink("Home")).toHaveAttribute("aria-current", "page");
  await page.locator(`[id="${tagTabId}"]`).click();
  await expect(page).toHaveURL(tagUrl);
  await expect(build).toHaveAttribute("aria-expanded", "true");
  await expect(navLink("Workflows")).toHaveAttribute("aria-current", "page");
  await expect(page.getByRole("main").getByRole("heading", { name: "Edit workflow tag", exact: true })).toBeVisible();
  expect(await page.evaluate(() => performance.timeOrigin)).toBe(tagDocument);
  // Restore the open preference through the UI before the later disclosure/rail exercise.
  await build.click();
  await expect(build).toHaveAttribute("aria-expanded", "false");
  await build.click();
  await expect(build).toHaveAttribute("aria-expanded", "true");
  await capture(page, info, "tags-edit");
  // Library lists its destinations as sidebar child links (childDisplay "links"); the parent marks the active child.
  await navLink("Library").click();
  await expect(page).toHaveURL(/\/workflows\/activity-definitions(?:\?|$)/);
  await navLink("Templates").click();
  await expect(navLink("Templates")).toHaveAttribute("aria-current", "page");
  await expect(navLink("Library")).toHaveClass(/(^|\s)has-active-child(\s|$)/);
  await navLink("Activity definitions").click();
  await expect(navLink("Activity definitions")).toHaveAttribute("aria-current", "page");
  const activityDefinitions = page.getByRole("table", { name: "Activity Definitions", exact: true })
    .or(page.getByRole("heading", { name: "No designed activities yet", exact: true }));
  await expect(activityDefinitions).toBeVisible();
  await capture(page, info, "library");
  // Activity availability moved into Settings under Workflow authoring. Alt opens Settings as another screen.
  const screens = page.getByRole("tablist", { name: "Open screens", exact: true });
  const previousScreenCount = await screens.getByRole("tab").count();
  await navLink("Settings").click({ modifiers: ["Alt"] });
  await expect(screens.getByRole("tab")).toHaveCount(previousScreenCount + 1);
  const settingsSections = page.getByRole("navigation", { name: "Settings sections", exact: true });
  const settingsSelect = page.getByRole("combobox", { name: "Settings section", exact: true });
  const compactSettings = (page.viewportSize()?.width ?? 0) <= 800;
  if (compactSettings) await settingsSelect.selectOption({ label: "Activity availability" });
  else await settingsSections.getByRole("link", { name: "Activity availability", exact: true }).click();
  await expect(page.locator(".settings-pane").getByRole("heading", { name: "Activity availability", exact: true })).toBeVisible();
  if (compactSettings) {
    await expect(settingsSelect).toBeVisible();
    await expect(settingsSelect.locator('optgroup[label="Workflow authoring"]')).toHaveCount(1);
    await expect(settingsSelect.locator("option:checked")).toHaveText("Activity availability");
  } else await expect(settingsSections).toContainText("Workflow authoring");
  await expect(navLink("Settings")).toHaveAttribute("aria-current", "page");
  await expect(page.getByText("Loading availability…", { exact: true })).toHaveCount(0);
  await capture(page, info, "workflow-authoring-settings");
  const sectionTabCount = await screens.getByRole("tab").count();
  const settingsDocument = await page.evaluate(() => performance.timeOrigin);
  if (compactSettings) {
    const backendBefore = new URL(page.url()).searchParams.get("backend");
    await settingsSelect.selectOption({ label: "Appearance" });
    await expect(page).toHaveURL(/\/settings\/appearance(?:\?|$)/);
    await expect(page.locator(".settings-pane").getByRole("heading", { name: "Appearance", exact: true })).toBeVisible();
    await expect(settingsSelect.locator("option:checked")).toHaveText("Appearance");
    await settingsSelect.selectOption({ label: "Activity availability" });
    await expect(page.locator(".settings-pane").getByRole("heading", { name: "Activity availability", exact: true })).toBeVisible();
    await expect(settingsSelect.locator("option:checked")).toHaveText("Activity availability");
    expect(new URL(page.url()).searchParams.get("backend")).toBe(backendBefore);
    await expect(screens.getByRole("tab")).toHaveCount(sectionTabCount);
    expect(await page.evaluate(() => performance.timeOrigin)).toBe(settingsDocument);
  } else {
    await settingsSections.getByRole("link", { name: "Appearance", exact: true }).click({ modifiers: ["Alt"] });
    await expect(screens.getByRole("tab")).toHaveCount(sectionTabCount + 1);
    await expect(page).toHaveURL(/\/settings\/appearance(?:\?|$)/);
    await expect(page.locator(".settings-pane").getByRole("heading", { name: "Appearance", exact: true })).toBeVisible();
    expect(await page.evaluate(() => performance.timeOrigin)).toBe(settingsDocument);
    const originalSettingsUrl = page.url();
    const nativeSectionPage = page.context().waitForEvent("page");
    await settingsSections.getByRole("link", { name: "Activity availability", exact: true }).click({ modifiers: ["ControlOrMeta"] });
    const nativePage = await nativeSectionPage;
    try {
      await expect(nativePage).toHaveURL(/\/settings\/workflows-activity-availability(?:\?|$)/);
      await expect(nativePage.locator(".settings-pane").getByRole("heading", { name: "Activity availability", exact: true })).toBeVisible();
      await expect(page).toHaveURL(originalSettingsUrl);
      await expect(screens.getByRole("tab")).toHaveCount(sectionTabCount + 1);
      expect(await page.evaluate(() => performance.timeOrigin)).toBe(settingsDocument);
    } finally { await nativePage.close(); }
    await settingsSections.getByRole("link", { name: "Activity availability", exact: true }).click();
    await expect(page.locator(".settings-pane").getByRole("heading", { name: "Activity availability", exact: true })).toBeVisible();
    await expect(screens.getByRole("tab")).toHaveCount(sectionTabCount + 1);
    expect(await page.evaluate(() => performance.timeOrigin)).toBe(settingsDocument);
  }
  // An existing bookmarked route resolves to its new Settings surface as well. Leave that section first, so the
  // bookmark itself has to select it.
  if (compactSettings) await settingsSelect.selectOption({ label: "Appearance" });
  else await settingsSections.getByRole("link", { name: "Appearance", exact: true }).click();
  await expect(page.locator(".settings-pane").getByRole("heading", { name: "Appearance", exact: true })).toBeVisible();
  await page.goto("/workflows/activity-availability");
  await expect(page.locator(".settings-pane").getByRole("heading", { name: "Activity availability", exact: true })).toBeVisible();
  if (compactSettings) await expect(settingsSelect.locator("option:checked")).toHaveText("Activity availability");
  else await expect(settingsSections.getByRole("link", { name: "Activity availability", exact: true })).toHaveAttribute("aria-current", "page");
  await expect(navLink("Settings")).toHaveAttribute("aria-current", "page");
  await capture(page, info, "bookmarked-settings");
  await navLink("Diagnostics").click();
  const diagnostics = page.getByRole("navigation", { name: "Diagnostics views" });
  for (const name of ["Console", "Structured logs", "OpenTelemetry"]) {
    await diagnostics.getByRole("link", { name, exact: true }).click();
    await expect(navLink("Diagnostics")).toHaveAttribute("aria-current", "page");
    await expect(diagnostics.getByRole("link", { name, exact: true })).toHaveAttribute("aria-current", "page");
    await expect(page.getByText("This route is unavailable.", { exact: true })).toHaveCount(0);
  }
  await capture(page, info, "diagnostic-views");
  const search = sidebar.getByRole("searchbox", { name: "Search Studio", exact: true });
  await search.fill("templates");
  await expect(navLink("Templates")).toBeVisible();
  await capture(page, info, "search");
  await search.press("Escape");
  // Search must enter host configuration through native SPA navigation, as integrations do.
  const documentEpoch = await page.evaluate(() => performance.timeOrigin);
  await search.fill("Features");
  await page.getByRole("navigation", { name: /^(Settings|Search results)$/ }).getByRole("link", { name: "Features", exact: true }).filter({ visible: true }).click();
  await expect(page).toHaveURL(/\/features(?:\?|$)/);
  await search.fill("");
  await page.getByRole("tab", { name: "Studio", exact: true }).click();
  // Features opens on its capabilities overview (#5338); the feature list and its switches are under All features.
  await page.getByRole("navigation", { name: "Feature views", exact: true }).getByRole("button", { name: "All features", exact: true }).click();
  await expect(page.getByRole("searchbox", { name: "Filter features", exact: true })).toBeVisible();
  await expect(page.locator(".feature-management-list")).toHaveAttribute("aria-busy", "false");
  await expect(page.getByRole("switch").first()).toBeVisible();
  expect(await page.evaluate(() => performance.timeOrigin)).toBe(documentEpoch);
  await capture(page, info, "features-navigation");
  if (desktop) {
    await sidebar.getByRole("button", { name: "Build", exact: true }).click();
    await expect(navLink("Agents")).toBeHidden();
    await page.reload();
    await expect(sidebar.getByRole("button", { name: "Build", exact: true })).toHaveAttribute("aria-expanded", "false");
    await sidebar.getByRole("button", { name: "Build", exact: true }).press("Enter");
    await sidebar.getByRole("button", { name: "Collapse navigation", exact: true }).click();
    await expect(navLink("Library")).toBeVisible();
    await sidebar.getByRole("button", { name: "Expand navigation", exact: true }).click();
  }
  await navLink("Connections").click();
  await expectConnectionsSettled(page);
  await capture(page, info, "completed");
  // Verify the same real module composition through the alternate navigation and contrast axes.
  await page.goto("/settings/appearance");
  await page.getByRole("radiogroup", { name: "Navigation", exact: true }).getByRole("radio", { name: "Top", exact: true }).click();
  await expect(page.locator("html")).toHaveAttribute("data-nav-mode", "top");
  const topSearch = sidebar.getByRole("searchbox", { name: "Search Studio", exact: true });
  const topFrame = () => sidebar.evaluate(node => {
    const topbar = document.querySelector(".topbar"), content = document.querySelector(".content");
    if (!topbar || !content) throw new Error("The composed shell frame is missing");
    return { stripHeight: node.getBoundingClientRect().height, topbarTop: topbar.getBoundingClientRect().top, contentTop: content.getBoundingClientRect().top };
  });
  await expect(topSearch).toHaveValue("");
  const ordinaryTopFrame = await topFrame();
  const assertTopFrame = async () => {
    await expect.poll(async () => {
      const current = await topFrame();
      return Math.max(...Object.keys(ordinaryTopFrame).map(key => Math.abs(current[key as keyof typeof current] - ordinaryTopFrame[key as keyof typeof ordinaryTopFrame])));
    }, { message: "Search and dismissal must preserve the ordinary navigation height and composed frame position" }).toBeLessThanOrEqual(1);
  };
  await topSearch.fill("templates");
  const topResults = page.getByRole("navigation", { name: "Search results", exact: true });
  const templateResult = topResults.getByRole("link", { name: "Templates", exact: true });
  await expect(templateResult).toBeInViewport({ ratio: 1 });
  await expect(templateResult.locator(".nav-label")).toBeInViewport({ ratio: 1 });
  expect(await templateResult.evaluate(node => {
    const label = document.createRange(); label.selectNodeContents(node.querySelector(".nav-label")!);
    const box = label.getBoundingClientRect();
    return box.left >= 0 && box.right <= innerWidth && node.contains(document.elementFromPoint((box.left + box.right) / 2, (box.top + box.bottom) / 2));
  })).toBe(true);
  await assertTopFrame();
  await capture(page, info, "top-search");
  await topSearch.press("Escape");
  await expect(topResults).toBeHidden();
  await expect(topSearch).toBeFocused();
  await assertTopFrame();
  await topSearch.fill("");
  const headerHeight = await sidebar.evaluate(node => node.getBoundingClientRect().height);
  const absentDestination = "no-such-navigation-acceptance-long-unbroken-destination";
  await topSearch.fill(absentDestination);
  const topNoMatch = topResults.getByRole("status");
  const assertNoMatch = async () => {
    await expect(topNoMatch).toHaveText(`No destinations match "${absentDestination}".`);
    await expect(topResults).toBeVisible();
    await expect(topNoMatch).toBeInViewport({ ratio: 1 });
    expect(await topNoMatch.evaluate(node => {
      const range = document.createRange(); range.selectNodeContents(node);
      const surface = node.closest(".nav-search-results")!.getBoundingClientRect();
      return Array.from(range.getClientRects()).every(rect => rect.left >= 0 && rect.right <= innerWidth &&
        rect.top >= 0 && rect.bottom <= innerHeight && rect.left >= surface.left && rect.right <= surface.right &&
        rect.top >= surface.top && rect.bottom <= surface.bottom &&
        node.contains(document.elementFromPoint((rect.left + rect.right) / 2, (rect.top + rect.bottom) / 2))) &&
        node.scrollWidth <= node.clientWidth + 1;
    }), "The complete no-match message must wrap inside the visible search surface").toBe(true);
  };
  await assertNoMatch();
  expect(Math.abs(await sidebar.evaluate(node => node.getBoundingClientRect().height) - headerHeight), "No-match feedback must not shift the navigation strip").toBeLessThanOrEqual(1);
  await assertTopFrame();
  await capture(page, info, "top-search-no-match");
  await topSearch.press("Escape");
  await expect(topResults).toBeHidden();
  await expect(topNoMatch).toBeHidden();
  await expect(topSearch).toBeFocused();
  await expect(topSearch).toHaveValue(absentDestination);
  await assertTopFrame();
  await capture(page, info, "top-search-no-match-dismissed");
  // An edit releases dismissal even when a later edit restores the previously dismissed query.
  await topSearch.fill("templates");
  await expect(templateResult).toBeInViewport({ ratio: 1 });
  await expect(topSearch).toBeFocused();
  await assertTopFrame();
  await capture(page, info, "top-search-query-edited");
  await topSearch.fill(absentDestination);
  await assertNoMatch();
  await expect(topSearch).toBeFocused();
  await assertTopFrame();
  await capture(page, info, "top-search-query-returned");
  await topSearch.press("Escape");
  await expect(topResults).toBeHidden();
  await expect(topNoMatch).toBeHidden();
  await expect(topSearch).toBeFocused();
  await expect(topSearch).toHaveValue(absentDestination);
  await assertTopFrame();
  // Input-to-outside keyboard traversal must dismiss without stealing outside focus.
  await topSearch.fill(absentDestination + "-tab");
  await expect(topNoMatch).toBeVisible();
  await topSearch.press("Tab");
  const afterTab = await page.evaluateHandle(() => document.activeElement);
  expect(await afterTab.evaluate(node => node instanceof HTMLElement && node !== document.querySelector('input[aria-label="Search Studio"]') && !node.closest(".nav-search-results"))).toBe(true);
  await expect(topResults).toBeHidden();
  await expect(topSearch).toHaveValue(absentDestination + "-tab");
  await page.keyboard.press("Escape");
  expect(await afterTab.evaluate(node => node === document.activeElement)).toBe(true);
  await afterTab.dispose();
  await capture(page, info, "top-search-tab-dismissed");
  await topSearch.fill("templates");
  await expect(templateResult).toBeVisible();
  await topSearch.press("Shift+Tab");
  const beforeSearch = await page.evaluateHandle(() => document.activeElement);
  expect(await beforeSearch.evaluate(node => node instanceof HTMLElement && node !== document.querySelector('input[aria-label="Search Studio"]') && !node.closest(".nav-search-results"))).toBe(true);
  await expect(topResults).toBeHidden();
  await expect(topSearch).toHaveValue("templates");
  await page.keyboard.press("Escape");
  expect(await beforeSearch.evaluate(node => node === document.activeElement)).toBe(true);
  await beforeSearch.dispose();
  await capture(page, info, "top-search-shift-tab-dismissed");
  await topSearch.fill("");
  await topSearch.fill("templates");
  await topSearch.press("Tab");
  await expect(templateResult).toBeFocused();
  await page.keyboard.press("Shift+Tab");
  await expect(topSearch).toBeFocused();
  await expect(topResults).toBeVisible();
  await topSearch.press("Escape");
  await expect(topResults).toBeHidden();
  await expect(topSearch).toBeFocused();
  await topSearch.fill("");
  await sidebar.getByRole("button", { name: "Build", exact: true }).click();
  await sidebar.getByRole("navigation", { name: "Build", exact: true }).getByRole("link", { name: "Library", exact: true }).click();
  await expect(page).toHaveURL(/\/workflows\/activity-definitions(?:\?|$)/);
  await expect(activityDefinitions).toBeVisible();
  await capture(page, info, "top-navigation");
  await page.goto("/settings/appearance");
  await page.getByRole("radiogroup", { name: "Colour mode", exact: true }).getByRole("radio", { name: "High contrast", exact: true }).click();
  await expect(page.locator("html")).toHaveAttribute("data-theme-appearance", "high-contrast");
  await sidebar.getByRole("button", { name: "Integrations", exact: true }).click();
  await sidebar.getByRole("navigation", { name: "Integrations", exact: true }).getByRole("link", { name: "Connections", exact: true }).click();
  await expectConnectionsSettled(page);
  await sidebar.getByRole("button", { name: "Integrations", exact: true }).click();
  await capture(page, info, "high-contrast");
  await page.keyboard.press("Escape");
});

test("publication blockers explain how to correct agent settings", async ({ page }, info) => {
  await page.goto("/agents");
  await page.getByRole("button", { name: "New agent", exact: true }).click();
  await page.getByRole("textbox", { name: "Name", exact: true }).fill(`Publication guidance ${info.project.name} ${Date.now()}`);
  await page.getByRole("textbox", { name: /^Purpose/ }).fill("Verify publication guidance without calling a model.");
  await page.getByRole("dialog", { name: "New agent", exact: true }).getByRole("button", { name: "Create", exact: true }).click();
  const editor = page.getByTestId("agent-editor");
  const instructions = editor.getByRole("textbox", { name: /^Instructions/ });
  await instructions.fill("");
  await instructions.press("Tab");
  await expect(page.locator(".wf-editor-save-status")).toHaveText("Saved", { timeout: 30_000 });
  const publish = page.locator(".studio-split-button-primary");
  await publish.click();
  const dialog = page.getByRole("dialog", { name: "Review & publish", exact: true });
  const blockers = dialog.locator(".ad-publication-blockers");
  await expect(blockers.getByRole("heading", { name: "Resolve these issues before publishing", exact: true })).toBeVisible();
  await expect(blockers.getByText("Agent instructions are required.", { exact: true })).toBeVisible();
  await expect(blockers.getByText("A complete model connection has not been selected.", { exact: true })).toBeVisible();
  await expect(blockers.getByRole("button", { name: "Edit instructions", exact: true })).toHaveCount(1);
  await expect(blockers.getByRole("button", { name: "Choose model connection", exact: true })).toHaveCount(1);
  await expect(dialog.getByRole("button", { name: "Publish 1.0.0", exact: true })).toBeDisabled();
  await expect(dialog.getByText("Review the provider documentation for this diagnostic code.", { exact: true })).toHaveCount(0);
  await capture(page, info, "blocked");
  await blockers.getByRole("button", { name: "Edit instructions", exact: true }).press("Enter");
  await expect(dialog).toBeHidden();
  await expect(instructions).toBeFocused();
  await capture(page, info, "instructions-focused");
  await instructions.fill("Proofread the supplied text and return concise suggestions.");
  await instructions.press("Tab");
  await expect(page.locator(".wf-editor-save-status")).toHaveText("Saved", { timeout: 30_000 });
  await publish.click();
  await dialog.getByRole("button", { name: /Prepare publication|Check again/, exact: true }).click();
  await expect(blockers.getByText("A complete model connection has not been selected.", { exact: true })).toBeVisible();
  await expect(blockers.getByRole("button", { name: "Edit instructions", exact: true })).toHaveCount(0);
  await capture(page, info, "model-blocked");
  await blockers.getByRole("button", { name: "Choose model connection", exact: true }).press("Enter");
  await expect(dialog).toBeHidden();
  await expect(editor.getByRole("combobox", { name: /^Model connection/ })).toBeFocused();
  await expect(editor.getByText(/There are no model connections you can use yet/)).toBeVisible();
  await capture(page, info, "model-focused");
  await publish.click();
  await blockers.getByRole("button", { name: "Check again", exact: true }).click();
  await expect(blockers.getByRole("button", { name: "Choose model connection", exact: true })).toBeVisible();
  await blockers.getByRole("button", { name: "Return to editor", exact: true }).click();
  await expect(dialog).toBeHidden();
  await expect(publish).toBeFocused();
  await capture(page, info, "completed");
});


test("save template toast", async ({ page }, info) => {
  await templateToastJourney(page, info, capture, cleanup => { ownedCleanups.get(page)!.push(cleanup); });
});

test("workflow toolbar retains publication and draft status", async ({ page }, info) => {
  const name = `Publication status ${info.project.name}`;
  await expect(page.locator("html")).toHaveAttribute("data-theme-mode", info.project.use.colorScheme ?? "light");
  await page.getByRole("button", { name: "New workflow", exact: true }).first().click();
  const create = page.getByRole("dialog", { name: "New workflow", exact: true });
  await create.getByRole("textbox", { name: "Display name", exact: true }).fill(name);
  const sequence = create.getByRole("radio", { name: "Sequence", exact: true });
  await expect(sequence).toBeEnabled();
  await sequence.focus();
  await sequence.press("Space");
  await expect(sequence).toBeChecked();
  const created = page.waitForResponse(response => response.request().method() === "POST"
    && new URL(response.url()).pathname.endsWith("/design/workflows/definitions"));
  await create.getByRole("button", { name: "Create", exact: true }).click();
  const definition = await created;
  expect(definition.ok(), await definition.text()).toBe(true);
  createdWorkflows.set(page, [{
    id: (await definition.json()).definition.id,
    url: definition.url(),
    authorization: definition.request().headers().authorization
  }]);

  const toolbar = page.locator(".wf-workflow-toolbar");
  const workingDraft = toolbar.getByText("Working draft", { exact: true });
  const active = toolbar.locator(".wf-workflow-publication-status");
  await expect(workingDraft).toBeVisible({ timeout: 30_000 });
  await expect(active).toHaveText("No active published version");
  await toolbar.getByRole("button", { name: "Review & publish", exact: true }).click();
  const review = page.getByRole("dialog", { name: "Publish workflow", exact: true });
  const publish = review.getByRole("button", { name: "Publish", exact: true });
  await expect(publish).toBeEnabled({ timeout: 60_000 });
  await publish.click();
  const confirmation = page.getByRole("dialog", { name: "Published", exact: true });
  const versionHeading = confirmation.getByRole("heading", { name: /^Version .+ is active in default\.$/ });
  await expect(versionHeading).toBeVisible({ timeout: 30_000 });
  await expect(confirmation.getByRole("button", { name: "View published workflow", exact: true })).toBeVisible();
  const version = (await versionHeading.innerText()).match(/^Version (.+) is active in default\.$/)![1];
  await capture(page, info, "publish-confirmation");
  await confirmation.getByRole("button", { name: "Close", exact: true }).click();
  await expect(confirmation).toBeHidden();

  async function checkToolbar() {
    await expect(workingDraft).toBeInViewport({ ratio: 1 });
    await expect(active).toHaveAttribute("role", "status");
    await expect(active).toHaveText(`Version ${version} active in default`);
    await expect(active).toBeInViewport({ ratio: 1 });
    await expect.poll(() => active.evaluate(element => {
      const toolbarBounds = element.closest("header")!.getBoundingClientRect();
      const bounds = element.getBoundingClientRect();
      return element.scrollWidth <= element.clientWidth && element.scrollHeight <= element.clientHeight
        && bounds.left >= toolbarBounds.left && bounds.right <= toolbarBounds.right;
    })).toBe(true);
  }

  await checkToolbar();
  await capture(page, info, "after-close");
  await page.reload();
  await checkToolbar();
  await capture(page, info, "reopened");

  await toolbar.getByRole("button", { name: "More workflow actions", exact: true }).click();
  const autosave = page.getByRole("menuitemcheckbox", { name: /^Autosave/ });
  await expect(autosave).toHaveAttribute("aria-checked", "true");
  await autosave.click();
  await page.keyboard.press("Escape");
  const views = page.getByRole("tablist", { name: "Editor view tabs" });
  await views.getByRole("tab", { name: "Inputs", exact: true }).click();
  await page.getByRole("button", { name: "Add input", exact: true }).click();
  await page.getByRole("textbox", { name: "Input name", exact: true }).fill("Order");
  // Return to the Designer surface from the original publication audit with the draft still dirty.
  await views.getByRole("tab", { name: "Designer", exact: true }).click();
  const unsaved = toolbar.getByRole("status").filter({ hasText: /^Unsaved changes$/ });
  await expect(unsaved).toBeInViewport({ ratio: 1 });
  await checkToolbar();
  await capture(page, info, "unsaved-draft");
  await toolbar.getByRole("button", { name: "Save", exact: true }).click();
  await expect(unsaved).toBeHidden();
  await checkToolbar();
});

test("workflow template metadata defaults", async ({ page }, info) => {
  const stamp = `Metadata ${info.project.name} ${Date.now()}`;
  const templateNames = [`${stamp} greeting`, `${stamp} order`];
  const descriptions = ["Sends a greeting.", "Processes an order."];
  const creations: Array<{ url: string; authorization: string; id: string }> = [];
  createdWorkflows.set(page, creations);
  // Persist real templates using the same composition and controls as a workflow author.
  for (let index = 0; index < templateNames.length; index++) {
    await page.goto("/workflows/templates");
    await page.getByRole("button", { name: "New template", exact: true }).click();
    const dialog = page.getByRole("dialog", { name: "Create template", exact: true });
    await dialog.getByRole("textbox", { name: "Display name", exact: true }).fill(templateNames[index]);
    await dialog.getByRole("textbox", { name: "Description", exact: true }).fill(descriptions[index]);
    const sequence = dialog.getByRole("radio", { name: "Sequence", exact: true });
    await sequence.focus();
    await sequence.press("Space");
    await expect(sequence).toBeChecked();
    await dialog.getByRole("button", { name: "Create template", exact: true }).click();
    await expect(page.getByRole("link", { name: "Templates", exact: true })).toBeVisible();
  }

  const submitAndInspect = async (expectedName: string, expectedDescription: string) => {
    const response = page.waitForResponse(value => value.request().method() === "POST" && /\/definitions$/.test(new URL(value.url()).pathname));
    await page.getByRole("dialog").getByRole("button", { name: "Create", exact: true }).click();
    const saved = await response;
    expect(saved.ok()).toBe(true);
    const body = await saved.json();
    creations.push({ url: saved.url(), authorization: saved.request().headers().authorization, id: body.definition.id });
    expect(saved.request().postDataJSON()).toMatchObject({ name: expectedName });
    expect(saved.request().postDataJSON().description || "").toBe(expectedDescription);
    // Creation starts a lazy editor transition after the API response; use the navigation-readiness budget.
    await expect(page.getByRole("button", { name: "More workflow actions", exact: true })).toBeVisible({ timeout: 30_000 });
    await page.reload();
    const properties = page.getByRole("tab", { name: "Properties", exact: true });
    await expect(properties).toBeVisible();
    // Narrow layouts retain the user's inspector state; collapse it only when it is still open.
    const collapseInspector = page.getByRole("button", { name: "Collapse inspector panel", exact: true });
    if ((page.viewportSize()?.width ?? 1440) < 700 && await collapseInspector.isVisible()) {
      await collapseInspector.click();
    }
    await properties.click();
    if ((page.viewportSize()?.width ?? 1440) < 700) {
      const collapseActivities = page.getByRole("button", { name: "Collapse activities panel", exact: true });
      if (await collapseActivities.isVisible()) await collapseActivities.click();
    }
    const savedName = page.getByRole("textbox", { name: "Workflow name", exact: true });
    const savedDescription = page.getByRole("textbox", { name: "Workflow description", exact: true });
    await expect(savedName).toHaveValue(expectedName);
    await expect(savedDescription).toHaveValue(expectedDescription);
    await expect(savedName).toBeInViewport();
    await expect(savedDescription).toBeInViewport();
    // Being onscreen alone can still leave an unusable one-character input beside a fixed-width label.
    expect((await savedName.boundingBox())!.width).toBeGreaterThanOrEqual(120);
    expect((await savedDescription.boundingBox())!.width).toBeGreaterThanOrEqual(120);
  };

  await page.goto("/workflows/definitions");
  const open = page.getByRole("button", { name: "New workflow", exact: true }).first();
  await open.click();
  const dialog = page.getByRole("dialog", { name: "New workflow", exact: true });
  const startingPoint = dialog.getByRole("combobox", { name: "Starting point", exact: true });
  const name = dialog.getByRole("textbox", { name: "Display name", exact: true });
  const description = dialog.getByRole("textbox", { name: "Description", exact: true });
  await expect(startingPoint).toBeFocused();
  // The host replaces the native arrow; module field surfaces must retain its visible chevron.
  await expect(startingPoint).toHaveCSS("appearance", "none");
  await expect(startingPoint).not.toHaveCSS("background-image", "none");
  await startingPoint.press("Tab");
  await expect(name).toBeFocused();
  await name.press("Tab");
  await expect(description).toBeFocused();
  for (const control of [startingPoint, name, description]) {
    await control.focus();
    const frame = control.locator("xpath=ancestor::fieldset[1]");
    const focus = await frame.evaluate(element => {
      const style = getComputedStyle(element);
      const probe = document.createElement("span"); probe.style.color = "var(--studio-focus-ring-solid, var(--studio-accent))";
      element.append(probe); const color = getComputedStyle(probe).color; probe.remove();
      return { border: style.borderColor, focus: color, outline: style.outlineStyle };
    });
    expect(focus.border).toBe(focus.focus);
    expect(focus.outline).toBe("none");
  }
  await capture(page, info, "create-focused-description");
  await page.keyboard.press("Escape");
  await expect(open).toBeFocused();
  await open.click();
  await expect(startingPoint.locator("option").filter({ hasText: templateNames[0] })).toHaveCount(1);
  await startingPoint.selectOption({ label: templateNames[0] });
  await expect(name).toHaveValue(templateNames[0]);
  await expect(description).toHaveValue(descriptions[0]);
  await capture(page, info, "template-defaults");
  await startingPoint.selectOption({ label: templateNames[1] });
  await expect(name).toHaveValue(templateNames[1]);
  await expect(description).toHaveValue(descriptions[1]);
  await name.fill(`${stamp} custom`);
  await startingPoint.selectOption({ label: templateNames[0] });
  await expect(name).toHaveValue(`${stamp} custom`);
  await expect(description).toHaveValue(descriptions[0]);
  await description.fill("");
  await startingPoint.selectOption({ label: templateNames[1] });
  await expect(name).toHaveValue(`${stamp} custom`);
  await expect(description).toHaveValue("");
  await capture(page, info, "template-edits");
  await submitAndInspect(`${stamp} custom`, "");

  await page.goto("/workflows/templates");
  const card = page.locator("article").filter({ has: page.getByRole("button", { name: templateNames[0], exact: true }) });
  await card.getByRole("button", { name: "Use template", exact: true }).click();
  await expect(name).toHaveValue(templateNames[0]);
  await expect(description).toHaveValue(descriptions[0]);
  await startingPoint.selectOption({ label: templateNames[1] });
  await expect(name).toHaveValue(templateNames[1]);
  await expect(description).toHaveValue(descriptions[1]);
  await capture(page, info, "template-catalog-entry");
  await submitAndInspect(templateNames[1], descriptions[1]);
  await capture(page, info, "template-persisted");
});

test("executable designer parity", async ({ page }, info) => {
  await executableDesignerJourney(page, info, capture, id => designerDefinitions.get(page)!.push(id));
});

for (const [title, mode] of [
  ["copy activity data pairs", "pairs"],
  ["copy sequence activity data pairs", "sequence-pairs"],
  ["copy scoped and portable activity data", "scopes"],
  ["preserve external activity references on copy", "external"]
] as const) test(title, async ({ page }, info) => {
  await activityDataCopyJourney(page, info, capture, cleanup => { ownedCleanups.get(page)!.push(cleanup); }, mode);
});

test("standalone HTTP trigger endpoint and delivery", async ({ page }, info) => {
  await standaloneHttpTriggerJourney(page, info, capture);
});
test("choose nested activity data", async ({ page }, info) => {
  await activityDataMembersJourney(page, info, capture, cleanup => { ownedCleanups.get(page)!.push(cleanup); });
});
test("choose declared and scoped activity data", async ({ page }, info) => {
  await activityDataSourcesJourney(page, info, capture, cleanup => { ownedCleanups.get(page)!.push(cleanup); });
});

test("Double activity output binds to text", async ({ page }, info) => {
  await numericBindingJourney(page, info, capture, cleanup => { ownedCleanups.get(page)!.push(cleanup); });
});

test("Object variable default starts as structured data", async ({ page }, info) => {
  await objectVariableDefaultJourney(page, info, capture, cleanup => { ownedCleanups.get(page)!.push(cleanup); });
});

test("choose data for activity outputs", async ({ page }, info) => {
  await chooseDataJourney(page, info, capture, cleanup => { ownedCleanups.get(page)!.push(cleanup); });
});
test("repair scoped JavaScript references", async ({ page }, info) => {
  await scopedExpressionReferencesJourney(page, info, capture, cleanup => { ownedCleanups.get(page)!.push(cleanup); });
});
test("insert JavaScript activity data", async ({ page }, info) => {
  await activityExpressionInsertionJourney(page, info, capture, cleanup => { ownedCleanups.get(page)!.push(cleanup); }, "JavaScript");
});
test("insert Liquid activity data", async ({ page }, info) => {
  await activityExpressionInsertionJourney(page, info, capture, cleanup => { ownedCleanups.get(page)!.push(cleanup); }, "Liquid");
});
test("complete typed variable members in JavaScript", async ({ page }, info) => {
  await typedVariableCompletionJourney(page, info, capture, cleanup => { ownedCleanups.get(page)!.push(cleanup); });
});
test("complete typed collection items in JavaScript", async ({ page }, info) => {
  await typedCollectionCompletionJourney(page, info, capture, cleanup => { ownedCleanups.get(page)!.push(cleanup); });
});
test("hide installed activities the kernel host cannot run", async ({ page }, info) => {
  await hiddenInstalledActivityJourney(page, info, capture, cleanup => { ownedCleanups.get(page)!.push(cleanup); });
});
if (process.env.UX_ACTIVITY_DATA_COMPOSITION === "minimal") {
  test("preserve expression data without optional modules", async ({ page }, info) => {
    await expressionModulePreservationJourney(page, info, capture, cleanup => { ownedCleanups.get(page)!.push(cleanup); });
  });
}

test("tabbed Secrets authoring and metadata", async ({ page }, info) => {
  await tabbedSecretsJourney(page, info, capture, cleanup => { ownedCleanups.get(page)!.push(cleanup); });
});

test("compact runtime Inputs retain exact captured values and accessible technical details", async ({ page }, info) => {
  await compactInputsJourney(page, info, capture, cleanup => { ownedCleanups.get(page)!.push(cleanup); });
});

test("variable rename updates script reads and lists the rest", async ({ page }, info) => {
  await variableRenameJourney(page, info, capture, cleanup => { ownedCleanups.get(page)!.push(cleanup); });
});

test("nested workflow folders and the Recycle bin", async ({ page }, info) => {
  await workflowFoldersJourney(page, info, capture, cleanup => { ownedCleanups.get(page)!.push(cleanup); });
});

test("variable lifecycle warnings and refusals", async ({ page }, info) => {
  await variableLifecycleJourney(page, info, capture, cleanup => { ownedCleanups.get(page)!.push(cleanup); });
});

test("execution navigation keeps keyboard focus and exact evidence", async ({ page }, info) => {
  await executionNavigationJourney(page, info, capture, cleanup => { ownedCleanups.get(page)!.push(cleanup); });
});

test("timeline selection retains its tab and exact occurrence", async ({ page }, info) => {
  await timelineSelectionJourney(page, info, capture, cleanup => { ownedCleanups.get(page)!.push(cleanup); });
});

test("production history occurrence and approval qualification", async ({ page }, info) => {
  await historyOccurrenceQualificationJourney(page, info, capture, cleanup => { ownedCleanups.get(page)!.push(cleanup); });
});

test("explicit authored activity names survive publication and execution", async ({ page }, info) => {
  await authoredActivityNamesJourney(page, info, capture);
});

test("named blocks across graph authoring", async ({ page }, info) => {
  test.setTimeout(240_000);
  await namedBlocksJourney(page, info, capture);
});

test("named blocks promote to reusable activities", async ({ page }, info) => {
  test.setTimeout(240_000);
  await blockPromotionJourney(page, info, capture);
});

test("named blocks preserve declared expression results", async ({ page }, info) => {
  test.setTimeout(240_000);
  await namedBlocksJourney(page, info, capture, "expression-results");
});

test("native BPMN workflow blocks preserve reviewed XML bindings", async ({ page }, info) => {
  await bpmnNamedBlocksJourney(page, info, capture, "interchange", ["workflow"]);
});

test("native BPMN reusable blocks preserve reviewed XML bindings", async ({ page }, info) => {
  await bpmnNamedBlocksJourney(page, info, capture, "interchange", ["activity"]);
});

test("native BPMN workflow blocks retain authoring boundaries", async ({ page }, info) => {
  await bpmnNamedBlocksJourney(page, info, capture, "authoring", ["workflow"]);
});

test("native BPMN reusable blocks retain authoring boundaries", async ({ page }, info) => {
  await bpmnNamedBlocksJourney(page, info, capture, "authoring", ["activity"]);
});

test("disable BPMN block commands without an available process version", async ({ page }, info) => {
  await bpmnNamedBlocksJourney(page, info, capture, "unavailable");
});

test("timeline durable diagnostics and process restart", async ({ page }, info) => {
  test.setTimeout(1_200_000);
  await timelineDiagnosticsJourney(page, info, capture, cleanup => { ownedCleanups.get(page)!.push(cleanup); });
});

test("script variable may-write analysis survives editing and reopening", async ({ page }, info) => {
  await scriptVariableWritesJourney(page, info, capture, cleanup => { ownedCleanups.get(page)!.push(cleanup); });
});

test.describe("timezone presentation", () => {
  test.use({ timezoneId: "America/New_York" });
  test("timezone preferences preserve run instants and date filters", async ({ page }, info) => {
    await timeZoneJourney(page, info, capture, cleanup => { ownedCleanups.get(page)!.push(cleanup); });
  });
});

test("workflow state native and imported authoring and inspection", async ({ page }, info) => {
  await stepWorkflowStateJourney(page, info, capture, cleanup => { ownedCleanups.get(page)!.push(cleanup); });
});

test("choose memory-only storage", async ({ page }, info) => {
  await memoryOnlyStorageJourney(page, info, capture, cleanup => { ownedCleanups.get(page)!.push(cleanup); });
});

test("Home counts workflow runs", async ({ page }, info) => {
  await homeRunHealthJourney(page, info, capture, cleanup => { ownedCleanups.get(page)!.push(cleanup); });
});

test("run error names the step as authored", async ({ page }, info) => {
  await runErrorStepNamesJourney(page, info, capture, cleanup => { ownedCleanups.get(page)!.push(cleanup); });
});

test("Log step authored in Studio writes to the host log", async ({ page }, info) => {
  await logStepJourney(page, info, capture, cleanup => { ownedCleanups.get(page)!.push(cleanup); });
});

test("Switch MatchAny case activities survive authoring publication and execution", async ({ page }, info) => {
  await switchMatchAnyJourney(page, info, capture, cleanup => { ownedCleanups.get(page)!.push(cleanup); });
});
