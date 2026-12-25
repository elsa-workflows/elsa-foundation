import { expect, test } from "@playwright/test";

// A notice about Studio as a whole, such as that of an ended session, stands above the frame and takes nothing off the screen.
for (const width of [360, 1440]) {
  test(`keeps the navigation and the dock on the screen below a notice at ${width}px`, async ({ page }) => {
    await page.setViewportSize({ width, height: 800 });
    await page.goto("/studio-shell.html?screen=availability&bottom-panel");
    const shell = page.locator(".studio-shell");
    await expect(shell).toBeVisible();
    await shell.evaluate(element => element.insertAdjacentHTML("beforebegin",
      '<div class="studio-alert" role="alert">Your session has ended.<button class="studio-button">Sign in</button></div>'));

    const notice = (await page.getByRole("alert").boundingBox())!;
    const dock = page.getByRole("region", { name: "Bottom panel" });
    await expect(page.locator(".shell-navigation")).toBeInViewport({ ratio: 1 });
    await expect(dock).toBeInViewport({ ratio: 1 });
    expect(await page.evaluate(() => document.documentElement.scrollHeight)).toBe(800);

    await page.getByRole("button", { name: "Maximize bottom panel" }).click();
    expect(await dock.boundingBox()).toEqual({ x: 0, y: notice.height, width, height: 800 - notice.height });
  });
}
