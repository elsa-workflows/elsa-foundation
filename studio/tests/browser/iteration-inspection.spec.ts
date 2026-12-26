import { expect, test, type Page } from "@playwright/test";
import { expectRunDiagram, openExecutionInputs } from "./executionDetails";
import axe from "axe-core";

for (const theme of ["light", "dark"]) for (const width of [390, 1440]) {
  test(`selects exact occurrences without redundant controls (${theme}, ${width}px)`, async ({ page }) => {
    await page.setViewportSize({ width, height: 1000 });
    await page.goto(`/?mode=activity-duplicate-editor&host=instance&run-canvas=repeated&theme=${theme}`);
    const canvas = page.getByRole("region", { name: "Workflow run canvas", exact: true });
    await expectRunDiagram(page, width === 390 ? "tabs" : "docked");
    await expect(canvas).toBeVisible();
    await canvas.getByRole("button", { name: /^Notify buyer\. Node ID:/ }).click();
    const details = page.getByRole("complementary", { name: "Run details panel", exact: true });
    const chooser = details.locator(".wf-execution-choice");
    await expect(chooser).toContainText("10 recorded executions");
    await chooser.press("Enter");
    const list = details.getByRole("list", { name: "Recorded activity executions", exact: true });
    await list.getByRole("button", { name: /^Execution 1 (Completed|Running)/ }).press("Enter");
    await expect(list).toBeHidden();
    await expect(chooser).toBeFocused();
    await expect(details.getByRole("tab", { name: "Activity", exact: true })).toHaveAttribute("aria-selected", "true");
    const tabs = details.getByRole("tablist", { name: "Activity execution details", exact: true });
    const inputs = tabs.getByRole("tab", { name: "Inputs", exact: true });
    await inputs.press("Enter");
    await expect(inputs).toHaveAttribute("aria-selected", "true");
    await expect(details.getByText("Current: 1", { exact: true })).toBeVisible();
    await expect(chooser).toContainText("Execution 1 of 10");
    await tabs.getByRole("tab", { name: "Overview", exact: true }).click();
    await expect(inputs).toHaveAttribute("aria-selected", "false");
    await openExecutionInputs(details);
    await expect(page.getByText("Current: 1", { exact: true })).toBeVisible();
    await details.getByRole("button", { name: "Next activity execution", exact: true }).press("Enter");
    await openExecutionInputs(details);
    await expect(page.getByText("Current: 2", { exact: true })).toBeVisible();
    await expect(chooser).toContainText("Execution 2 of 10");
    const writeLine = canvas.getByRole("button", { name: /^Write Line\. Node ID: write-two/ });
    if (width === 390) await page.getByRole("button", { name: "Back to workflow run canvas", exact: true }).click();
    else {
      // Occurrence navigation can zoom in around the previous node.
      await canvas.getByRole("button", { name: "Fit View", exact: true }).click();
      await expect(writeLine).toBeInViewport({ ratio: 0.99 });
    }
    await writeLine.click();
    await openExecutionInputs(details);
    await expect(details.getByText("Current: 1", { exact: true })).toBeVisible();
    await expect(details.locator(".wf-execution-navigator")).toHaveCount(0);
    expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(width + 1);
    await expectAccessibleInspection(page);
    await page.screenshot({ path: test.info().outputPath("occurrence-inspection.png"), fullPage: true });
  });
}

for (const theme of ["light", "dark"]) for (const width of [390, 1440]) {
  test(`opens the rounds of a test run in the list of what ran (${theme}, ${width}px)`, async ({ page }) => {
    await page.setViewportSize({ width, height: 1000 });
    await page.goto(`/?mode=activity-duplicate-editor&run-canvas=repeated&theme=${theme}`);
    await page.getByRole("button", { name: "Test run", exact: true }).click();
    await page.getByRole("button", { name: "Start Test Run", exact: true }).click();
    const inspector = page.getByRole("complementary", { name: "Inspector", exact: true });
    const round = (number: number) => inspector.getByRole("button", { name: `Ran Write Line ${number} of 10`, exact: true });
    const values = (number: number) => inspector.getByText(`Current: ${number}`, { exact: true });
    for (const number of [1, 10]) {
      await round(number).press("Enter");
      await expect(round(number)).toHaveAttribute("aria-expanded", "true");
      await expect(values(number)).toBeInViewport();
      await expect(round(number)).toBeFocused();
    }
    await round(10).press("Enter");
    await expect(values(10)).toHaveCount(0);
    await round(10).press("Enter");
    await expect(values(10)).toBeVisible();
    expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(width + 1);
    await expectAccessibleInspection(page);
  });
}

