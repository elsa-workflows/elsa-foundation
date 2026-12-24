import { expect, test, type Locator, type Page } from "@playwright/test";
import axe from "axe-core";

test("primary triage filters active health across pages and composes with Running", async ({ page }) => {
  await openRuns(page);
  await page.getByLabel("Workflow run page size").selectOption("10");

  await page.getByRole("button", { name: "Needs attention", exact: true }).click();
  await expect(page.getByRole("button", { name: "Needs attention", exact: true })).toHaveAttribute("aria-pressed", "true");
  await expect(inspectRun(page, "run-01")).toBeVisible();
  await expect(inspectRun(page, "run-10")).toBeVisible();
  await expect(page.getByText("Showing 10 of 11 matching runs")).toBeVisible();
  await expect(page.getByText("1 active · 1 blocking · Needs intervention")).toBeVisible();
  await expect(page.getByText("1 active · Non-blocking").first()).toBeVisible();

  await page.getByRole("button", { name: "Next workflow run page" }).click();
  await expect(inspectRun(page, "run-12")).toBeVisible();
  await expect(page.getByText("Showing 1 of 11 matching runs")).toBeVisible();
  await expect(inspectRun(page, "run-13")).toHaveCount(0);

  await page.getByRole("button", { name: "Clear filters" }).click();
  await page.getByRole("button", { name: "Running" }).click();
  await expect(page.getByText("Showing 10 of 11 matching runs")).toBeVisible();
  await expect(inspectRun(page, "run-11")).toHaveCount(0);
  await page.getByRole("button", { name: "Next workflow run page" }).click();
  await expect(inspectRun(page, "run-11")).toBeVisible();
  await expect(runRow(page, "run-11").getByText("No active incidents", { exact: true })).toBeVisible();
  await page.getByRole("button", { name: "Needs attention", exact: true }).click();
  await expect(page.getByText("Showing 10 of 10 matching runs")).toBeVisible();
  await expect(inspectRun(page, "run-10")).toBeVisible();
  await expect(inspectRun(page, "run-12")).toHaveCount(0);
});

test("Run Kind labels fit on one line with aligned columns and local narrow-screen overflow", async ({ page }) => {
  for (const fixture of [
    { query: "", deletable: true },
    { query: "?deletion=unsupported", deletable: false }
  ]) {
    await page.setViewportSize({ width: 1280, height: 800 });
    await page.goto(`/golden-runs.html${fixture.query}`);

    const table = page.locator(".wf-instance-grid");
    await expect(table).toBeVisible();
    if (fixture.deletable) await expect(table).toHaveClass(/wf-instance-grid--deletable/);
    else await expect(table).not.toHaveClass(/wf-instance-grid--deletable/);

    for (const [executionId, expectedKind] of [
      ["run-01", "Published Run"],
      ["run-13", "Background Weaver Run"]
    ]) {
      const row = runRow(page, executionId);
      const kindCell = row.getByRole("cell").nth(3);
      await expect(kindCell).toHaveText(expectedKind);

      const geometry = await kindCell.evaluate(element => {
        const row = element.parentElement!;
        const grid = row.parentElement!;
        const range = document.createRange();
        range.selectNodeContents(element);
        const kindHeader = grid.querySelector<HTMLElement>(".wf-grid-head > [role=columnheader]:nth-child(4)")!;
        const statusHeader = grid.querySelector<HTMLElement>(".wf-grid-head > [role=columnheader]:nth-child(5)")!;
        const statusCell = row.children[4] as HTMLElement;
        return {
          lineCount: range.getClientRects().length,
          kindHeaderLeft: kindHeader.getBoundingClientRect().left,
          kindCellLeft: element.getBoundingClientRect().left,
          statusHeaderLeft: statusHeader.getBoundingClientRect().left,
          statusCellLeft: statusCell.getBoundingClientRect().left
        };
      });

      expect(geometry.lineCount, `${expectedKind} rendered lines`).toBe(1);
      expect(Math.abs(geometry.kindHeaderLeft - geometry.kindCellLeft), `${expectedKind} Kind header alignment`).toBeLessThanOrEqual(1);
      expect(Math.abs(geometry.statusHeaderLeft - geometry.statusCellLeft), `${expectedKind} Status header alignment`).toBeLessThanOrEqual(1);
    }

    await page.setViewportSize({ width: 390, height: 844 });
    const narrowOverflow = await table.evaluate(element => ({
      hasLocalOverflow: element.scrollWidth > element.clientWidth,
      documentWidth: document.documentElement.scrollWidth,
      viewportWidth: window.innerWidth
    }));
    expect(narrowOverflow.hasLocalOverflow).toBe(true);
    expect(narrowOverflow.documentWidth).toBeLessThanOrEqual(narrowOverflow.viewportWidth);
  }
});

