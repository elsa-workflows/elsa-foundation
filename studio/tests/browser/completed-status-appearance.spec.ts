import { expect, test, type Locator } from "@playwright/test";

/** The Minimal workspace shows a status as a coloured dot and label, without a filled pill (#5334). */
async function expectCompletedChip(chip: Locator) {
  await expect(chip).toHaveText("Completed");
  await expect(chip).toHaveAttribute("data-tone", "success");
  const appearance = await chip.evaluate(element => {
    const styles = getComputedStyle(element);
    const dot = getComputedStyle(element, "::before");
    const probe = document.createElement("span");
    probe.style.color = "var(--studio-success-fg)";
    document.body.append(probe);
    const successColor = getComputedStyle(probe).color;
    probe.remove();
    return { background: styles.backgroundColor, color: styles.color, dot: [dot.width, dot.height, dot.backgroundColor], successColor };
  });

  expect(appearance.background).toBe("rgba(0, 0, 0, 0)");
  expect(appearance.color).toBe(appearance.successColor);
  expect(appearance.dot).toEqual(["5px", "5px", appearance.successColor]);
}

for (const theme of ["light", "dark"]) {
  test(`keeps completed statuses distinct in the Minimal workspace (${theme})`, async ({ page }, testInfo) => {
    await page.setViewportSize({ width: 1440, height: 950 });
    await page.addInitScript(() => {
      localStorage.setItem("elsa-studio-workspace-style", "minimal");
    });
    await page.goto(`/?mode=activity-duplicate-editor&run-canvas=unique&execution-motion=causal&palette-theme=classic&appearance=${theme}&theme=${theme}`);
    await expect(page.locator("html")).toHaveAttribute("data-workspace-style", "minimal");

    await page.getByRole("button", { name: "Test Run", exact: true }).click();
    await page.getByRole("button", { name: "Start Test Run", exact: true }).click();

    const summary = page.getByRole("region", { name: "Test run summary", exact: true });
    const summaryBadge = summary.locator(".studio-status-chip");
    await expect(summaryBadge).toHaveAttribute("data-tone", "accent");
    await expect(summaryBadge).toHaveText("Running");
    await expect(summaryBadge).toHaveCSS("background-color", "rgba(0, 0, 0, 0)");

    await page.getByRole("button", { name: "Complete fixture execution", exact: true }).click();
    await expectCompletedChip(summaryBadge);

    const canvasBadge = page.locator('.wf-node-runtime-strip .studio-status-chip[data-tone="success"]').first();
    await expect(canvasBadge).toBeVisible();
    await expectCompletedChip(canvasBadge);
    await testInfo.attach(`minimal-completed-status-${theme}.png`, {
      body: await page.screenshot({ fullPage: true }),
      contentType: "image/png"
    });
  });
}