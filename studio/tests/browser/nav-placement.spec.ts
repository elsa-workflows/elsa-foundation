import { expect, test, type Page } from "@playwright/test";

test.use({ viewport: { width: 1440, height: 900 } });

const areas = (page: Page) => page.getByRole("navigation", { name: "Areas", exact: true });
const pages = (page: Page, area: string) => page.getByRole("navigation", { name: area, exact: true });

test("shows the chosen area's pages, and a page's views inside the page", async ({ page }) => {
  await page.goto("/?mode=nav-placement");
  await expect(areas(page).getByRole("link")).toHaveText(["Home", "Build", "Operate", "Library", "Settings"]);
  await expect(pages(page, "Library").getByRole("link", { name: "Connections", exact: true })).toHaveAttribute("aria-current", "page");

  await areas(page).getByRole("link", { name: "Build", exact: true }).click();
  await expect(pages(page, "Library")).toHaveCount(0);
  await expect(pages(page, "Build").getByRole("link", { name: "Definitions", exact: true })).toHaveAttribute("aria-current", "page");
  await pages(page, "Build").getByRole("link", { name: "Executables", exact: true }).click();
  await expect(pages(page, "Build").getByRole("link", { name: "Executables", exact: true })).toHaveAttribute("aria-current", "page");

  await areas(page).getByRole("link", { name: "Operate", exact: true }).click();
  await pages(page, "Operate").getByRole("link", { name: "Diagnostics", exact: true }).click();
  await expect(pages(page, "Operate").getByRole("link", { name: "Console", exact: true })).toHaveCount(0);
  await page.getByRole("navigation", { name: "Diagnostics views" }).getByRole("link", { name: "Structured logs", exact: true }).click();
  await expect(pages(page, "Operate").getByRole("link", { name: "Diagnostics", exact: true })).toHaveAttribute("aria-current", "page");
});

test("finds a page by name from the keyboard, and returns focus on Escape", async ({ page }) => {
  await page.goto("/?mode=nav-placement");
  const trigger = page.getByRole("button", { name: "Search or jump to a page", exact: true });
  await trigger.focus();
  await page.keyboard.press("ControlOrMeta+k");
  const input = page.getByRole("combobox", { name: "Page", exact: true });
  await expect(input).toBeFocused();
  await input.fill("no-such-page");
  await expect(page.getByRole("dialog").getByRole("status")).toHaveText('No page matches "no-such-page".');
  await page.keyboard.press("Escape");
  await expect(trigger).toBeFocused();
  await trigger.click();
  await input.fill("cluster set");
  await expect(page.getByRole("option")).toHaveText([/Cluster settings.*Settings › Runtime/]);
  await input.press("Enter");
  await expect(page.getByRole("dialog")).toHaveCount(0);
  await expect(pages(page, "Settings").getByRole("link", { name: "Cluster settings", exact: true })).toHaveAttribute("aria-current", "page");
});

test("remembers a hidden page list and leaves the width to the page", async ({ page }) => {
  await page.goto("/?mode=nav-placement");
  const content = page.locator("main.content");
  const before = (await content.boundingBox())!.width;
  await page.getByRole("button", { name: "Hide page list", exact: true }).click();
  await expect(pages(page, "Library")).toHaveCount(0);
  await page.reload();
  await expect(page.getByRole("button", { name: "Show page list", exact: true })).toBeVisible();
  expect((await content.boundingBox())!.width).toBeGreaterThan(before + 150);
});

for (const width of [320, 390, 768, 1024]) test(`opens an area's pages over the content at ${width}px`, async ({ page }) => {
  await page.setViewportSize({ width, height: 844 });
  await page.goto("/?mode=nav-placement");
  const content = (await page.locator("main.content").boundingBox())!;
  const build = areas(page).getByRole("button", { name: "Build", exact: true });
  await build.press("Enter");
  await expect(build).toHaveAttribute("aria-expanded", "true");
  await expect(pages(page, "Build").getByRole("link", { name: "Workflows", exact: true })).toBeFocused();
  expect(await page.locator("main.content").boundingBox()).toEqual(content);
  await page.keyboard.press("Escape");
  await expect(build).toBeFocused();

  await build.click();
  await pages(page, "Build").getByRole("link", { name: "Agents", exact: true }).click();
  await expect(pages(page, "Build")).toHaveCount(0);
  await expect(build).toHaveAttribute("aria-current", "true");
  await build.click();
  await page.locator("main.content").click({ position: { x: content.width - 10, y: 200 } });
  await expect(pages(page, "Build")).toHaveCount(0);
  expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true);
});