test("a host that does not count activities or incidents shows them as unknown, and a sub-status stays in its column", async ({ page }) => {
  await page.setViewportSize({ width: 1440, height: 900 });
  await page.goto("/golden-runs.html?counts=unreported&health=unsupported");
  const row = runRow(page, "run-14-quarterly-reconciliation-2026-10-20-long-execution-reference");
  const cells = row.getByRole("cell");
  await expect(cells.nth(4)).toContainText("Faulted");
  await expect(cells.nth(5)).toHaveText("UnknownCurrent health unavailable");
  await expect(cells.nth(6)).toHaveText("—Activity and incident counts not reported by this host");
  await expect(page.locator(".wf-instance-grid")).not.toContainText(/\b0 activities|Healthy/);
  const subStatus = cells.nth(4).locator("small");
  await expect(subStatus).toHaveText("billing.payment-declined");
  // A sub-status longer than the column wraps instead of being cut off.
  expect(await subStatus.evaluate(element => element.scrollWidth <= element.clientWidth)).toBe(true);
  const overflow = await cells.nth(4).evaluate(cell => {
    const right = Math.max(...[...cell.children].map(child => child.getBoundingClientRect().right));
    return { right, cellRight: cell.getBoundingClientRect().right, healthLeft: cell.nextElementSibling!.getBoundingClientRect().left };
  });
  expect(overflow.right, "the status and sub-status stay inside their cell").toBeLessThanOrEqual(overflow.cellRight + 0.5);
  expect(overflow.right, "the status and sub-status do not reach the Health column").toBeLessThan(overflow.healthLeft);
  await row.scrollIntoViewIfNeeded();
  await page.screenshot({ path: test.info().outputPath("runs-uncounted-kernel-host.png") });
});

