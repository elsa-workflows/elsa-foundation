import { expect, test } from "@playwright/test";
import { openIssues } from "../workflowEditor";

test("an entry that can't be saved survives leaving the activity and is listed as an issue", async ({ page }) => {
  await page.goto("/?mode=activity-duplicate-editor&structured-inputs");
  const node = (id: string) => page.locator(`[data-id="${id}"]`).first();
  await node("write-one").click();
  await page.getByRole("button", { name: "Add entry" }).click();
  await page.getByRole("textbox", { name: "Value 1", exact: true }).fill("text/plain");
  const unsaved = page.getByText("Your changes to Headers are not saved until this is fixed.");

  await node("write-two").click();
  await expect(unsaved).toHaveCount(0);
  await (await openIssues(page)).getByText("The changes to Headers can't be saved yet.").click();
  await expect(unsaved).toBeVisible();
  await expect(page.getByRole("textbox", { name: "Value 1", exact: true })).toHaveValue("text/plain");

  await page.getByRole("textbox", { name: "Key 1", exact: true }).fill("Accept");
  await expect(unsaved).toHaveCount(0);
  await expect(await openIssues(page)).not.toContainText("Headers");
});
