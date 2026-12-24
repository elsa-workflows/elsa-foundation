import { expect, test } from "@playwright/test";
import { openExecutionInputs, openExecutionOutputs, openRunData } from "./executionDetails";
import axe from "axe-core";

for (const host of ["editor", "instance"]) for (const theme of ["light", "dark"]) for (const width of [320, 390, 1440]) {
  test(`groups run controls without overflow (${host}, ${theme}, ${width}px)`, async ({ page }) => {
    await page.setViewportSize({ width, height: 1100 });
    await page.goto(`/?mode=activity-duplicate-editor&host=${host}&run-canvas=unique&execution-motion=causal&toolbar-long-name&theme=${theme}`);
    if (host === "editor") {
      await page.getByRole("button", { name: "Test Run", exact: true }).click();
      await page.getByRole("button", { name: "Start Test Run", exact: true }).click();
      await expect(page.locator(".wf-editor-toolbar .wf-attached-test-run")).toHaveCount(0);
    }
    const actions = host === "instance" ? page.getByRole("group", { name: "Run workspace actions", exact: true })
      : page.getByRole("group", { name: "Execution controls", exact: true });
    const canvas = host === "instance" ? page.getByRole("region", { name: "Workflow run canvas", exact: true }) : page.getByLabel("Workflow canvas", { exact: true });
    // A phone-width inspector is a sheet over the canvas (#4695): visit the canvas, then reopen the Runtime sheet.
    const phoneSheet = host === "editor" && width <= 600;
    if (phoneSheet) await page.getByRole("button", { name: "Back to canvas", exact: true }).click();
    await expect(canvas.getByRole("button", { name: /^Notify buyer\. Node ID:/ })).toHaveAccessibleName(/Run state: Completed/);
    if (phoneSheet) await page.getByRole("button", { name: "Expand inspector panel", exact: true }).click();
    const refresh = actions.getByRole("button", { name: "Refresh execution", exact: true });
    if (host === "editor") {
      const toggle = actions.getByRole("button", { name: "Pause live updates", exact: true });
      await expect(toggle).toBeEnabled();
      await toggle.press("Enter");
      const resume = actions.getByRole("button", { name: "Resume live updates", exact: true });
      await expect(resume).toBeFocused();
      await expect(actions.getByText(/^Live updates paused/)).toBeVisible();
      await refresh.press("Enter");
      await expect(resume).toHaveAttribute("aria-pressed", "false");
      await resume.press("Enter");
      await expect(toggle).toBeFocused();
    } else {
      // #4903 replaced the run instance pause/resume controls with a single Refresh execution action.
      await expect(actions.getByRole("button", { name: "Pause live updates", exact: true })).toHaveCount(0);
      await refresh.press("Enter");
      await expect(refresh).toBeEnabled();
    }
    if (host === "instance") await expect(actions.getByRole("button", { name: "Open definition", exact: true })).toBeVisible();
    else {
      await expect(page.getByRole("region", { name: "Test run summary", exact: true }).getByRole("button", { name: "Open run", exact: true })).toBeVisible();
      await expect(actions.getByRole("button", { name: "Return to editing", exact: true })).toBeVisible();
    }
    const bounds = await actions.boundingBox();
    expect(bounds!.x).toBeGreaterThanOrEqual(0);
    expect(bounds!.x + bounds!.width).toBeLessThanOrEqual(width + 1);
    expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(width + 1);
    await page.screenshot({ path: test.info().outputPath("run-toolbar.png"), fullPage: true });
    await page.addScriptTag({ content: axe.source });
    const violations = await page.evaluate(async () => {
      const result = await (window as unknown as { axe: { run(root: Element): Promise<{ violations: { id: string; impact: string }[] }> } }).axe.run(document.querySelector(".activity-duplicate-editor")!);
      return result.violations.filter(value => value.impact === "critical" || value.impact === "serious").map(value => value.id);
    });
    expect(violations).toEqual([]);
  });
}

test("opens secondary run actions with the keyboard and restores focus on Escape", async ({ page }) => {
  await page.goto("/?mode=activity-duplicate-editor&host=instance&run-canvas=unique&toolbar-explain");
  const more = page.getByRole("button", { name: "More run actions", exact: true });
  await more.press("ArrowDown");
  await expect(page.getByRole("menuitem", { name: "Explain", exact: true })).toBeFocused();
  await page.keyboard.press("Escape");
  await expect(more).toBeFocused();
  await expect(page.getByRole("menu", { name: "More run actions", exact: true })).toBeHidden();
});