test("workflow choice, advanced drafts, applied chips, selection and exact copy stay separate", async ({ page }) => {
  await openRuns(page);
  await page.getByLabel("Workflow run page size").selectOption("50");
  const executionId = "run-14-quarterly-reconciliation-2026-10-20-long-execution-reference";
  const row = runRow(page, executionId);
  await expect(row).toBeVisible();
  await expect(inspectRun(page, executionId)).toHaveAccessibleName(`Inspect workflow run ${executionId} · Quarterly regional reconciliation and partner settlement`);
  await expect(row.getByLabel(`Execution ID: ${executionId}`)).toBeVisible();
  await expect(page.locator(".wf-run-deletion-toolbar")).toHaveCount(0);

  const requestCountBeforeTyping = await readRunRequests(page).then(requests => requests.length);
  await openMoreFilters(page);
  await page.getByLabel("Workflow run execution id").fill(executionId);
  expect(await readRunRequests(page)).toHaveLength(requestCountBeforeTyping);
  await page.getByRole("button", { name: /More filters/ }).click();
  await page.getByRole("button", { name: /More filters/ }).click();
  await expect(page.getByLabel("Workflow run execution id")).toHaveValue(executionId);
  await page.getByRole("button", { name: "Apply filters" }).click();
  await expect(inspectRun(page, executionId)).toBeVisible();
  await expect(page.getByText(`Execution ID: ${executionId}`)).toBeVisible();

  await page.getByRole("button", { name: "Remove Execution ID filter" }).click();
  await expect(page.getByText("Showing 14 of 14 matching runs")).toBeVisible();
  await openMoreFilters(page);
  await page.getByLabel("Correlation").fill("corr-08");
  await page.getByLabel("From").fill("2026-10-20T00:00");
  await page.getByLabel("To").fill("2026-10-20T23:59");
  await page.getByRole("button", { name: "Apply filters" }).click();
  await expect(page.getByText("Showing 1 of 1 matching runs")).toBeVisible();
  await expect(inspectRun(page, "run-08")).toBeVisible();
  const dateRequest = (await readRunRequests(page))
    .map(path => new URL(path, "http://golden-runs.fixture"))
    .find(url => url.searchParams.get("correlationId") === "corr-08");
  expect(dateRequest?.searchParams.get("from")).toBeTruthy();
  expect(dateRequest?.searchParams.get("to")).toBeTruthy();
  await page.getByRole("button", { name: "Remove Correlation filter" }).click();
  await expect(page.getByText("Showing 14 of 14 matching runs")).toBeVisible();
  await page.getByRole("button", { name: "Clear filters" }).click();
  await expect(page.getByText("Showing 14 of 14 matching runs")).toBeVisible();

  const selectableRow = runRow(page, executionId);
  await selectableRow.getByRole("checkbox", { name: `Select workflow run ${executionId}` }).check();
  await expect(page.getByRole("button", { name: "Delete selected" })).toBeVisible();

  await page.context().grantPermissions(["clipboard-read", "clipboard-write"]);
  await selectableRow.getByRole("button", { name: "Copy Execution ID" }).click();
  await expect.poll(() => page.evaluate(() => navigator.clipboard.readText())).toBe(executionId);
  await expect(page).toHaveURL(/\/workflows\/instances(?:\?|$)/);

  const workflowSearch = page.getByRole("combobox", { name: "Workflow", exact: true });
  await workflowSearch.fill("Billing workflow");
  const listboxId = await workflowSearch.getAttribute("aria-controls");
  expect(listboxId).toBeTruthy();
  const options = page.locator(`#${listboxId}`).getByRole("option");
  await expect(options).toHaveCount(2);
  await expect(options.nth(0)).toContainText("billing-definition-current");
  await expect(options.nth(1)).toContainText("billing-definition-legacy");
  await workflowSearch.press("ArrowDown");
  await workflowSearch.press("ArrowDown");
  await workflowSearch.press("Enter");
  await expect(page).toHaveURL(/definitionId=billing-definition-legacy/);
  await expect(page.getByText("Showing 6 of 6 matching runs")).toBeVisible();
  await expect(page.getByLabel("Workflow definition ID: billing-definition-legacy")).toBeVisible();
  await expectPrimaryFiltersAligned(page);
  await expect(page.locator(".wf-run-deletion-toolbar")).toHaveCount(0);
});

