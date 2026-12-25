import { expect, test } from "@playwright/test";

for (const theme of ["light", "dark"]) for (const saved of [false, true]) {
  test(`${theme} ${saved ? "saved widths" : "fresh"} phone canvas and explicit tools retain preferences`, async ({ page }, info) => {
    await page.addInitScript(saved => {
      if (saved) { localStorage.setItem("elsa-studio-activity-graph-palette-width", "460"); localStorage.setItem("elsa-studio-activity-graph-inspector-width", "560"); }
    }, saved);
    await page.setViewportSize({ width: 390, height: 844 });
    await page.goto(`/?mode=activity-duplicate-editor&composition=sequence&host=activity&theme=${theme}&long-label`);
    const canvas = page.locator(".wf-canvas-shell");
    await expect(page.getByRole("button", { name: "Expand activities panel", exact: true })).toBeVisible();
    await expect(page.getByRole("button", { name: "Expand inspector panel", exact: true })).toBeVisible();
    await expect.poll(async () => (await canvas.boundingBox())!.width).toBeGreaterThanOrEqual(260);
    await page.getByRole("button", { name: "Expand inspector panel", exact: true }).focus();
    await page.setViewportSize({ width: 400, height: 844 });
    await expect(page.getByRole("button", { name: "Expand inspector panel", exact: true })).toBeVisible();
    await page.setViewportSize({ width: 390, height: 844 });
    await page.reload();
    await expect.poll(async () => (await canvas.boundingBox())!.width).toBeGreaterThanOrEqual(260);
    await page.getByRole("button", { name: "Expand inspector panel", exact: true }).press("Enter");
    await expect(page.getByRole("button", { name: "Collapse inspector panel", exact: true })).toBeVisible();
    await page.getByRole("button", { name: "Maximize inspector panel", exact: true }).click();
    await expect(page.getByRole("button", { name: "Restore inspector panel", exact: true })).toBeVisible();
    await page.keyboard.press("Escape");
    await page.getByRole("button", { name: "Collapse inspector panel", exact: true }).click();
    await expect.poll(async () => (await canvas.boundingBox())!.width).toBeGreaterThanOrEqual(260);
    await page.getByRole("button", { name: "Expand activities panel", exact: true }).press("Enter");
    const search = page.getByRole("searchbox", { name: "Search activity palette", exact: true });
    await search.fill("Write");
    await page.getByRole("button", { name: "Collapse activities panel", exact: true }).click();
    await page.getByRole("button", { name: "Expand activities panel", exact: true }).click();
    await expect(search).toHaveValue("Write");
    await page.getByRole("button", { name: "Collapse activities panel", exact: true }).click();
    await page.screenshot({ path: info.outputPath("phone-canvas.png") });
    for (const width of [768, 1280]) {
      await page.setViewportSize({ width, height: 900 });
      if (width === 768) {
        // Tablet workbenches start on the canvas (#4695): the inspector is a sheet only when opened.
        await expect(page.getByRole("button", { name: "Expand inspector panel", exact: true })).toBeVisible();
        await expect.poll(async () => (await canvas.boundingBox())!.width).toBeGreaterThanOrEqual(260);
        await page.getByRole("button", { name: "Expand inspector panel", exact: true }).click();
        await expect(page.getByRole("button", { name: "Back to canvas", exact: true })).toBeVisible();
        await expect(canvas).toBeHidden();
        await page.getByRole("button", { name: "Back to canvas", exact: true }).click();
        await expect(canvas).toBeVisible();
      } else {
        await expect(page.getByRole("button", { name: "Collapse inspector panel", exact: true })).toBeVisible();
        await expect.poll(async () => (await canvas.boundingBox())!.width).toBeGreaterThanOrEqual(260);
      }
    }
    await page.locator('.wf-sequence-step[data-id="write-one"]').press("Enter");
    await page.locator(".wf-inspector [data-studio-code-editor]").first().click();
    const text = page.locator('.wf-inspector .cm-content[contenteditable="true"]').first();
    await text.focus();
    await text.press("End"); await text.pressSequentially(' + ".phone"');
    await page.setViewportSize({ width: 390, height: 844 });
    await expect(text).toBeFocused(); await expect(text).toContainText(".phone");
    await expect(page.getByRole("button", { name: "Collapse inspector panel", exact: true })).toBeVisible();
    expect(await page.evaluate(() => [localStorage.getItem("elsa-studio-activity-graph-palette-width"), localStorage.getItem("elsa-studio-activity-graph-inspector-width"), localStorage.getItem("elsa-studio-activity-graph-palette-collapsed"), localStorage.getItem("elsa-studio-activity-graph-inspector-collapsed")])).toEqual(saved ? ["460", "560", "false", "false"] : ["260", "320", "false", "false"]);
    await expect.poll(() => page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true);
  });
}

for (const appearance of ["light", "dark"]) {
  test(`${appearance} Settings keeps the current page near the top of a phone and lists the others in the area bar`, async ({ page }) => {
    await page.setViewportSize({ width: 390, height: 844 });
    await page.goto(`/settings/appearance?mode=settings&appearance=${appearance}`);
    expect((await page.getByRole("heading", { name: "Appearance", exact: true }).boundingBox())!.y).toBeLessThan(200);
    await page.getByRole("navigation", { name: "Areas", exact: true }).getByRole("button", { name: "Settings", exact: true }).click();
    const settings = page.getByRole("navigation", { name: "Settings", exact: true });
    await expect(settings.getByRole("link", { name: "Appearance", exact: true })).toBeFocused();
    await settings.getByRole("link", { name: "Modules", exact: true }).click();
    await expect(page).toHaveURL(/\/settings\/modules/);
    await expect(page.getByRole("heading", { name: "Modules", exact: true })).toBeVisible();
    await expect.poll(() => page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true);
  });
}