for (const theme of ["light", "dark"]) test(`retains expanded evidence through Runtime pause, refresh and completion (${theme})`, async ({ page }) => {
  await page.setViewportSize({ width: 1440, height: 1000 });
  await page.goto(`/?mode=activity-duplicate-editor&run-canvas=repeated&execution-motion=causal&theme=${theme}`);
  await page.getByRole("button", { name: "Test Run", exact: true }).click();
  await page.getByRole("button", { name: "Start Test Run", exact: true }).click();
  await openRunData(page);
  await page.getByLabel("Workflow canvas", { exact: true }).getByRole("button", { name: /^Notify buyer\. Node ID:/ }).click();
  await page.locator(".wf-execution-choice").click();
  await page.getByRole("list", { name: "Recorded activity executions", exact: true }).getByRole("button", { name: /^Execution 4 (Running|Completed)/ }).click();
  await openExecutionInputs(page);
  await expect(page.getByText("Current: 4", { exact: true })).toBeVisible();
  await page.getByRole("tablist", { name: "Activity execution details", exact: true }).getByRole("tab", { name: "Overview", exact: true }).click();
  const details = page.locator(".wf-activity-execution-details");
  await details.locator("summary").click();
  const original = await details.elementHandle();
  await page.getByRole("tab", { name: "Runtime", exact: true }).click();
  expect(await original!.evaluate(element => element.isConnected)).toBe(true);
  await page.getByRole("button", { name: "Pause live updates", exact: true }).click();
  await page.getByRole("button", { name: "Complete fixture execution", exact: true }).click();
  await page.getByRole("button", { name: "Refresh execution", exact: true }).click();
  const runtime = page.getByRole("region", { name: "Test run summary", exact: true });
  await expect(runtime.locator(".studio-status-chip")).toHaveText("Completed");
  await expect(runtime.getByText(/^Live updates paused/)).not.toContainText("The workflow keeps running");
  await expect(runtime.getByRole("button", { name: "Resume live updates", exact: true })).toBeEnabled();
  await page.getByRole("tab", { name: "Inspector", exact: true }).click();
  expect(await original!.evaluate(element => element.isConnected)).toBe(true);
  await expect(details).toHaveAttribute("open", "");
  await openExecutionInputs(page);
  await expect(page.getByText("Current: 4", { exact: true })).toBeVisible();
  await openExecutionOutputs(page);
  await expect(page.getByText("Completion receipt: 4", { exact: true })).toBeVisible();
});

test.describe("touch targets", () => {
  test.use({ hasTouch: true });
  for (const theme of ["light", "dark"]) test(`keeps previous Test Run controls reachable on a narrow touch screen (${theme})`, async ({ page }) => {
    await page.setViewportSize({ width: 320, height: 900 });
    await page.goto(`/?mode=activity-duplicate-editor&run-canvas=unique&theme=${theme}`);
    await page.getByRole("button", { name: "Test Run", exact: true }).click();
    await page.getByRole("button", { name: "Start Test Run", exact: true }).click();
    await expect(page.getByRole("region", { name: "Test run summary", exact: true })).toBeVisible();
    await expect.poll(() => page.evaluate(() => Object.keys(sessionStorage).some(key => key.startsWith("elsa.editor.test-run:")))).toBe(true);
    await page.reload();
    await page.getByRole("button", { name: "Expand inspector panel", exact: true }).click();
    await page.getByRole("tab", { name: "Runtime", exact: true }).click();
    const previous = page.getByRole("group", { name: "Previous Test Run", exact: true });
    await expect(previous).toBeVisible();
    const labels = ["Restore Test Run", "Open run", "Dismiss"];
    const boxes = await Promise.all(labels.map(async name => {
      const button = previous.getByRole("button", { name, exact: true });
      await expect(button).toBeEnabled();
      await button.scrollIntoViewIfNeeded();
      return { name, box: (await button.boundingBox())! };
    }));
    await test.info().attach("restoration-targets", { body: JSON.stringify(boxes), contentType: "application/json" });
    await page.screenshot({ path: test.info().outputPath("restoration-controls.png"), fullPage: true });
    for (const { box } of boxes) {
      expect(box.width).toBeGreaterThanOrEqual(44);
      expect(box.height).toBeGreaterThanOrEqual(44);
      expect(box.x).toBeGreaterThanOrEqual(0);
      expect(box.x + box.width).toBeLessThanOrEqual(321);
    }
    expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(321);
    const restore = previous.getByRole("button", { name: "Restore Test Run", exact: true });
    await restore.focus();
    await page.keyboard.press("Tab");
    await expect(previous.getByRole("button", { name: "Open run", exact: true })).toBeFocused();
    await page.keyboard.press("Tab");
    const dismiss = previous.getByRole("button", { name: "Dismiss", exact: true });
    await expect(dismiss).toBeFocused();
    await dismiss.press("Enter");
    await expect(previous).toBeHidden();
  });
  test("keeps compact run tools easy to tap", async ({ page }) => {
    await page.setViewportSize({ width: 390, height: 900 });
    await page.goto("/?mode=activity-duplicate-editor&host=instance&run-canvas=unique&toolbar-explain");
    const actions = page.getByRole("group", { name: "Run workspace actions", exact: true });
    for (const label of ["Playback", "Open definition", "Refresh execution", "More run actions"]) {
      const button = actions.getByRole("button", { name: label, exact: true });
      await expect(button).toBeEnabled();
      const box = (await button.boundingBox())!;
      expect(box.width).toBeGreaterThanOrEqual(44);
      expect(box.height).toBeGreaterThanOrEqual(44);
    }
  });
});

