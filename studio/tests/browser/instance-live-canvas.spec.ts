import { expect, test } from "@playwright/test";
import { openExecutionInputs, openExecutionOutputs } from "./executionDetails";

for (const theme of ["light", "dark"]) {
  test(`follows a directly opened instance and retains selection and viewport through reconnect (${theme})`, async ({ page }) => {
    await page.setViewportSize({ width: 1440, height: 1000 });
    await page.goto(`/?mode=activity-duplicate-editor&host=instance&run-canvas=unique&theme=${theme}`);
    const canvas = page.getByRole("region", { name: "Workflow run canvas", exact: true });
    const node = canvas.getByRole("button", { name: /^Notify buyer\. Node ID:/ });
    await expect(node).toHaveAccessibleName(/Run state: Running/);
    await node.click();
    await openExecutionInputs(page);
    await expect(page.getByText("Current: 1", { exact: true })).toBeVisible();
    const viewport = canvas.locator(".react-flow__viewport");
    const bounds = (await canvas.boundingBox())!;
    await page.mouse.move(bounds.x + 60, bounds.y + bounds.height - 80);
    await page.mouse.down();
    await page.mouse.move(bounds.x + 110, bounds.y + bounds.height - 120, { steps: 8 });
    await page.mouse.up();
    const transform = await viewport.getAttribute("style");
    const route = page.url();
    await page.getByRole("button", { name: "Disconnect fixture reads", exact: true }).click();
    await page.getByRole("button", { name: "Reconnect fixture reads", exact: true }).click();
    await page.getByRole("group", { name: "Run workspace actions", exact: true }).getByRole("button", { name: "Refresh execution", exact: true }).click();
    // #4903 replaced the run instance live-update controls with a single Refresh execution action.
    await expect(page.getByRole("group", { name: "Run workspace actions", exact: true }).getByRole("button", { name: "Refresh execution", exact: true })).toBeEnabled();
    await expect(node).toHaveAccessibleName(/Selected/);
    expect(await viewport.getAttribute("style")).toBe(transform);
    expect(page.url()).toBe(route);
    await page.getByRole("button", { name: "Complete fixture execution", exact: true }).click();
    await expect(node).toHaveAccessibleName(/Run state: Completed\. Selected/);
    await expect(page.getByText("Current: 1", { exact: true })).toBeVisible();
    await openExecutionOutputs(page);
    await expect(page.getByText("Completion receipt: 1", { exact: true })).toBeVisible();
    expect(await viewport.getAttribute("style")).toBe(transform);
    expect(page.url()).toBe(route);
  });

  test(`keeps an explicit repeated occurrence while a directly opened instance completes (${theme})`, async ({ page }) => {
    await page.setViewportSize({ width: 1440, height: 1000 });
    await page.goto(`/?mode=activity-duplicate-editor&host=instance&run-canvas=repeated&theme=${theme}`);
    const canvas = page.getByRole("region", { name: "Workflow run canvas", exact: true });
    const node = canvas.getByRole("button", { name: /^Notify buyer\. Node ID:/ });
    await expect(page.getByText(/Some activities ran more than once/)).toBeVisible();
    await node.click();
    await page.getByRole("button", { name: "10 recorded executions", exact: false }).click();
    await page.getByRole("list", { name: "Recorded activity executions" }).getByRole("button", { name: /^Execution 4 Running/ }).click();
    await openExecutionInputs(page);
    await expect(page.getByText("Current: 4", { exact: true })).toBeVisible();
    await page.getByRole("button", { name: "Complete fixture execution", exact: true }).click();
    await expect(node).toHaveAccessibleName(/Run state: Completed\. Selected/);
    await expect(page.getByText("Current: 4", { exact: true })).toBeVisible();
    await openExecutionOutputs(page);
    await expect(page.getByText("Completion receipt: 4", { exact: true })).toBeVisible();
    await expect(page.getByText("Current: 10", { exact: true })).toHaveCount(0);
  });
}

test("keeps the deferred event timeline from moving the diagram", async ({ page }) => {
  await page.setViewportSize({ width: 1440, height: 1000 });
  let releaseHistory!: () => void;
  const gate = new Promise<void>(resolve => { releaseHistory = resolve; });
  let pendingModules = 0;
  // Delay only the real lazy UI modules. Runtime evidence stays on the fixture's existing contract.
  await page.route("**/runs/history/RunHistory*.tsx*", async route => {
    pendingModules++;
    await gate;
    await route.continue();
  });
  try {
    await page.goto("/?mode=activity-duplicate-editor&host=instance&run-canvas=unique&theme=light");
    const canvas = page.getByRole("region", { name: "Workflow run canvas", exact: true });
    await expect(canvas).toBeVisible();
    const node = canvas.getByRole("button", { name: /^Notify buyer\. Node ID:/ });
    await node.click();
    await openExecutionInputs(page);
    await expect(page.getByText("Current: 1", { exact: true })).toBeVisible();
    const viewport = canvas.locator(".react-flow__viewport");
    const transform = await viewport.getAttribute("style");
    const bounds = await canvas.boundingBox();
    // The timeline opens on its activities, so the event history is not requested until it is asked for.
    expect(pendingModules).toBe(0);
    await page.getByRole("group", { name: "Timeline view", exact: true }).getByRole("button", { name: "Events", exact: true }).click();
    await expect.poll(() => pendingModules).toBeGreaterThan(0);
    await expect(page.getByText("Loading run history workspace…", { exact: true })).toBeVisible();
    expect(await canvas.boundingBox()).toEqual(bounds);
    releaseHistory();
    await expect(page.getByRole("region", { name: "Run timeline", exact: true })).toBeVisible();
    await expect(page.getByText("Loading run history workspace…", { exact: true })).toHaveCount(0);
    await expect(node).toHaveAccessibleName(/Selected/);
    expect(await viewport.getAttribute("style")).toBe(transform);
    expect(await canvas.boundingBox()).toEqual(bounds);
  } finally {
    releaseHistory();
  }
});