test("a phone gives navigation one bar at the bottom and lets the top bar scroll away", async ({ page }) => {
  await page.setViewportSize({ width: 390, height: 844 });
  await page.goto("/?mode=nav-placement");
  const bar = (await areas(page).boundingBox())!;
  expect(bar.height).toBeLessThanOrEqual(60);
  expect(bar.y + bar.height).toBeGreaterThanOrEqual(840);
  for (const area of await areas(page).locator(".shell-area-button").all()) expect((await area.boundingBox())!.height).toBeGreaterThanOrEqual(44);
  await page.locator(".studio-page").evaluate(element => { element.style.minHeight = "2000px"; });
  await page.locator("main.content").evaluate(element => { element.scrollTop = 400; });
  await expect(page.locator(".topbar")).not.toBeInViewport();
  await expect(areas(page)).toBeInViewport();
});

test("choosing Home on a phone closes the page list that is open", async ({ page }) => {
  await page.setViewportSize({ width: 390, height: 844 });
  await page.goto("/?mode=nav-placement");
  await areas(page).getByRole("button", { name: "Build", exact: true }).click();
  await expect(pages(page, "Build")).toBeVisible();
  await areas(page).getByRole("link", { name: "Home", exact: true }).click();
  await expect(pages(page, "Build")).toHaveCount(0);
});

test("a settings page longer than a phone opens at its top", async ({ page }) => {
  await page.setViewportSize({ width: 390, height: 500 });
  await page.goto("/studio-look.html?screen=appearance");
  await expect(page.getByRole("region", { name: "Appearance", exact: true })).toBeFocused();
  await page.evaluate(() => new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(resolve))));
  expect(await page.locator("main.content").evaluate(element => element.scrollTop)).toBe(0);
  await expect(page.locator(".topbar")).toBeInViewport({ ratio: 1 });
});

test("a phone editor page shows inline breadcrumbs leading back to the page above", async ({ page }) => {
  await page.setViewportSize({ width: 320, height: 700 });
  await page.goto("/studio-shell.html?composition=sequence");
  const back = page.locator("main.content").getByRole("navigation", { name: "Breadcrumb" }).getByRole("link", { name: "Definitions", exact: true });
  await expect(back).toBeInViewport({ ratio: 1 });
  expect(await back.evaluate(element => element.scrollWidth <= element.clientWidth)).toBe(true);
});

for (const width of [720, 768, 1025]) {
  test(`the topbar search stays uncrowded while breadcrumbs render inline at ${width} px`, async ({ page }) => {
    await page.setViewportSize({ width, height: 700 });
    await page.goto("/studio-shell.html?composition=sequence");
    await expect(page.locator(".topbar .studio-breadcrumbs")).toHaveCount(0);
    const back = page.locator("main.content").getByRole("navigation", { name: "Breadcrumb" }).getByRole("link", { name: "Definitions", exact: true });
    await expect(back).toBeVisible();
    expect(await back.evaluate(element => element.scrollWidth <= element.clientWidth)).toBe(true);
    const search = (await page.getByRole("button", { name: "Search or jump to a page", exact: true }).boundingBox())!;
    const location = (await page.locator(".topbar-location").boundingBox())!;
    expect(location.x + location.width).toBeLessThanOrEqual(search.x);
  });
}

for (const width of [390, 1440]) test(`the skip link moves past the navigation and the top bar at ${width} px`, async ({ page }) => {
  await page.setViewportSize({ width, height: 700 });
  await page.goto("/?mode=nav-placement");
  await expect(areas(page)).toBeVisible();
  await page.keyboard.press("Tab");
  await expect(page.getByRole("link", { name: "Skip to content", exact: true })).toBeFocused();
  await page.keyboard.press("Enter");
  expect(await page.evaluate(() => {
    const focused = document.activeElement!;
    const follows = document.querySelector(".topbar")!.compareDocumentPosition(focused) & Node.DOCUMENT_POSITION_FOLLOWING;
    return Boolean(follows && focused.closest("main"));
  })).toBe(true);
});