test("keeps configuration input focus when editing makes the attached run stale", async ({ page }) => {
  await page.setViewportSize({ width: 1440, height: 1000 });
  await page.goto("/?mode=activity-duplicate-editor&run-canvas=unique");
  await page.getByRole("button", { name: "Test Run", exact: true }).click();
  await page.getByRole("button", { name: "Start Test Run", exact: true }).click();
  await page.getByLabel("Workflow canvas", { exact: true }).getByRole("button", { name: /^Notify buyer\. Node ID:/ }).click();
  await page.getByRole("tab", { name: "Configuration", exact: true }).click();
  await page.getByRole("tab", { name: "Details", exact: true }).click();
  const field = page.locator('.wf-inspector input[type="text"]:visible:enabled').first();
  const original = await field.elementHandle();
  await field.fill("Edited activity");
  expect(await original!.evaluate(element => element.isConnected)).toBe(true);
  await expect(field).toBeFocused();
  await expect(field).toHaveValue("Edited activity");
});

test("binds the Explain menu to the occurrence shown in execution details", async ({ page }) => {
  await page.setViewportSize({ width: 1440, height: 1000 });
  await page.goto("/?mode=activity-duplicate-editor&host=instance&run-canvas=repeated&toolbar-explain");
  await page.getByRole("region", { name: "Workflow run canvas", exact: true }).getByRole("button", { name: /^Notify buyer\. Node ID:/ }).click();
  const panel = page.getByLabel("Run details panel", { exact: true });
  const chooser = panel.locator(".wf-execution-choice");
  await chooser.press("Enter");
  await panel.getByRole("list", { name: "Recorded activity executions", exact: true }).getByRole("button", { name: /^Execution 1 (Completed|Running)/ }).press("Enter");
  const technical = panel.locator(".wf-activity-execution-details");
  await technical.locator("summary").press("Enter");
  const selectedExecutionId = technical.locator(".wf-activity-meta-item")
    .filter({ has: page.locator("dt").filter({ hasText: /^Activity Execution ID$/ }) }).locator("dd code");
  await expect(selectedExecutionId).toBeVisible();
  await expect(selectedExecutionId).toHaveText("activity-exec-write-one-1");
  await expect(selectedExecutionId).not.toHaveText("activity-exec-write-one-4");
  // The old probe predicates cannot establish readiness on the current, intentionally redesigned UI.
  await expect(page.locator(".wf-toolbar").getByRole("button", { name: "Explain", exact: true })).toHaveCount(0);
  await test.info().attach("legacy-explain-readiness-control", {
    body: JSON.stringify({ directExplainButtons: await page.locator(".wf-toolbar").getByRole("button", { name: "Explain", exact: true }).count(), legacySelectionMarkers: await page.locator(".wf-toolbar [data-run-selection]").count() }),
    contentType: "application/json"
  });
  await chooser.press("Enter");
  await panel.getByRole("list", { name: "Recorded activity executions", exact: true }).getByRole("button", { name: /^Execution 4 (Completed|Running)/ }).press("Enter");
  if (await technical.getAttribute("open") === null) await technical.locator("summary").press("Enter");
  await expect(selectedExecutionId).toBeVisible();
  await expect(selectedExecutionId).toHaveText("activity-exec-write-one-4");
  await page.getByRole("button", { name: "More run actions", exact: true }).press("Enter");
  await expect(page.getByRole("menu", { name: "More run actions", exact: true }).getByRole("menuitem", { name: "Explain", exact: true })).toBeFocused();
  await expect(selectedExecutionId).toHaveText("activity-exec-write-one-4");
  await page.screenshot({ path: test.info().outputPath("exact-occurrence-explain-menu.png"), fullPage: true });
});