test("detail restores the filtered second page through Runs and browser Back", async ({ page }) => {
  await openRuns(page);
  await page.getByLabel("Workflow run page size").selectOption("10");
  await page.getByRole("button", { name: "Needs attention" }).click();
  await expect(page.getByText("Showing 10 of 11 matching runs")).toBeVisible();
  await page.getByRole("button", { name: "Next workflow run page" }).click();
  await expect(inspectRun(page, "run-12")).toBeVisible();
  await inspectRun(page, "run-12").click();
  await expect(detailHeading(page)).toBeVisible();
  await page.getByRole("tab", { name: "Details" }).click();
  await page.context().grantPermissions(["clipboard-read", "clipboard-write"]);
  const instanceIdCopy = page.getByRole("button", { name: "Copy Workflow Instance ID", exact: true });
  await expect(instanceIdCopy).toBeVisible();
  await instanceIdCopy.click();
  await expect.poll(() => page.evaluate(() => navigator.clipboard.readText())).toBe("run-12");
  await expect(page.locator(".wf-instance-meta")).toContainText("corr-12");
  await expect(page.locator(".wf-instance-meta")).toContainText("Checkpoint cadence");
  await expect(page.locator(".wf-instance-meta")).toContainText("Balanced");
  await expect(page.locator(".wf-instance-meta")).toContainText("Inspection detail");
  await expect(page.locator(".wf-instance-meta")).toContainText("Boundary-level");
  await expect(page.locator(".wf-instance-meta")).toContainText("checkpoints at boundaries");
  await expect(page.getByRole("note")).toContainText("folded to the commit boundary");
  await page.getByRole("tab", { name: /^Issues/ }).click();
  await expect(page.locator(".wf-instance-incident")).toContainText("Fixture incident for run-12");
  await expect(page.locator(".wf-instance-incident")).toContainText("Non-blocking · Active");

  await page.goBack();
  await expect(page).toHaveURL(/incidentHealth=active/);
  await expect(page).toHaveURL(/cursor=golden-runs-page-2/);
  await expect(inspectRun(page, "run-12")).toBeVisible();

  await inspectRun(page, "run-12").click();
  await expect(detailHeading(page)).toBeVisible();
  const returnTo = new URL(page.url()).searchParams.get("returnTo");
  expect(returnTo).toBeTruthy();
  const returnUrl = new URL(returnTo!, "http://golden-runs.fixture");
  expect(returnUrl.pathname).toBe("/workflows/instances");
  expect(returnUrl.searchParams.get("incidentHealth")).toBe("active");
  expect(returnUrl.searchParams.get("cursor")).toBe("golden-runs-page-2");
  expect(returnUrl.searchParams.get("pageSize")).toBe("10");

  const runsBreadcrumb = page.getByRole("link", { name: "Runs", exact: true });
  const runsReturn = new URL((await runsBreadcrumb.getAttribute("href"))!, page.url());
  expect(runsReturn.pathname).toBe("/workflows/instances");
  expect(runsReturn.searchParams.get("incidentHealth")).toBe("active");
  expect(runsReturn.searchParams.get("cursor")).toBe("golden-runs-page-2");
  await runsBreadcrumb.focus();
  await page.keyboard.press("Enter");
  await expect(page).toHaveURL(/incidentHealth=active/);
  await expect(page).toHaveURL(/cursor=golden-runs-page-2/);
  await expect(inspectRun(page, "run-12")).toBeVisible();
  await page.getByRole("button", { name: "Clear filters" }).click();
  await inspectRun(page, "run-01").click();
  await expect(detailHeading(page)).toBeVisible();
  await page.getByRole("tab", { name: "Details" }).click();
  await expect(page.locator(".wf-instance-meta")).toContainText("Durable");
  await expect(page.locator(".wf-instance-meta")).toContainText("Inspection detail");
  await expect(page.locator(".wf-instance-meta")).toContainText("Activity-level");
  await expect(page.locator(".wf-instance-meta")).toContainText("checkpoints after every activity");
  await expect(page.locator(".wf-instance-meta")).toContainText("Per-activity data is exact");
  await expect(page.getByRole("note")).toHaveCount(0);
  await page.getByRole("tab", { name: /^Issues/ }).click();
  await expect(page.locator(".wf-instance-incident")).toContainText("Fixture incident for run-01");
  await expect(page.locator(".wf-instance-incident")).toContainText("Needs intervention · Active");

  await page.goto("/golden-runs.html?directRun=run-01");
  await expect(detailHeading(page)).toBeVisible();
  const directRunsBreadcrumb = page.getByRole("link", { name: "Runs", exact: true });
  await expect(directRunsBreadcrumb).toHaveAttribute("href", "/workflows/instances");
  await directRunsBreadcrumb.click();
  await expect(page).toHaveURL(/\/workflows\/instances(?:\?|$)/);
  await expect(page).not.toHaveURL(/returnTo=/);
});

test("older hosts omit checkpoint cadence and inspection without changing the details summary", async ({ page }) => {
  await page.addInitScript(() => {
    localStorage.setItem("elsa-studio-theme", "classic");
    localStorage.setItem("elsa-studio-theme-mode", "light");
  });
  await page.goto("/golden-runs.html?directRun=run-13");
  await expect(detailHeading(page)).toBeVisible();
  await page.getByRole("tab", { name: "Details" }).click();
  await expect(page.locator(".wf-instance-meta")).toContainText("corr-13");
  await expect(page.locator(".wf-instance-meta")).not.toContainText("Checkpoint cadence");
  await expect(page.locator(".wf-instance-meta")).not.toContainText("Inspection");
  await expect(page.getByRole("note")).toHaveCount(0);
});

