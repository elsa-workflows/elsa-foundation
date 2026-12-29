import { expect, test } from "@playwright/test";
import { runRow } from "../acceptance/runRow";

test("deleting several runs keeps the refused one selected for a retry", async ({ page }) => {
  await page.goto("/workflow-run-deletion.html");
  await page.getByRole("checkbox", { name: "Select all loaded items" }).check();
  await expect(page.getByText("3 runs selected", { exact: true })).toBeVisible();
  const remove = page.getByRole("group", { name: "Selected runs", exact: true }).getByRole("button", { name: "Delete", exact: true });
  await remove.click();
  const confirmation = page.getByRole("dialog");
  await expect(confirmation).toContainText("quote-active");
  await expect(confirmation).toContainText("Active runs will be stopped");
  await confirmation.getByRole("button", { name: "Delete", exact: true }).click();
  await expect(page.getByRole("alert")).toContainText("1 run could not be deleted");
  await expect(runRow(page, "quote-retry").getByRole("checkbox")).toBeChecked();
  await expect(runRow(page, "quote-completed")).toHaveCount(0);
  await remove.click();
  await page.getByRole("dialog").getByRole("button", { name: "Delete", exact: true }).click();
  await expect(page.getByRole("heading", { name: "No runs yet", exact: true })).toBeVisible();
});

test("deleting a run from its menu keeps the keyboard in the list and blocks a second deletion meanwhile", async ({ page }) => {
  await page.goto("/workflow-run-deletion.html?delete=delayed");
  const actions = runRow(page, "quote-completed").getByRole("button", { name: /^Actions for / });
  await actions.click();
  const remove = page.getByRole("menuitem", { name: "Delete", exact: true });
  await expect(remove).toHaveAttribute("data-destructive", "true");
  await remove.click();
  await page.getByRole("dialog").getByRole("button", { name: "Delete", exact: true }).click();
  await actions.click();
  await expect(remove).toBeDisabled();
  await page.keyboard.press("Escape");
  await expect(runRow(page, "quote-completed")).toHaveCount(0);
  await expect(page.getByRole("status").filter({ hasText: "1 run deleted." })).toBeVisible();
  await expect(page.getByRole("tabpanel", { name: "All", exact: true })).toBeFocused();
  expect(await page.evaluate(() => (window as Window & { workflowRunDeletionRequests?: string[] }).workflowRunDeletionRequests)).toEqual(["quote-completed"]);
});
