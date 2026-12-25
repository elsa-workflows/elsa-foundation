import { expect, test } from "@playwright/test";
import { editorViews, inspectorOpener } from "../workflowEditor";

for (const mode of ["light", "dark"] as const) {
  for (const width of [1440, 390]) {
    test(`scrolls workflow Properties above the bottom panel at ${width}px in ${mode}`, async ({ page }) => {
      await page.setViewportSize({ width, height: 720 });
      await page.addInitScript(mode => {
        localStorage.setItem("elsa-studio-theme-mode", mode);
      }, mode);
      await page.goto("/studio-shell.html?composition=sequence&bottom-panel");
      if (width < 600) await expect(inspectorOpener(page)).toBeVisible();
      await page.getByRole("button", { name: "Expand bottom panel", exact: true }).click();
      await page.getByRole("tab", { name: "Properties", exact: true }).click();

      const properties = page.locator(".wf-properties-view");
      const bottomPanel = page.locator(".bottom-panel");
      await expect.poll(() => properties.evaluate(element => element.scrollHeight - element.clientHeight)).toBeGreaterThan(0);
      const before = (await properties.boundingBox())!;
      // In the little room that a phone leaves, the whole page scrolls instead of squeezing this pane.
      if (width >= 600) expect(before.y + before.height).toBeLessThanOrEqual((await bottomPanel.boundingBox())!.y + 1);

      await page.mouse.move(before.x + before.width / 2, before.y + before.height / 2);
      await page.mouse.wheel(0, 10000);
      await expect.poll(() => properties.evaluate(element => element.scrollTop)).toBeGreaterThan(0);
      if (width < 600) await page.mouse.wheel(0, 10000);
      const lastSection = properties.locator(".wf-properties-section").last();
      await expect(lastSection).toBeInViewport();
      const lastSectionBox = (await lastSection.boundingBox())!;
      expect(lastSectionBox.y + lastSectionBox.height).toBeLessThan((await bottomPanel.boundingBox())!.y);
      expect(await page.evaluate(() => window.scrollY)).toBe(0);

      // Focusing a field above the fold must scroll the same content pane back into view.
      const scrolledTop = await properties.evaluate(element => element.scrollTop);
      const name = properties.getByRole("textbox", { name: "Workflow name", exact: true });
      await name.focus();
      await expect(name).toBeInViewport();
      await expect.poll(() => properties.evaluate(element => element.scrollTop)).toBeLessThan(scrolledTop);
      await expect(bottomPanel).toBeVisible();
      await editorViews(page).getByRole("tab", { name: "Versions", exact: true }).click();
      await expect(page.getByText("No published versions yet.", { exact: true })).toBeInViewport({ ratio: 1 });
      await expect(bottomPanel).toBeInViewport({ ratio: 1 });
      expect(await page.evaluate(() => window.scrollY)).toBe(0);
    });
  }
}

for (const mode of ["light", "dark"] as const) {
  test(`keeps saved workflow metadata readable at 360px in ${mode}`, async ({ page }) => {
    await page.setViewportSize({ width: 360, height: 900 });
    await page.addInitScript(mode => localStorage.setItem("elsa-studio-theme-mode", mode), mode);
    await page.goto("/studio-shell.html?composition=sequence");
    await expect(inspectorOpener(page)).toBeVisible();
    await expect(page.getByRole("button", { name: "Activities", exact: true })).toBeVisible();
    await page.getByRole("tab", { name: "Properties", exact: true }).click();
    for (const label of ["Workflow name", "Workflow description"]) {
      const field = page.getByRole("textbox", { name: label, exact: true });
      await expect(field).toBeInViewport();
      expect((await field.boundingBox())!.width).toBeGreaterThanOrEqual(120);
    }
    expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true);
  });
}