for (const mode of ["light", "dark"] as const) for (const width of [1280, 1440, 840, 540, 390]) {
  test(`long run identities remain copyable and keyboard inspection works (${mode}, ${width}px)`, async ({ page, context }) => {
    await context.grantPermissions(["clipboard-read", "clipboard-write"]);
    await page.addInitScript(value => localStorage.setItem("elsa-studio-theme-mode", value), mode);
    await page.setViewportSize({ width, height: 844 });
    await page.goto("/golden-runs.html");
    await expect(page.locator("html")).toHaveAttribute("data-theme-mode", mode);
    await page.getByLabel("Workflow run page size").selectOption("50");
    const executionId = "run-14-quarterly-reconciliation-2026-10-20-long-execution-reference";
    const row = runRow(page, executionId);
    await expect(row).toBeVisible();
    const listUrl = page.url();
    const rowHeight = (await row.boundingBox())!.height;
    await expectIdentifierValues(row, [["Execution ID", executionId]]);
    await row.getByRole("button", { name: "Copy Execution ID", exact: true }).click();
    await expect.poll(() => page.evaluate(() => navigator.clipboard.readText())).toBe(executionId);

    const trigger = row.getByRole("button", { name: `Identifiers for ${executionId}`, exact: true });
    await trigger.click();
    const dialog = page.getByRole("dialog", { name: `Workflow run identifiers for ${executionId}`, exact: true });
    const identifiers = [
      ["Executable ID", "artifact-quarterly-regional-reconciliation-release-2026-10-20"],
      ["Definition ID", "definition-quarterly-regional-reconciliation-with-a-long-stable-identity"],
      ["Definition version ID", "billing-definition-very-long-version-2026-10-20-regional-partner-settlement-v14"]
    ] as const;
    await expectIdentifierValues(dialog, identifiers);
    for (const [label, value] of identifiers) {
      await dialog.getByRole("button", { name: `Copy ${label}`, exact: true }).click();
      await expect.poll(() => page.evaluate(() => navigator.clipboard.readText())).toBe(value);
    }
    const fields = await dialog.locator(".studio-copyable-identifier").evaluateAll(elements => elements.map(field => {
      const label = field.querySelector(".studio-copyable-identifier__label")!.getBoundingClientRect();
      const value = field.querySelector(".studio-copyable-identifier__value")!.getBoundingClientRect();
      const bounds = field.getBoundingClientRect();
      return { left: bounds.left, right: bounds.right, labelBottom: label.bottom, valueTop: value.top };
    }));
    expect(fields).toHaveLength(3);
    for (const field of fields) {
      expect(field.left).toBeGreaterThanOrEqual(0);
      expect(field.right).toBeLessThanOrEqual(width);
      expect(field.labelBottom).toBeLessThanOrEqual(field.valueTop);
    }
    expect((await row.boundingBox())!.height).toBe(rowHeight);
    await page.keyboard.press("Escape");
    await expect(trigger).toBeFocused();
    await row.getByRole("button", { name: `Actions for workflow run ${executionId}`, exact: true }).click();
    await expect(page.getByRole("menuitem", { name: "Delete", exact: true })).toBeVisible();
    await page.keyboard.press("Escape");
    expect(page.url()).toBe(listUrl);
    expect(await page.evaluate(() => document.documentElement.scrollWidth > innerWidth)).toBe(false);
    await expect(page.locator(".wf-instance-canvas-shell")).toHaveCount(0);
    await row.focus();
    await row.press("Enter");
    await expect(detailHeading(page)).toBeVisible();
  });
}

