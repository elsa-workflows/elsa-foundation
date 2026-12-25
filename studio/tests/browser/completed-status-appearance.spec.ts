import { expect, test, type Locator } from "@playwright/test";

async function expectCompletedChip(chip: Locator) {
  await expect(chip).toHaveText("Completed");
  await expect(chip).toHaveAttribute("data-tone", "success");
  const colors = await chip.evaluate(element => {
    const probe = document.createElement("span");
    probe.style.color = "var(--studio-success-fg)";
    document.body.append(probe);
    const success = getComputedStyle(probe).color;
    probe.remove();
    return { chip: getComputedStyle(element).color, success };
  });
  expect(colors.chip).toBe(colors.success);
}

for (const theme of ["light", "dark"]) {
  test(`keeps completed statuses distinct (${theme})`, async ({ page }, testInfo) => {
    await page.setViewportSize({ width: 1440, height: 950 });
    await page.goto(`/?mode=activity-duplicate-editor&run-canvas=unique&execution-motion=causal&appearance=${theme}&theme=${theme}`);

    await page.getByRole("button", { name: "Test Run", exact: true }).click();
    await page.getByRole("button", { name: "Start Test Run", exact: true }).click();

    const summary = page.getByRole("region", { name: "Test run summary", exact: true });
    const summaryBadge = summary.locator(".studio-status-chip");
    await expect(summaryBadge).toHaveAttribute("data-tone", "accent");
    await expect(summaryBadge).toHaveText("Running");

    await page.getByRole("button", { name: "Complete fixture execution", exact: true }).click();
    await expectCompletedChip(summaryBadge);

    const canvasBadge = page.locator('.wf-node-runtime-strip .studio-status-chip[data-tone="success"]').first();
    await expect(canvasBadge).toBeVisible();
    await expectCompletedChip(canvasBadge);
    await testInfo.attach(`completed-status-${theme}.png`, {
      body: await page.screenshot({ fullPage: true }),
      contentType: "image/png"
    });
  });
}