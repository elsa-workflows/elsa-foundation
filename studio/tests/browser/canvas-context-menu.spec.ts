import axe from "axe-core";
import { expect, test, type Page } from "@playwright/test";
import { actionMessage } from "../workflowEditor";

const canvas = (page: Page) => page.getByLabel("Workflow canvas", { exact: true });
const activity = (page: Page, name: string) => canvas(page).getByRole("button", { name: new RegExp(`^${name.replace(/[()]/g, "\\$&")}\\. Node ID:`) });
const picker = (page: Page) => page.getByRole("searchbox", { name: "Search activities", exact: true });
const item = (page: Page, name: string) => page.getByRole("menuitem", { name, exact: true });

async function open(page: Page, query = "run-canvas=unique") {
  await page.setViewportSize({ width: 1440, height: 900 });
  await page.goto(`/?mode=activity-duplicate-editor&${query}`);
}

test("a right-click on an activity offers what can be done with it, and undo takes it back", async ({ page }) => {
  await open(page);
  const node = activity(page, "Notify buyer");
  await node.click({ button: "right" });
  const menu = page.getByRole("menu", { name: "Activity actions", exact: true });
  await expect(menu.getByRole("menuitem").first()).toBeFocused();
  await page.addScriptTag({ content: axe.source });
  expect(await page.evaluate(async () => (await (window as unknown as { axe: typeof axe }).axe.run('[role="menu"]')).violations.map(violation => violation.id))).toEqual([]);

  await item(page, "Copy").click();
  await expect(menu).toHaveCount(0);
  await node.click({ button: "right" });
  await item(page, "Paste").click();
  await expect(actionMessage(page)).toHaveText("Pasted 1 activity.");
  await expect(activity(page, "Notify buyer (copy)")).toHaveClass(/\bselected\b/);

  await activity(page, "Notify buyer (copy)").click({ button: "right" });
  await item(page, "Delete").click();
  await expect(activity(page, "Notify buyer (copy)")).toHaveCount(0);
  await page.getByRole("button", { name: "Undo", exact: true }).click();
  await expect(activity(page, "Notify buyer (copy)")).toBeVisible();
});

test("the menu opens with the keyboard and Escape leads back to the activity", async ({ page }) => {
  await open(page);
  const node = activity(page, "Notify buyer");
  await node.focus();
  await page.keyboard.press("Shift+F10");
  const menu = page.getByRole("menu", { name: "Activity actions", exact: true });
  await expect(menu).toBeVisible();
  await page.keyboard.press("End");
  await expect(item(page, "Delete")).toBeFocused();
  await page.keyboard.press("Escape");
  await expect(menu).toHaveCount(0);
  await expect(node).toBeFocused();
});

test("a right-click on the canvas adds an activity, and offers no paste before a copy", async ({ page }) => {
  await open(page);
  await expect(activity(page, "Notify buyer")).toBeVisible();
  const box = (await canvas(page).boundingBox())!;
  const empty = { position: { x: box.width - 60, y: box.height - 60 }, button: "right" as const };
  await canvas(page).click(empty);
  await expect(item(page, "Paste")).toBeDisabled();
  await item(page, "Add activity…").click();
  await expect(picker(page)).toBeFocused();
  await page.keyboard.press("Escape");
  await expect(canvas(page)).toBeFocused();
  await canvas(page).click(empty);
  await item(page, "Add activity…").click();
  await expect(picker(page)).toBeFocused();
  await page.keyboard.press("Enter");
  await expect(picker(page)).toHaveCount(0);
  await expect(canvas(page).locator(":focus")).toHaveAccessibleName(/Node ID:/);
});

test("copies go where the user clicked, selected and on top", async ({ page }) => {
  await open(page);
  const original = activity(page, "Notify buyer");
  await original.click({ button: "right" });
  await item(page, "Copy").click();
  const box = (await canvas(page).boundingBox())!, at = { x: box.width - 330, y: box.height - 160 };
  await canvas(page).click({ position: at, button: "right" });
  await item(page, "Paste").click();
  const pasted = activity(page, "Notify buyer (copy)");
  await expect(pasted).toHaveClass(/\bselected\b/);
  const placed = (await pasted.boundingBox())!;
  expect(Math.abs(placed.x - box.x - at.x)).toBeLessThan(3);
  expect(Math.abs(placed.y - box.y - at.y)).toBeLessThan(3);

  await original.click();
  await page.keyboard.press("Control+d");
  const duplicate = activity(page, "Notify buyer (copy 2)");
  await expect(duplicate).toHaveClass(/\bselected\b/);
  await expect(page.locator(".react-flow__node.selected")).toHaveCount(1);
  await page.keyboard.press("Control+v");
  const again = activity(page, "Notify buyer (copy 3)");
  await expect(again).toHaveClass(/\bselected\b/);
  expect((await again.boundingBox())!.x).toBeGreaterThan((await duplicate.boundingBox())!.x);
  await duplicate.click({ position: { x: 5, y: 5 } });
  const over = (await duplicate.boundingBox())!;
  expect(await duplicate.evaluate((node, point) => node.contains(document.elementFromPoint(point.x, point.y)), { x: over.x + 8, y: over.y + 8 })).toBe(true);
});