test("primary run identity remains visible and exactly copyable inside the narrow Workbench gutter", async ({ page }) => {
  const executionId = "run-14-quarterly-reconciliation-2026-10-20-long-execution-reference";
  await page.context().grantPermissions(["clipboard-read", "clipboard-write"]);

  for (const width of [320, 390]) {
    await page.setViewportSize({ width, height: 844 });
    await page.goto("/golden-runs.html?workbench-shell=1");
    await page.getByLabel("Workflow run page size").selectOption("50");
    const listUrl = page.url();
    const row = runRow(page, executionId);
    await expect(row).toBeVisible();

    const primaryCopy = row.getByRole("button", { name: "Copy Execution ID" });
    await primaryCopy.focus();
    const geometry = await row.evaluate(element => {
      const grid = element.closest<HTMLElement>(".wf-instance-grid--deletable")!;
      const host = element.querySelector<HTMLElement>(".wf-run-primary-identifier")!;
      const field = host.querySelector<HTMLElement>(".studio-copyable-identifier")!;
      const value = field.querySelector<HTMLElement>(".studio-copyable-identifier__value")!.getBoundingClientRect();
      const button = field.querySelector<HTMLElement>(".studio-copyable-identifier__button")!.getBoundingClientRect();
      const [gridBounds, hostBounds, fieldBounds] = [grid, host, field].map(item => item.getBoundingClientRect());
      const visibleLeft = gridBounds.left + grid.clientLeft;
      return {
        visibleLeft,
        visibleRight: visibleLeft + grid.clientWidth,
        host: { left: hostBounds.left, right: hostBounds.right },
        field: { left: fieldBounds.left, right: fieldBounds.right },
        value: { left: value.left, right: value.right, width: value.width, top: value.top },
        button: { left: button.left, right: button.right },
        documentWidth: document.documentElement.scrollWidth,
        viewportWidth: window.innerWidth
      };
    });

    expect(geometry.value.width, `Execution ID value width at ${width}px`).toBeGreaterThanOrEqual(16);
    // The label lives in the column header; focus must still reveal a readable exact value.
    await expect(page.getByRole("columnheader", { name: "Execution ID", exact: true })).toBeVisible();
    expect(Math.min(geometry.value.right, geometry.visibleRight) - Math.max(geometry.value.left, geometry.visibleLeft),
      `Visible Execution ID value at ${width}px`).toBeGreaterThanOrEqual(16);
    expect(geometry.field.left).toBeGreaterThanOrEqual(geometry.host.left - 1);
    expect(geometry.field.right).toBeLessThanOrEqual(geometry.host.right + 1);
    expect(geometry.value.left).toBeGreaterThanOrEqual(geometry.host.left - 1);
    expect(geometry.value.right).toBeLessThanOrEqual(geometry.button.left + 1);
    expect(geometry.button.left).toBeGreaterThanOrEqual(geometry.field.left - 1);
    expect(geometry.button.right).toBeLessThanOrEqual(geometry.field.right + 1);
    expect(geometry.button.left).toBeGreaterThanOrEqual(geometry.host.left - 1);
    expect(geometry.button.right).toBeLessThanOrEqual(geometry.host.right + 1);
    expect(geometry.button.left).toBeGreaterThanOrEqual(geometry.visibleLeft - 1);
    expect(geometry.button.right).toBeLessThanOrEqual(geometry.visibleRight + 1);
    expect(geometry.documentWidth).toBeLessThanOrEqual(geometry.viewportWidth);

    await page.keyboard.press("Enter");
    await expect(row.getByRole("status").filter({ hasText: "Execution ID copied" })).toBeAttached();
    await expect(primaryCopy).toBeFocused();
    await expect.poll(() => page.evaluate(() => navigator.clipboard.readText())).toBe(executionId);
    await expect(row).toBeVisible();
    await expect(page.locator(".wf-instance-canvas-shell")).toHaveCount(0);
    expect(page.url()).toBe(listUrl);
  }
});

test("loading, empty, unsupported and failed states stay distinct and failure can retry", async ({ page }) => {
  await page.setViewportSize({ width: 1280, height: 800 });
  await page.goto("/golden-runs.html?fixtureDelay=1&fixtureError=1");
  await expect(page.getByRole("status", { name: "Loading workflow runs" })).toBeVisible();
  await expect(page.getByRole("alert")).toContainText("Fixture runtime request failed");
  await page.getByRole("button", { name: "Retry" }).click();
  await expect(inspectRun(page, "run-01")).toBeVisible();

  await page.goto("/golden-runs.html?workflowExecutionId=missing-run");
  await expect(page.getByText("No workflow runs match these filters")).toBeVisible();

  await page.goto("/golden-runs.html?health=unsupported");
  const healthButton = page.getByRole("button", { name: "Needs attention" });
  await expect(healthButton).toBeDisabled();
  await expect(page.locator(`#${await healthButton.getAttribute("aria-describedby")}`)).toContainText("not available from this host");

  await page.addScriptTag({ content: axe.source });
  const violations = await page.evaluate(async () => {
    const filterSurface = document.querySelector(".wf-run-filters");
    if (!filterSurface) throw new Error("Workflow run filters were not rendered");
    const result = await (window as Window & {
      axe: { run: (root: Element, options: object) => Promise<{ violations: Array<{ id: string; impact: string | null }> }> };
    }).axe.run(filterSurface, { resultTypes: ["violations"] });
    return result.violations.filter(violation => violation.impact === "critical" || violation.impact === "serious");
  });
  expect(violations).toEqual([]);
});

