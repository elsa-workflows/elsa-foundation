import { expect, test, type Page } from "@playwright/test";
import { mockGraphAuthoring } from "./graphAuthoringMocks";

test.setTimeout(60_000);

async function openFlowchartWithOneStep(page: Page) {
  await mockGraphAuthoring(page);
  await page.setViewportSize({ width: 1440, height: 900 });
  await page.goto("/?mode=activity-definition-graph-authoring&graph=flowchart");
  await page.getByRole("button", { name: "Add activity" }).click();
  await page.getByRole("option", { name: /Write line/ }).click();
  await expect(page.locator("[data-graph-node-id]")).toHaveCount(1);
}

test("keeps the docked designer", async ({ page }) => {
  await openFlowchartWithOneStep(page);

  await expect(page.getByRole("separator", { name: "Resize activities panel" })).toBeVisible();
});

test("hides the minimap while a one-step graph fits the canvas", async ({ page }) => {
  await openFlowchartWithOneStep(page);
  const canvas = page.locator(".react-flow");
  await expect(canvas).toBeVisible();
  await expect(canvas.locator(".react-flow__node")).toHaveCount(1);
  await expect.poll(() => canvas.evaluate(element => {
    const node = element.querySelector<HTMLElement>(".react-flow__node");
    return !!node && node.offsetWidth > 0 && node.offsetHeight > 0
      && node.offsetWidth < element.clientWidth && node.offsetHeight < element.clientHeight;
  }), { message: "the node fits in the canvas at its natural size" }).toBe(true);
  await expect(canvas.locator(".react-flow__minimap")).toHaveCount(0);
});

test("keeps the block toolbar on one row until a block is selected", async ({ page }) => {
  await openFlowchartWithOneStep(page);
  // Clear the selection that placing the step made: the guard is about the toolbar with nothing selected.
  await page.locator(".react-flow__pane").click({ position: { x: 10, y: 10 } });
  const toolbar = page.getByRole("group", { name: "Named block commands", exact: true });
  await expect(toolbar).toBeVisible();
  await toolbar.getByRole("button", { name: "Blocks", exact: true }).click();
  // Promote acts on one named block, so it only joins the menu when a block is selected.
  await expect(page.getByRole("menuitem", { name: "Promote to reusable activity…", exact: true })).toHaveCount(0);
  // The compact trigger keeps the toolbar to one row and preserves the docked canvas space.
  const rows = await toolbar.evaluate(element =>
    new Set([...element.querySelectorAll<HTMLElement>("button")].filter(button => button.offsetWidth > 0)
      .map(button => Math.round(button.getBoundingClientRect().top))).size);
  expect(rows, "the block toolbar fits on one row").toBe(1);
});

test("shows the minimap once the graph outgrows the canvas", async ({ page }) => {
  await openFlowchartWithOneStep(page);
  await addWriteLinesFromPalette(page, 14);
  await expect(page.locator("[data-graph-node-id]")).toHaveCount(15);
  await expect.poll(async () => page.locator(".react-flow__minimap").count()).toBe(1);
});

async function addWriteLinesFromPalette(page: Page, count: number) {
  const writeLine = page.getByRole("treeitem", { name: /Write line/ });
  if (await writeLine.count() === 0) {
    await page.getByRole("treeitem", { name: /Primitives/i }).click();
  }
  for (let index = 0; index < count; index += 1) {
    await writeLine.click();
  }
}
