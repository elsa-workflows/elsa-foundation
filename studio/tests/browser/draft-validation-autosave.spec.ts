import { expect, test } from "@playwright/test";
import { expectNoIssues, issueList, issuesToggle, openIssues } from "../workflowEditor";

async function reads(page: import("@playwright/test").Page) {
  return page.evaluate(() => (window as Window & { staleValidationReads?: boolean[] }).staleValidationReads ?? []);
}

for (const theme of ["light", "dark"]) {
  for (const save of ["normal", "slow-save"]) {
    test(`deleted Send Invoice diagnostics clear after ${save} autosave (${theme})`, async ({ page }) => {
      await page.setViewportSize({ width: 1440, height: 900 });
      await page.goto(`/?mode=activity-duplicate-editor&theme=${theme}&stale-validations=${save}`);
      await expect(await openIssues(page)).toContainText('Required input "Recipient"');
      await expect.poll(() => reads(page)).toEqual([true]);
      const node = page.locator('.wf-canvas .react-flow__node[data-id="write-one"]');
      await node.focus(); await page.keyboard.press("Enter");
      await page.getByRole("button", { name: "Delete Send Invoice", exact: true }).press("Enter");
      await expect(node).toHaveCount(0);
      await expect.poll(() => reads(page), { timeout: 10000 }).toEqual([true, false]);
      await expectNoIssues(page);
      if (save === "normal") {
        await page.getByRole("button", { name: "Undo", exact: true }).click();
        await expect(node).toBeVisible();
        await expect.poll(() => reads(page)).toEqual([true, false, true]);
        await expect(await openIssues(page)).toContainText('Required input "Recipient"');
      } else {
        await page.reload();
        await expect(page.locator('.wf-canvas .react-flow__node[data-id="write-two"]')).toBeVisible();
        await expect(node).toHaveCount(0);
        await expect.poll(() => reads(page)).toEqual([false]);
        await expectNoIssues(page);
      }
    });
  }
}

test("an issue leads to the affected input", async ({ page }) => {
  await page.setViewportSize({ width: 1440, height: 900 });
  await page.goto("/?mode=activity-duplicate-editor&theme=light&stale-validations=normal");
  await expect(issuesToggle(page)).toHaveAttribute("aria-expanded", "false");
  const issues = await openIssues(page);
  await expect(issues).toContainText('Required input "Recipient"');
  await expect(issues).toContainText("Set a value for this required input");
  await issues.getByRole("button").click();

  await expect(page.getByRole("complementary", { name: "Inspector", exact: true }).getByRole("textbox", { name: "Recipient", exact: true })).toBeFocused();
});

test("an issue wraps without horizontal overflow on a phone", async ({ page }) => {
  await page.setViewportSize({ width: 390, height: 844 });
  await page.goto("/?mode=activity-duplicate-editor&theme=light&stale-validations=normal");
  await openIssues(page);
  const issue = issueList(page).getByRole("button");
  await expect(issue).toContainText('Required input "Recipient"');
  expect(await issue.evaluate(element => element.scrollWidth <= element.clientWidth)).toBe(true);
  expect(await page.evaluate(() => document.documentElement.scrollWidth <= document.documentElement.clientWidth)).toBe(true);
});