test("Run detail keeps navigation and refresh available without stale identity while loading or failed", async ({ page }) => {
  await page.setViewportSize({ width: 1280, height: 800 });
  await page.goto("/golden-runs.html?directRun=run-01&fixtureDelay=1");

  const header = page.locator(".wf-detail-header");
  await expect(header.getByRole("heading", { name: "Run", exact: true })).toBeVisible();
  await expect(header.getByRole("link", { name: "Runs", exact: true })).toBeVisible();
  await expect(header.getByRole("button", { name: "Refresh execution", exact: true })).toBeVisible();
  await expect(header).not.toContainText("Billing workflow");
  await expect(header).not.toContainText("Running");
  await expect(page.getByText("Loading workflow run...", { exact: true })).toBeVisible();

  await page.goto("/golden-runs.html?directRun=missing-run");
  await expect(header.getByRole("heading", { name: "Run", exact: true })).toBeVisible();
  await expect(header.getByRole("link", { name: "Runs", exact: true })).toBeVisible();
  await expect(header.getByRole("button", { name: "Refresh execution", exact: true })).toBeVisible();
  await expect(header).not.toContainText("Billing workflow");
  await expect(page.getByText("Unknown fixture run missing-run")).toBeVisible();
});

async function openRuns(page: Page) {
  await page.setViewportSize({ width: 1280, height: 800 });
  await page.goto("/golden-runs.html");
  await expect(page.getByRole("heading", { name: "Runs" })).toBeVisible();
  await expect(page.getByRole("row", { name: /run-01/ })).toBeVisible();
}

function detailHeading(page: Page) {
  return page.locator(".wf-detail-header").getByRole("heading", { level: 2 });
}

async function openMoreFilters(page: Page) {
  const disclosure = page.getByRole("button", { name: /More filters/ });
  if (await disclosure.getAttribute("aria-expanded") !== "true") await disclosure.click();
}

function inspectRun(page: Page, executionId: string) {
  const escapedId = executionId.replace(/[.*+?^${}()|[\]\\]/g, "\\$&");
  return page.getByRole("button", { name: new RegExp(`^Inspect workflow run ${escapedId} · `) });
}

function runRow(page: Page, executionId: string) {
  return page.locator(".wf-grid-row").filter({
    has: inspectRun(page, executionId)
  });
}

async function expectIdentifierValues(row: Locator, identifiers: readonly (readonly [string, string])[]) {
  for (const [label, value] of identifiers) {
    const visibleId = row.getByLabel(`${label}: ${value}`);
    await expect(visibleId).toBeVisible();
    expect((await visibleId.boundingBox())?.width ?? 0).toBeGreaterThan(0);
    await expect(row.getByRole("button", { name: `Copy ${label}` })).toBeVisible();
  }
}

async function expectPrimaryFiltersAligned(page: Page) {
  // Measure one rendered frame: row-name hydration can move the scroll anchor between separate boundingBox calls.
  await expect.poll(() => page.locator(".wf-run-filters > .studio-collection-toolbar").evaluate(toolbar => {
    const input = toolbar.querySelector<HTMLInputElement>('input[role="combobox"]');
    if (!input) return Number.POSITIVE_INFINITY;
    const inputBounds = input.getBoundingClientRect();
    const inputCenter = inputBounds.y + inputBounds.height / 2;
    const buttons = [...toolbar.querySelectorAll("button")];
    return Math.max(...["Needs attention", "Running", "Clear filters"].map(name => {
      const button = buttons.find(candidate => candidate.textContent?.trim() === name);
      if (!button) return Number.POSITIVE_INFINITY;
      const bounds = button.getBoundingClientRect();
      return Math.abs(bounds.y + bounds.height / 2 - inputCenter);
    }));
  })).toBeLessThanOrEqual(2);
}

async function readRunRequests(page: Page) {
  return page.evaluate(() => (window as Window & { __goldenRunRequests?: string[] }).__goldenRunRequests ?? []);
}
