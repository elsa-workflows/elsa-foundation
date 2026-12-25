import { expect, type Locator, type Page } from "@playwright/test";

/** Wait for the actual inspector surface before deciding which nested data tab to open. */
async function openExecutionData(scope: Page | Locator) {
  // The workflow editor folds the values of an activity away until they are asked for.
  const values = scope.getByRole("button", { name: /^Values of / });
  const historyViews = scope.getByRole("tablist", { name: "Activity execution views", exact: true });
  const details = scope.getByRole("tablist", { name: "Activity execution details", exact: true });
  await expect(values.or(historyViews).or(details).first()).toBeVisible();
  if (await values.isVisible() && await values.getAttribute("aria-expanded") !== "true") await values.click();
  await expect(historyViews.or(details).first()).toBeVisible();
  if (await historyViews.isVisible()) await historyViews.getByRole("tab", { name: "Data", exact: true }).click();
  await expect(details).toBeVisible();
  return details;
}

/** Activity input data lives in the Inputs tab of the activity execution details (#4903). */
export async function openExecutionInputs(scope: Page | Locator) {
  await (await openExecutionData(scope)).getByRole("tab", { name: "Inputs", exact: true }).click();
}

/** Opens what the test run recorded for the activity that is selected in the workflow editor. */
export async function openActivityValues(page: Page) {
  const values = page.getByRole("button", { name: /^Values of / });
  if (await values.getAttribute("aria-expanded") !== "true") await values.click();
}

/** Activity output evidence lives in the Outputs tab of the activity execution details (#4903). */
export async function openExecutionOutputs(scope: Page | Locator) {
  await (await openExecutionData(scope)).getByRole("tab", { name: "Outputs", exact: true }).click();
}

/** Instances show the active Diagram tab on phones and keep the live canvas beside the timeline on desktop. */
export async function expectRunDiagram(page: Page, layout: "tabs" | "docked") {
  const views = page.getByRole("tablist", { name: "Run workspace views", exact: true });
  const canvas = page.getByRole("region", { name: "Workflow run canvas", exact: true });
  await expect(canvas).toBeVisible();
  await expect(canvas).not.toHaveAttribute("aria-hidden", "true");
  await expect(canvas).not.toHaveAttribute("inert");
  if (layout === "tabs") {
    await expect(views.getByRole("tab", { name: "Diagram", exact: true })).toHaveAttribute("aria-selected", "true");
  } else {
    await expect(page.getByRole("separator", { name: "Resize timeline panel", exact: true })).toBeVisible();
    await expect(views).toHaveCount(0);
  }
}

/** The run timeline opens on its activities. Its events are a second view, and on narrower workbenches the timeline is a tab. */
export async function openRunEvents(page: Page) {
  const tab = page.getByRole("tablist", { name: "Run workspace views", exact: true }).getByRole("tab", { name: "Timeline", exact: true });
  const events = page.getByRole("group", { name: "Timeline view", exact: true }).getByRole("button", { name: "Events", exact: true });
  await expect(async () => {
    if (await tab.isVisible()) await tab.click({ timeout: 1000 });
    await events.click({ timeout: 1000 });
  }).toPass({ timeout: 15_000 });
  const timeline = page.getByRole("region", { name: "Run timeline", exact: true });
  await expect(timeline).toBeVisible();
  return timeline;
}
