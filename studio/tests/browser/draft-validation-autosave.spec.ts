import { expect, test, type Locator, type Page } from "@playwright/test";
import { editorViews, expectNoIssues, issueList, issuesToggle, openIssues, saveStatus } from "../workflowEditor";

async function reads(page: Page) {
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

test("a refused autosave leaves the check waiting for a save", async ({ page }) => {
  await page.setViewportSize({ width: 1440, height: 900 });
  await page.goto("/?mode=activity-duplicate-editor&stale-validations=refused-save");
  await expect(issuesToggle(page)).toBeVisible();
  await page.locator('.wf-canvas .react-flow__node[data-id="write-two"]').click();
  await page.keyboard.press("Delete");
  await expect(saveStatus(page)).toHaveAttribute("data-state", "failed");
  await expect(page.locator(".studio-editor-status-bar")).toContainText("Save to check for issues");
});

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

for (const [where, width, composition] of [["on a wide screen", 1440, ""], ["on a phone", 390, ""], ["from another tab on a phone", 390, ""], ["in a BPMN process", 1440, "&composition=bpmn&run-layout"]] as const) {
  test(`choosing an issue brings its activity back into view (${where})`, async ({ page }) => {
    await page.setViewportSize({ width, height: 844 });
    await page.goto(`/?mode=activity-duplicate-editor&stale-validations=normal${composition}`);
    const node = page.locator(".wf-canvas .react-flow__node").filter({ hasText: "Send Invoice" });
    await expect(node).toBeInViewport();
    await panAway(page, node);
    if (where.startsWith("from another tab")) await editorViews(page).getByRole("tab", { name: "Variables", exact: true }).click();
    await (await openIssues(page)).getByRole("button").click();
    await expect(page.getByRole("complementary", { name: "Inspector", exact: true })).toBeVisible();
    await expect(node).toBeInViewport({ ratio: 0.99 });
  });
}

test("choosing an issue of the whole flowchart leaves the canvas where it is", async ({ page }) => {
  await page.setViewportSize({ width: 1440, height: 844 });
  await page.goto("/?mode=activity-duplicate-editor&stale-validations=root");
  const node = page.locator('.wf-canvas .react-flow__node[data-id="write-one"]');
  await expect(node).toBeInViewport();
  const issue = (await openIssues(page)).getByRole("button", { name: /Flowchart/ });
  const before = await node.boundingBox();
  await issue.click();
  await page.waitForTimeout(500);
  expect(await node.boundingBox()).toEqual(before);
});

async function panAway(page: Page, node: Locator) {
  const canvas = (await page.locator(".wf-canvas .react-flow__pane").boundingBox())!;
  const x = canvas.x + 20, y = canvas.y + 80;
  await page.mouse.move(x, y);
  await page.mouse.down();
  await page.mouse.move(x, y + canvas.height, { steps: 5 });
  await page.mouse.up();
  await expect(node).not.toBeInViewport();
}
