import { expect, test, type Page, type TestInfo } from "@playwright/test";
import { expectTabCount, openNewTab, openPage, switchToTab } from "../areaNavigation";
import { signIn } from "./support/journey";

test.skip(!process.env.ELSA_STUDIO_URL, "Requires a local studio/Workbench pair; changes only this browser's workspace tabs.");

async function capture(page: Page, info: TestInfo, name: string) {
  const path = info.outputPath(`${name}.png`);
  await page.screenshot({ path, fullPage: true, animations: "disabled" });
  await info.attach(name, { path, contentType: "image/png" });
}

async function stripGeometry(page: Page) {
  return page.locator(".studio-workspace-tabs").evaluate(strip => {
    const tabs = strip.querySelectorAll('.studio-workspace-tab');
    const list = strip.querySelector('[role="tablist"]')!;
    const add = strip.querySelector('[aria-label="New tab"]')!;
    const last = tabs[tabs.length - 1].getBoundingClientRect();
    const plus = add.getBoundingClientRect();
    const row = list.getBoundingClientRect();
    const edge = strip.getBoundingClientRect();
    return {
      gap: plus.left - last.right, plusLeft: plus.left, plusRight: plus.right,
      plusCenterY: plus.y + plus.height / 2, rowCenterY: row.y + row.height / 2,
      plusVisible: document.elementFromPoint(plus.x + plus.width / 2, plus.y + plus.height / 2)?.closest('[aria-label="New tab"]') === add,
      rightGap: edge.right - plus.right,
      scrollWidth: list.scrollWidth, clientWidth: list.clientWidth,
      pageWidth: document.documentElement.clientWidth, pageScroll: document.documentElement.scrollWidth
    };
  });
}

for (const mode of ["light", "dark"] as const) {
  test(`new tab follows the last tab and stays visible on overflow in ${mode}`, async ({ page }, info) => {
    await page.addInitScript(mode => localStorage.setItem("elsa-studio-theme-mode", mode), mode);
    await signIn(page);
    await openPage(page, "Build", "Decisions");
    const list = page.getByRole("tablist", { name: "Open screens", exact: true });
    const tabs = list.getByRole("tab");
    const add = page.getByRole("button", { name: "New tab", exact: true });
    // One tab is the page itself: the strip appears with the second.
    await expect(list).toHaveCount(0);
    await openNewTab(page);
    await expect(tabs).toHaveCount(2);
    const sparse = await stripGeometry(page);
    await capture(page, info, "sparse-tabs");
    expect(sparse.gap).toBeGreaterThanOrEqual(0);
    expect(sparse.gap).toBeLessThanOrEqual(12);
    await expect.poll(() => new URL(page.url()).pathname).toBe("/");
    await page.keyboard.press("Alt+Shift+T");
    await expect(tabs).toHaveCount(3);
    await tabs.first().click();
    await expect(tabs.first()).toHaveAttribute("aria-selected", "true");
    const growing = await stripGeometry(page);
    await capture(page, info, "earlier-tab-selected");
    expect(growing.gap).toBeLessThanOrEqual(12);
    expect(growing.plusLeft).toBeGreaterThan(sparse.plusLeft);

    // Keep the named tab available for the switcher while clean Home tabs age out.
    await tabs.first().click({ button: "right" });
    await page.getByRole("menuitem", { name: /Pin tab/ }).click();
    for (let count = 4; count <= 20; count++) {
      await add.click();
      await expect(tabs).toHaveCount(Math.min(count, 12));
    }
    await page.setViewportSize({ width: 900, height: 900 });
    await expect.poll(async () => {
      const geometry = await stripGeometry(page);
      return geometry.scrollWidth > geometry.clientWidth;
    }).toBe(true);
    const overflow = await stripGeometry(page);
    await capture(page, info, "overflow-end");
    expect(overflow.plusVisible).toBe(true);
    expect(overflow.plusCenterY).toBeCloseTo(overflow.rowCenterY, 0);
    expect(overflow.rightGap).toBeGreaterThanOrEqual(0);
    await list.evaluate(element => { element.scrollLeft = 0; });
    await expect.poll(async () => (await stripGeometry(page)).plusVisible).toBe(true);
    await capture(page, info, "overflow-start");
    await switchToTab(page, "Decisions");
    await expect(tabs.first()).toHaveAttribute("aria-selected", "true");

    // A phone has no room for the strip; the menu in the top bar does its work.
    await page.setViewportSize({ width: 360, height: 900 });
    await expect(list).toHaveCount(0);
    await openNewTab(page);
    await expectTabCount(page, 12);
    await expect.poll(() => new URL(page.url()).pathname).toBe("/");
    await capture(page, info, "phone");
  });
}
