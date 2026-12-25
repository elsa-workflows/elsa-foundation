import { expect, test } from "@playwright/test";

for (const theme of ["light", "dark"]) {
  test(`keeps the inspector tab when selecting another designer activity (${theme})`, async ({ page }, testInfo) => {
    await page.setViewportSize({ width: 1440, height: 950 });
    await page.goto(`/?mode=activity-duplicate-editor&run-canvas=unique&theme=${theme}`);
    const canvas = page.getByLabel("Workflow canvas", { exact: true });
    const first = canvas.getByRole("button", { name: /^Notify buyer\. Node ID:/ });
    const second = canvas.getByRole("button", { name: /^Write Line\. Node ID: write-two/ });
    await page.getByRole("button", { name: "Test run", exact: true }).click();
    await page.getByRole("button", { name: "Start Test Run", exact: true }).click();
    await expect(first).toHaveAccessibleName(/Run state: Completed/);
    await first.click();
    const inspector = page.getByRole("complementary", { name: "Inspector", exact: true });
    const configuration = inspector.getByRole("tab", { name: "Activity", exact: true });
    const testRun = inspector.getByRole("tab", { name: "Test run", exact: true });
    await expect(testRun).toHaveAttribute("aria-selected", "true");
    await configuration.click();
    await second.click();
    await expect(second).toHaveAccessibleName(/Selected/);
    await expect(configuration).toHaveAttribute("aria-selected", "true");
    await first.click();
    await expect(configuration).toHaveAttribute("aria-selected", "true");
    await page.screenshot({ path: testInfo.outputPath("configuration-after-selection.png") });
    await testRun.click();
    await second.click();
    await expect(testRun).toHaveAttribute("aria-selected", "true");
  });
}