test("an activity with several outcomes asks after which one the next activity comes", async ({ page }) => {
  await open(page, "host=workflow&composition=flowchart&collection-slots=switch-conditions");
  await page.locator(".wf-node-slot-list").getByRole("button", { name: "Add case", exact: true }).click();
  const node = canvas(page).getByRole("button", { name: /Switch.*Node ID:/ }).first();
  await node.click({ button: "right" });
  await item(page, "Add next activity…").click();
  const outcomes = page.getByRole("menu", { name: "Add next activity after", exact: true });
  await expect(outcomes.getByRole("menuitem").first()).toBeFocused();
  await item(page, "Default").click();
  await expect(picker(page)).toBeFocused();
  await page.keyboard.press("Enter");
  await expect(page.locator(".react-flow__edge")).toHaveCount(1);
  await expect(page.locator(".react-flow__edge")).toHaveAccessibleName(/Default/);
});

test("an undo below the open menu waits, so Delete can't hit another activity", async ({ page }) => {
  await open(page);
  await activity(page, "Notify buyer").click({ button: "right" });
  await item(page, "Duplicate").click();
  await activity(page, "Notify buyer (copy)").click({ button: "right" });
  await page.keyboard.press("Control+z");
  await item(page, "Delete").click();
  await expect(activity(page, "Notify buyer (copy)")).toHaveCount(0);
  await expect(activity(page, "Notify buyer")).toBeVisible();
});

test("the menu is there for a box selection, for the focused canvas and while the activity picker is open", async ({ page }) => {
  await open(page);
  const first = activity(page, "Notify buyer"), second = activity(page, "Write Line");
  await first.click({ button: "right" });
  await item(page, "Add next activity…").click();
  await expect(picker(page)).toBeFocused();
  await second.click({ button: "right" });
  await expect(page.getByRole("menuitem").first()).toBeFocused();
  await page.waitForTimeout(100);
  await page.keyboard.press("Escape");
  await expect(page.getByRole("menu")).toHaveCount(0);

  const from = (await first.boundingBox())!, to = (await second.boundingBox())!;
  await page.keyboard.down("Shift");
  await page.mouse.move(from.x - 15, from.y - 15);
  await page.mouse.down();
  await page.mouse.move(to.x + to.width + 15, to.y + to.height + 15, { steps: 5 });
  await page.mouse.up();
  await page.keyboard.up("Shift");
  await page.mouse.click(from.x + 40, from.y + 20, { button: "right" });
  await expect(page.getByRole("menu", { name: "Actions for 2 activities", exact: true })).toBeVisible();
  await page.keyboard.press("Escape");

  await canvas(page).focus();
  await page.keyboard.press("Shift+F10");
  await expect(page.getByRole("menu", { name: "Canvas actions", exact: true })).toBeVisible();
});

test("a step of a sequence has the same menu, and paste puts the copy after it", async ({ page }) => {
  await open(page, "composition=sequence");
  const steps = page.getByRole("list", { name: "Sequence steps", exact: true }).locator(".wf-sequence-title");
  await steps.first().click({ button: "right" });
  await item(page, "Copy").click();
  await steps.first().click({ button: "right" });
  await item(page, "Paste").click();
  await expect(steps).toHaveText(["Notify buyer", "Notify buyer (copy)", "For Each", "Write Line"]);

  await steps.first().click({ button: "right" });
  await expect(item(page, "Move up")).toBeDisabled();
  await item(page, "Move down").click();
  await expect(steps).toHaveText(["Notify buyer (copy)", "Notify buyer", "For Each", "Write Line"]);

  await steps.first().click();
  await steps.nth(1).click({ modifiers: ["Shift"] });
  await page.keyboard.press("Delete");
  await expect(steps).toHaveText(["For Each", "Write Line"]);
});
