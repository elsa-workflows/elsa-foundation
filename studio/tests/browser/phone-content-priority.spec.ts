import { expect, test } from "@playwright/test";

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
