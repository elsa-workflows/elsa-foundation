import { expect, test, type Page } from "@playwright/test";
import axe from "axe-core";

// The paired step list for a compensation scope, authored and read-only.

test("authors steps by keyboard and keeps each row's pairing readable", async ({ page }) => {
  await page.setViewportSize({ width: 1200, height: 800 });
  await page.goto("/?mode=compensation-scope&theme=light");

  const rows = page.getByRole("listitem");
  await expect(rows).toHaveCount(3);
  await expect(rows.nth(0)).toHaveAccessibleName("Step 1, Reserve inventory, compensated by Release inventory");
  await expect(rows.nth(2)).toHaveAccessibleName("Step 3, Confirm order, no compensation");

  // Arrow keys move between the same cell of neighbouring rows.
  await page.getByRole("button", { name: "Step 1, Reserve inventory: Reserve inventory", exact: true }).focus();
  await page.keyboard.press("ArrowDown");
  await expect(page.getByRole("button", { name: "Step 2, Reserve delivery: Reserve delivery", exact: true })).toBeFocused();

  // Rename, reorder and remove a compensation; each edit is announced and lands in the scope's steps.
  const name = page.getByRole("textbox", { name: "Name of step 3" });
  await name.fill("Confirm");
  await name.press("Tab");
  await expect(page.getByTestId("fixture-steps")).toHaveText("Reserve inventory|Reserve delivery|Confirm");
  await page.getByRole("button", { name: "Move Confirm up", exact: true }).press("Enter");
  await expect(page.getByTestId("fixture-steps")).toHaveText("Reserve inventory|Confirm|Reserve delivery");
  await expect(page.getByRole("button", { name: "Move Confirm up", exact: true })).toBeFocused();
  await page.keyboard.press("Enter");
  await expect(page.getByTestId("fixture-steps")).toHaveText("Confirm|Reserve inventory|Reserve delivery");
  await expect(page.getByRole("button", { name: "Move Confirm down", exact: true })).toBeFocused();
  await page.keyboard.press("Enter");
  await expect(page.getByTestId("fixture-steps")).toHaveText("Reserve inventory|Confirm|Reserve delivery");
  await page.getByRole("button", { name: "Remove compensation for Reserve inventory", exact: true }).press("Enter");
  await expect(rows.nth(0)).toHaveAccessibleName("Step 1, Reserve inventory, no compensation");

  // Adding a compensation asks the host for an activity for that row.
  await page.getByRole("button", { name: "Add compensation for Reserve inventory", exact: true }).press("Enter");
  await expect(page.getByTestId("fixture-requested")).toHaveText("compensation:0");
});

for (const theme of ["light", "dark"]) for (const width of [390, 1200]) {
  test(`groups the step header, aligns paired activities and removes a step activity (${theme}, ${width}px)`, async ({ page }, testInfo) => {
    await page.setViewportSize({ width, height: 900 });
    await page.goto(`/?mode=compensation-scope&theme=${theme}`);
    const first = page.getByRole("listitem").first();
    const header = first.locator(".wf-compensation-row-heading");
    await expect(header.getByRole("textbox", { name: "Name of step 1" })).toHaveValue("Reserve inventory");
    await expect(header.getByRole("button", { name: "Delete step Reserve inventory", exact: true })).toBeVisible();
    const forward = first.getByRole("button", { name: "Step 1, Reserve inventory: Reserve inventory", exact: true });
    const compensation = first.getByRole("button", { name: "Compensation for Reserve inventory: Release inventory", exact: true });
    const [headerBox, forwardBox, compensationBox] = await Promise.all([header.boundingBox(), forward.boundingBox(), compensation.boundingBox()]);
    expect(headerBox!.y + headerBox!.height).toBeLessThanOrEqual(forwardBox!.y);
    expect(headerBox!.x + headerBox!.width).toBeGreaterThanOrEqual(compensationBox!.x + compensationBox!.width);
    if (width > 768) expect(Math.abs(forwardBox!.y - compensationBox!.y)).toBeLessThanOrEqual(1);
    else expect(Math.abs(forwardBox!.x - compensationBox!.x)).toBeLessThanOrEqual(1);
    await page.screenshot({ path: testInfo.outputPath("paired-compensation-steps.png") });
    await forward.click();
    const remove = first.getByRole("button", { name: "Remove activity from Reserve inventory", exact: true });
    await remove.focus();
    await remove.press("Enter");
    const choose = first.getByRole("button", { name: "Choose the activity for Reserve inventory", exact: true });
    await expect(choose).toBeFocused();
    await expect(compensation).toBeVisible();
    await expect(page.getByRole("listitem")).toHaveCount(3);
    await expect(first.getByRole("textbox", { name: "Name of step 1" })).toHaveValue("Reserve inventory");
    await expect(first.getByText('Step "Reserve inventory" has no activity.', { exact: true })).toBeVisible();
    await choose.press("Enter");
    await expect(page.getByTestId("fixture-requested")).toHaveText("step-activity:0");
  });
}

test("a duplicate step name is reported on its row", async ({ page }) => {
  await page.goto("/?mode=compensation-scope&theme=light");

  const name = page.getByRole("textbox", { name: "Name of step 2" });
  await name.fill("Reserve inventory");
  await expect(name).toHaveAttribute("aria-invalid", "true");
  await expect(name).toHaveAccessibleDescription('Step "Reserve inventory" is defined more than once.');
});

test("a read-only scope shows the pairing without edit controls", async ({ page }) => {
  await page.goto("/?mode=compensation-scope&view=readonly&theme=light");

  await expect(page.getByRole("listitem").first()).toHaveAccessibleName("Step 1, Reserve inventory, compensated by Release inventory");
  await expect(page.getByRole("textbox")).toHaveCount(0);
  await expect(page.getByRole("button", { name: /^(Delete|Move|Remove|Add) / })).toHaveCount(0);
});

for (const theme of ["light", "dark"]) for (const view of ["author", "readonly"]) for (const width of [390, 1200]) {
  test(`the ${view} view fits ${width}px in ${theme} with no serious accessibility violations`, async ({ page }) => {
    await page.setViewportSize({ width, height: 800 });
    await page.goto(`/?mode=compensation-scope&view=${view}&theme=${theme}`);
    await expect(page.getByRole("listitem")).toHaveCount(3);

    expect(await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth)).toBeLessThanOrEqual(1);
    expect(await seriousViolations(page)).toEqual([]);
  });
}

async function seriousViolations(page: Page) {
  // Contrast is meaningful after the existing finite entrance animation has settled.
  await page.evaluate(async () => {
    await Promise.all(document.getAnimations()
      .filter(animation => animation.playState === "running" && Number.isFinite(animation.effect?.getComputedTiming().iterations))
      .map(animation => animation.finished.catch(() => undefined)));
  });
  await page.addScriptTag({ content: axe.source });
  return page.evaluate(async () => {
    const result = await (window as Window & {
      axe: { run: (root: Document, options: object) => Promise<{ violations: Array<{ id: string; impact: string | null; help: string }> }> };
    }).axe.run(document, { resultTypes: ["violations"] });
    return result.violations
      .filter(violation => violation.impact === "critical" || violation.impact === "serious")
      .map(violation => `${violation.id}: ${violation.help}`);
  });
}
