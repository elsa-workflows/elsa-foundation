import { expect, test } from "@playwright/test";
import { closeSidePanels, editorViews, inspectorCloser, saveStatus, setAutosave } from "../workflowEditor";
import { addDeclaration } from "../workflowData";

for (const width of [390, 768, 1280]) test(`canvas, activity list and inspector are all in reach (${width}px)`, async ({ page }) => {
  await page.setViewportSize({ width, height: 900 });
  await page.goto("/?mode=activity-duplicate-editor&run-canvas=unique");
  const node = page.getByLabel("Workflow canvas", { exact: true }).getByRole("button", { name: /^Notify buyer\. Node ID:/ });
  const inspector = page.getByRole("complementary", { name: "Inspector", exact: true });
  const activities = page.getByRole("searchbox", { name: "Search activity palette", exact: true });
  await expect(node).toBeInViewport();
  await closeSidePanels(page);

  const openActivities = page.getByRole("button", { name: "Activities", exact: true }).or(page.getByRole("button", { name: "Expand activities panel", exact: true }));
  await openActivities.click();
  await expect(activities).toBeInViewport();
  await closeSidePanels(page);
  await expect(activities).toBeHidden();

  await page.getByRole("button", { name: "Test run", exact: true }).click();
  await expect(inspector.getByRole("tab", { name: "Test run", exact: true })).toHaveAttribute("aria-selected", "true");
  // Only the open tab shows its content.
  await expect(inspector.getByRole("tabpanel").filter({ visible: true })).toHaveCount(1);
  // The canvas became smaller and still shows the activity.
  await expect(node).toBeInViewport();
  expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true);
  await inspectorCloser(page).click();
  await expect(inspector.getByRole("tab", { name: "Test run", exact: true })).toBeHidden();
});

test("a block can be created on a phone, and closing the dialog leads back to the button", async ({ page }) => {
  await page.setViewportSize({ width: 390, height: 844 });
  await page.goto("/?mode=activity-duplicate-editor&composition=sequence");
  const blocks = page.getByRole("button", { name: "Blocks", exact: true });
  // Not covered by the button of the sequence canvas in the same corner.
  await page.getByRole("button", { name: "Preview activities", exact: true }).click({ timeout: 5_000 });
  await blocks.click();
  await page.getByRole("menuitem", { name: "Create Sequence block", exact: true }).press("Enter");
  const dialog = page.getByRole("dialog", { name: "Create Sequence block", exact: true });
  await dialog.getByRole("textbox", { name: "Name", exact: true }).press("Escape");
  await expect(dialog).toHaveCount(0);
  await expect(blocks).toBeFocused();
});

test("the delete key on another tab leaves the activity selected on the canvas alone", async ({ page }) => {
  await page.setViewportSize({ width: 1280, height: 900 });
  await page.goto("/?mode=activity-duplicate-editor&run-canvas=unique");
  const node = page.getByLabel("Workflow canvas", { exact: true }).getByRole("button", { name: /^Notify buyer\. Node ID:/ });
  await node.click();
  await expect(node).toHaveClass(/selected/);
  await editorViews(page).getByRole("tab", { name: "Versions", exact: true }).click();
  await page.keyboard.press("Delete");
  await editorViews(page).getByRole("tab", { name: "Designer", exact: true }).click();
  await expect(node).toBeVisible();
  await page.keyboard.press("Escape");
  await node.click();
  await page.keyboard.press("Delete");
  await expect(node).toHaveCount(0);
});

for (const width of [741, 768, 1280]) test(`the header buttons stay in place while something is unsaved (${width}px)`, async ({ page }) => {
  await page.setViewportSize({ width, height: 900 });
  await page.goto("/?mode=activity-duplicate-editor&run-canvas=unique");
  const publish = page.getByRole("button", { name: "Publish", exact: true });
  const views = editorViews(page);
  await setAutosave(page, false);
  const before = [await publish.boundingBox(), await views.boundingBox()];
  await views.getByRole("tab", { name: "Variables", exact: true }).click();
  await addDeclaration(page, "variable", "Customer");
  await expect(saveStatus(page)).toHaveAttribute("data-state", "unsaved");
  expect([await publish.boundingBox(), await views.boundingBox()]).toEqual(before);
});
