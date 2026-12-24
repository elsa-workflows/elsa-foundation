import { expect, test, type Page } from "@playwright/test";
import { expectRunDiagram, openExecutionInputs, openRunData } from "./executionDetails";
import axe from "axe-core";

for (const host of ["editor", "instance"]) for (const theme of ["light", "dark"]) for (const width of [390, 1440]) {
  test(`selects exact occurrences without redundant controls (${host}, ${theme}, ${width}px)`, async ({ page }) => {
    await page.setViewportSize({ width, height: 1000 });
    await page.goto(`/?mode=activity-duplicate-editor&host=${host}&run-canvas=repeated&theme=${theme}`);
    if (host === "editor") {
      await page.getByRole("button", { name: "Test Run", exact: true }).click();
      await page.getByRole("button", { name: "Start Test Run", exact: true }).click();
      // A phone-width inspector is a sheet over the canvas (#4695): return to the canvas to pick a node.
      if (width <= 600) await page.getByRole("button", { name: "Back to canvas", exact: true }).click();
    }
    const canvas = host === "instance" ? page.getByRole("region", { name: "Workflow run canvas", exact: true })
      : page.getByLabel("Workflow canvas", { exact: true });
    if (host === "instance") await expectRunDiagram(page, width === 390 ? "tabs" : "docked");
    await expect(canvas).toBeVisible();
    await canvas.getByRole("button", { name: /^Notify buyer\. Node ID:/ }).click();
    const details = host === "instance" ? page.getByRole("complementary", { name: "Run details panel", exact: true })
      : page.getByRole("complementary", { name: "Inspector panel", exact: true });
    if (host === "editor") await openRunData(page);
    if (host === "editor") await expect(details).toContainText("Choose a recorded execution");
    // No iteration provenance is present: repeated executions must keep execution terminology.
    const chooser = details.locator(".wf-execution-choice");
    await expect(chooser).toContainText("10 recorded executions");
    await chooser.press("Enter");
    const list = details.getByRole("list", { name: "Recorded activity executions", exact: true });
    await list.getByRole("button", { name: /^Execution 1 (Completed|Running)/ }).press("Enter");
    await expect(list).toBeHidden();
    await expect(chooser).toBeFocused();
    if (host === "instance") {
      await expect(details.getByRole("tab", { name: "Activity", exact: true })).toHaveAttribute("aria-selected", "true");
    }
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
    await expect(details.getByText(/Iteration \d/)).toHaveCount(0);
    const writeLine = canvas.getByRole("button", { name: /^Write Line\. Node ID: write-two/ });
    if (width === 390) await page.getByRole("button", { name: host === "instance" ? "Back to workflow run canvas" : "Back to canvas", exact: true }).click();
    else if (host === "instance") {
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

for (const host of ["editor", "instance"]) test(`keeps the occurrence chooser scrollable on a short ${host} screen`, async ({ page }) => {
  await page.setViewportSize({ width: 390, height: 600 });
  await page.goto(`/?mode=activity-duplicate-editor&host=${host}&run-canvas=repeated&iteration-provenance=1`);
  if (host === "editor") {
    await page.getByRole("button", { name: "Test Run", exact: true }).click();
    await page.getByRole("button", { name: "Start Test Run", exact: true }).click();
    await openRunData(page);
  }
  if (host === "editor") await page.getByRole("button", { name: "Collapse inspector panel", exact: true }).click();
  const canvas = host === "instance" ? page.getByRole("region", { name: "Workflow run canvas", exact: true }) : page.getByLabel("Workflow canvas", { exact: true });
  if (host === "instance") await expectRunDiagram(page, "tabs");
  await expect(canvas).toBeVisible();
  await canvas.getByRole("button", { name: /^Notify buyer\. Node ID:/ }).press("Enter");
  const chooser = page.locator(".wf-execution-choice");
  await chooser.press("Enter");
  await page.getByRole("list", { name: "Recorded activity executions", exact: true }).getByRole("button", { name: /^Iteration 1 / }).press("Enter");
  await openExecutionInputs(page);
  await expect(page.getByText("Current: 1", { exact: true })).toBeVisible();
  await chooser.press("Enter");
  const popup = page.locator(".wf-execution-list-container");
  expect(await popup.evaluate(el => getComputedStyle(el).overflowY)).toMatch(/auto|scroll/);
  const last = popup.getByRole("button", { name: /^Iteration 10 / });
  await last.scrollIntoViewIfNeeded();
  const [outer, row] = await Promise.all([popup.boundingBox(), last.boundingBox()]);
  expect(row!.y + row!.height).toBeLessThanOrEqual(outer!.y + outer!.height + 1);
  await last.press("Enter");
  await openExecutionInputs(page);
  await expect(page.getByText("Current: 10", { exact: true })).toBeVisible();
  await expectAccessibleInspection(page);
});

for (const mode of ["light", "dark", "dim"]) test(`Running stays readable in the activity list across color schemes (${mode})`, async ({ page }) => {
  await page.setViewportSize({ width: 1440, height: 1000 });
  const contrasts: Record<string, number> = {};
  for (const scheme of ["classic", "meridian", "drift", "schematic", "atelier", "elsa-cloud", "signal", "dusk"]) {
    await page.goto(`/?mode=activity-duplicate-editor&host=instance&run-canvas=repeated&palette-theme=${scheme}&appearance=${mode}`);
    await expect(page.locator("html")).toHaveAttribute("data-theme", scheme);
    await expect(page.locator("html")).toHaveAttribute("data-theme-appearance", mode);
    const chip = page.locator('.wf-activity-timeline-chip[data-tone="accent"]').filter({ hasText: "Running" }).first();
    contrasts[scheme] = await chip.evaluate(element => {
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
  }
  expect(Object.entries(contrasts).filter(([, contrast]) => contrast < 4.5)).toEqual([]);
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
