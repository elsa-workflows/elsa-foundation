import { expect, test, type Page } from "@playwright/test";
import axe from "axe-core";
import { runRow } from "../acceptance/runRow";

test("views and filters combine, and every filter can be removed", async ({ page }) => {
  await openRuns(page);
  await expect(page.getByText("14 runs", { exact: true })).toBeVisible();
  await page.getByRole("tab", { name: "Needs attention", exact: true }).click();
  await expect(page.getByText("11 runs", { exact: true })).toBeVisible();
  await expect(runRow(page, "run-01")).toContainText("Needs intervention");
  await page.getByLabel("Status", { exact: true }).selectOption("Running");
  await expect(page).toHaveURL(/incidentHealth=active&status=Running/);
  await expect(page.getByText("10 runs", { exact: true })).toBeVisible();

  const workflow = page.getByRole("combobox", { name: "Workflow", exact: true });
  await workflow.fill("Billing workflow");
  const options = page.locator(`#${await workflow.getAttribute("aria-controls")}`).getByRole("option");
  await expect(options).toHaveCount(2);
  await options.filter({ hasText: "billing-definition-legacy" }).click();
  await expect(page).toHaveURL(/definitionId=billing-definition-legacy/);

  await page.getByRole("button", { name: "Clear filters", exact: true }).click();
  await expect(page).toHaveURL(/\/workflows\/instances\?incidentHealth=active$/);
  await expect(page.getByText("11 runs", { exact: true })).toBeVisible();
});

test("More filters finds a run by its correlation and time, once the value is complete", async ({ page }) => {
  await openRuns(page);
  const requests = () => page.evaluate(() => (window as Window & { __goldenRunRequests?: string[] }).__goldenRunRequests!);
  await page.getByRole("button", { name: /More filters/ }).click();
  const before = (await requests()).length;
  await page.getByLabel("Correlation ID", { exact: true }).pressSequentially("corr-08");
  expect(await requests()).toHaveLength(before);
  await page.keyboard.press("Enter");
  await expect(page.getByText("1 run", { exact: true })).toBeVisible();
  await expect(runRow(page, "run-08")).toBeVisible();
  await page.getByLabel("From", { exact: true }).fill("2030-01-01T00:00");
  await page.keyboard.press("Enter");
  await expect(page.getByRole("heading", { name: "No runs match your filters" })).toBeVisible();
  expect(new URL((await requests()).at(-1)!, page.url()).searchParams.get("from")).toMatch(/Z$/);
});

test("a run leads back to the same filtered list, through Runs and browser Back", async ({ page }) => {
  await openRuns(page);
  await page.getByRole("tab", { name: "Needs attention", exact: true }).click();
  await expect(page.getByText("11 runs", { exact: true })).toBeVisible();
  await runRow(page, "run-12").getByRole("link").click();
  await expect(detailHeading(page)).toBeVisible();
  await page.goBack();
  await expect(page).toHaveURL(/instances\?incidentHealth=active$/);
  await runRow(page, "run-12").press("Enter");
  await expect(detailHeading(page)).toBeVisible();
  await page.getByRole("link", { name: "Runs", exact: true }).click();
  await expect(page).toHaveURL(/instances\?incidentHealth=active$/);
  await expect(runRow(page, "run-12")).toBeVisible();

  await page.goto("/golden-runs.html?directRun=run-01");
  await expect(page.getByRole("link", { name: "Runs", exact: true })).toHaveAttribute("href", "/workflows/instances");
});

test("run details show how the run was recorded and its incidents", async ({ page }) => {
  await page.goto("/golden-runs.html?directRun=run-12");
  await page.context().grantPermissions(["clipboard-read", "clipboard-write"]);
  await page.getByRole("tab", { name: "Details" }).click();
  await page.getByRole("button", { name: "Copy Workflow Instance ID", exact: true }).click();
  await expect.poll(() => page.evaluate(() => navigator.clipboard.readText())).toBe("run-12");
  const facts = page.locator(".wf-instance-meta");
  for (const fact of ["corr-12", "Checkpoint cadence", "Balanced", "Inspection detail", "Boundary-level", "checkpoints at boundaries"])
    await expect(facts).toContainText(fact);
  await expect(page.getByRole("note")).toContainText("folded to the commit boundary");
  await page.getByRole("tab", { name: /^Issues/ }).click();
  await expect(page.locator(".wf-instance-incident")).toContainText("Fixture incident for run-12");
  await expect(page.locator(".wf-instance-incident")).toContainText("Non-blocking · Active");

  await page.goto("/golden-runs.html?directRun=run-01");
  await page.getByRole("tab", { name: "Details" }).click();
  for (const fact of ["Durable", "Inspection detail", "Activity-level", "checkpoints after every activity", "Per-activity data is exact"])
    await expect(facts).toContainText(fact);
  await expect(page.getByRole("note")).toHaveCount(0);
  await page.getByRole("tab", { name: /^Issues/ }).click();
  await expect(page.locator(".wf-instance-incident")).toContainText("Needs intervention · Active");
});

for (const width of [390, 1440]) {
  test(`a run with long names keeps its name and status in view (${width}px)`, async ({ page }, info) => {
    await page.setViewportSize({ width, height: 900 });
    await page.goto("/golden-runs.html?workbench-shell=1&counts=unreported");
    const row = runRow(page, "run-14-quarterly-reconciliation-2026-10-20-long-execution-reference");
    await row.scrollIntoViewIfNeeded();
    await expect(row.getByRole("link")).toBeInViewport({ ratio: 1 });
    await expect(row.getByText("Faulted · billing.payment-declined", { exact: true })).toBeInViewport({ ratio: 1 });
    expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true);
    await page.screenshot({ path: info.outputPath("runs.png") });
    await page.addScriptTag({ content: axe.source });
    const violations = await page.evaluate(async () => (await window.axe.run(document.querySelector("main")!)).violations.map(({ id, nodes }) => ({ id, html: nodes[0].html })));
    expect(violations).toEqual([]);
  });
}

test("a failed load can be retried", async ({ page }) => {
  await page.goto("/golden-runs.html?fixtureDelay=1&fixtureError=1");
  await expect(page.getByRole("status").filter({ hasText: "Loading runs" })).toBeAttached();
  await expect(page.getByRole("alert")).toContainText("Fixture runtime request failed");
  await page.getByRole("button", { name: "Try again" }).click();
  await expect(runRow(page, "run-01")).toBeVisible();
});

test("older hosts omit checkpoint cadence and inspection without changing the details summary", async ({ page }) => {
  await page.goto("/golden-runs.html?directRun=run-13");
  await expect(detailHeading(page)).toBeVisible();
  await page.getByRole("tab", { name: "Details" }).click();
  await expect(page.locator(".wf-instance-meta")).toContainText("corr-13");
  await expect(page.locator(".wf-instance-meta")).not.toContainText("Checkpoint cadence");
  await expect(page.locator(".wf-instance-meta")).not.toContainText("Inspection");
  await expect(page.getByRole("note")).toHaveCount(0);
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
  await expect(runRow(page, "run-01")).toBeVisible();
}

function detailHeading(page: Page) {
  return page.locator(".wf-detail-header").getByRole("heading", { level: 2 });
}