test("keeps the occurrence chooser scrollable on a short screen", async ({ page }) => {
  await page.setViewportSize({ width: 390, height: 600 });
  await page.goto("/?mode=activity-duplicate-editor&host=instance&run-canvas=repeated");
  const canvas = page.getByRole("region", { name: "Workflow run canvas", exact: true });
  await expectRunDiagram(page, "tabs");
  await expect(canvas).toBeVisible();
  await canvas.getByRole("button", { name: /^Notify buyer\. Node ID:/ }).press("Enter");
  const chooser = page.locator(".wf-execution-choice");
  await chooser.press("Enter");
  await page.getByRole("list", { name: "Recorded activity executions", exact: true }).getByRole("button", { name: /^Execution 1 / }).press("Enter");
  await openExecutionInputs(page);
  await expect(page.getByText("Current: 1", { exact: true })).toBeVisible();
  await chooser.press("Enter");
  const popup = page.locator(".wf-execution-list-container");
  expect(await popup.evaluate(el => getComputedStyle(el).overflowY)).toMatch(/auto|scroll/);
  const last = popup.getByRole("button", { name: /^Execution 10 / });
  await last.scrollIntoViewIfNeeded();
  const [outer, row] = await Promise.all([popup.boundingBox(), last.boundingBox()]);
  expect(row!.y + row!.height).toBeLessThanOrEqual(outer!.y + outer!.height + 1);
  await last.press("Enter");
  await openExecutionInputs(page);
  await expect(page.getByText("Current: 10", { exact: true })).toBeVisible();
  await expectAccessibleInspection(page);
});

for (const mode of ["light", "dark", "high-contrast"]) test(`Running stays readable in the activity list in ${mode}`, async ({ page }) => {
  await page.setViewportSize({ width: 1440, height: 1000 });
  await page.goto(`/?mode=activity-duplicate-editor&host=instance&run-canvas=repeated&appearance=${mode}`);
  await expect(page.locator("html")).toHaveAttribute("data-theme-appearance", mode);
  const chip = page.locator('.wf-activity-timeline-chip[data-tone="accent"]').filter({ hasText: "Running" }).first();
  const contrast = await chip.evaluate(element => {
    const context = document.createElement("canvas").getContext("2d", { willReadFrequently: true })!;
    const luminance = (color: string) => {
      context.clearRect(0, 0, 1, 1);
      context.fillStyle = color;
      context.fillRect(0, 0, 1, 1);
      const [red, green, blue, alpha] = context.getImageData(0, 0, 1, 1).data;
      // An opaque chip reads the same on a plain, hovered or selected row.
      if (alpha !== 255) throw new Error(`${color} is not opaque`);
      const [r, g, b] = [red, green, blue].map(value => value / 255).map(value => value <= 0.04045 ? value / 12.92 : ((value + 0.055) / 1.055) ** 2.4);
      return r * 0.2126 + g * 0.7152 + b * 0.0722;
    };
    const style = getComputedStyle(element);
    const [dark, light] = [luminance(style.color), luminance(style.backgroundColor)].sort((left, right) => left - right);
    return (light + 0.05) / (dark + 0.05);
  });
  expect(contrast).toBeGreaterThanOrEqual(4.5);
});

async function expectAccessibleInspection(page: Page) {
  await page.addScriptTag({ content: axe.source });
  const violations = await page.evaluate(async () => {
    const result = await window.axe.run(document.querySelector(".activity-duplicate-editor")!);
    return result.violations.filter(v => v.impact === "serious" || v.impact === "critical")
      .map(({ id, nodes }) => ({ id, nodes: nodes.map(({ target, failureSummary }) => ({ target, failureSummary })) }));
  });
  expect(violations).toEqual([]);
}
