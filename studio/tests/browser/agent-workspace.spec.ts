import { expect, test } from "@playwright/test";
import { expectSaved, reviewPublication } from "../workflowEditor";

for (const width of [390, 1440]) {
  test(`opens, saves and reviews an Agent revision in one workspace at ${width}px`, async ({ page }, testInfo) => {
    await page.setViewportSize({ width, height: 1100 });
    await page.goto("/?mode=activity-authoring&provider=agent&agent-workspace");

    const editor = page.getByTestId("agent-editor");
    const instructions = editor.getByRole("textbox", { name: /^Instructions/ });
    await expect(page).toHaveURL(/\/agents\/workspace\/quote-activity\/drafts\/quote-draft/);
    await expect(instructions).toBeVisible();
    await expect(page.getByRole("navigation", { name: "Breadcrumb", exact: true }).getByRole("link", { name: "Agents", exact: true })).toHaveAttribute("href", "/agents");
    await instructions.fill("Proofread the supplied text and return concise suggestions.");
    await expectSaved(page);

    await page.reload();
    await expect(editor.getByRole("textbox", { name: /^Instructions/ })).toHaveValue("Proofread the supplied text and return concise suggestions.");
    await expectSaved(page);

    expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true);
    await reviewPublication(page);
    const review = page.getByRole("dialog", { name: "Review & publish", exact: true });
    await expect(review).toBeVisible();
    await expect(review).toContainText(/Exact draft revision\s*2/);
    await expect(review).toContainText("Ready to publish");
    await page.screenshot({ path: testInfo.outputPath("agent-workspace-publication-review.png"), fullPage: true });
  });
}

for (const width of [360, 1440]) {
  test(`the editor of an Agent fills the page at ${width}px`, async ({ page }) => {
    await page.setViewportSize({ width, height: 1100 });
    await page.goto("/?mode=activity-authoring&provider=agent&agent-workspace");
    await expect(page.getByRole("button", { name: "Publish", exact: true })).toBeInViewport({ ratio: 1 });
    await expect(page.getByRole("button", { name: "More activity actions", exact: true })).toBeInViewport({ ratio: 1 });
    const statusBar = page.locator(".studio-editor-status-bar");
    await expect(statusBar).toBeInViewport({ ratio: 1 });
    expect((await statusBar.boundingBox())!.y).toBeGreaterThan(900);
  });
}

test("offers no test run, because no host can run an agent yet", async ({ page }) => {
  await page.goto("/?mode=activity-authoring&provider=agent&agent-workspace");
  await expect(page.getByTestId("agent-editor")).toBeVisible();
  await expect(page.getByRole("button", { name: "Test run", exact: true })).toHaveCount(0);
  await expect(page.getByRole("button", { name: "Publish", exact: true })).toBeVisible();
});

for (const width of [390, 1440]) {
  test(`opens an Agent's current draft from its single collection row at ${width}px`, async ({ page }) => {
    await page.setViewportSize({ width, height: 1100 });
    await page.goto("/?mode=activity-authoring&provider=agent&agents-collection");

    const table = page.getByRole("table");
    const row = table.getByRole("row").filter({ hasText: "Proofreader" });
    await expect(table.getByRole("columnheader", { name: "Latest version" })).toBeVisible();
    await expect(table.getByRole("columnheader", { name: "Status", exact: true })).toBeVisible();
    await expect(row).toHaveCount(1);
    await expect(row).toContainText("1 draft");
    await expect(row).toContainText("Published 1.0.0");
    expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true);

    await row.click();
    await expect(page).toHaveURL(/\/agents\/workspace\/quote-activity\/drafts\/quote-draft/);
    await expect(page.getByTestId("agent-editor").getByRole("textbox", { name: /^Instructions/ })).toBeVisible();
  });
}