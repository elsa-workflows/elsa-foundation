import { expect, type Locator, type Page } from "@playwright/test";

export type Area = "Home" | "Build" | "Operate" | "Library" | "Settings";

export function areaNavigation(page: Page) {
  return page.getByRole("navigation", { name: "Areas", exact: true });
}

/** The entry of an area: a link beside a docked page list, otherwise a button that opens the pages. */
export function areaEntry(page: Page, area: Area) {
  const areas = areaNavigation(page);
  return areas.getByRole("link", { name: area, exact: true }).or(areas.getByRole("button", { name: area, exact: true }));
}

/** Shows the pages of an area, on every screen width. */
export async function showAreaPages(page: Page, area: Area): Promise<Locator> {
  await expect(areaEntry(page, area)).toBeVisible();
  const pages = page.getByRole("navigation", { name: area, exact: true });
  if (!await pages.isVisible()) await areaEntry(page, area).click();
  await expect(pages).toBeVisible();
  return pages;
}

export async function openPage(page: Page, area: Exclude<Area, "Home">, name: string, options?: Parameters<Locator["click"]>[0]) {
  await (await showAreaPages(page, area)).getByRole("link", { name, exact: true }).click(options);
}

export async function expectCurrentPage(page: Page, area: Exclude<Area, "Home">, name: string) {
  await expect(areaEntry(page, area)).toHaveAttribute("aria-current", "true");
  const pages = await showAreaPages(page, area);
  await expect(pages.locator('[aria-current="page"]')).toHaveText(name);
  if (await pages.getAttribute("data-flyout")) await pages.press("Escape");
}

export async function searchPage(page: Page, name: string) {
  await page.getByRole("button", { name: "Search or jump to a page", exact: true }).click();
  await page.getByRole("combobox", { name: "Page", exact: true }).fill(name);
  return page.getByRole("option").filter({ has: page.getByText(name, { exact: true }) });
}

/** Opens the menu of open tabs, which every screen width has. The strip is only there for two or more tabs on a wider screen. */
async function openTabMenu(page: Page) {
  await page.getByRole("button", { name: /^All tabs/ }).click();
  return page.getByRole("menu", { name: "All tabs", exact: true });
}

export async function openNewTab(page: Page) {
  await (await openTabMenu(page)).getByRole("menuitem", { name: /^New tab/ }).click();
}

/** The label that `readActiveTab` returned also finds the tab once it holds unsaved work in the background. */
export async function switchToTab(page: Page, label: string | RegExp) {
  const menu = await openTabMenu(page);
  const tab = typeof label === "string"
    ? menu.getByRole("menuitemradio", { name: label, exact: true }).or(menu.getByRole("menuitemradio", { name: `${label} (unsaved changes)`, exact: true }))
    : menu.getByRole("menuitemradio", { name: label });
  await tab.click();
}

export async function closeOtherTabs(page: Page) {
  await (await openTabMenu(page)).getByRole("menuitem", { name: "Close other tabs", exact: true }).click();
}

export async function readActiveTab(page: Page) {
  const menu = await openTabMenu(page);
  const label = await menu.getByRole("menuitemradio", { checked: true }).innerText();
  await menu.press("Escape");
  await expect(menu).toHaveCount(0);
  return label;
}

export async function expectOneTabNamed(page: Page, label: string) {
  const menu = await openTabMenu(page);
  await expect(menu.getByRole("menuitemradio", { name: label, exact: true })).toHaveCount(1);
  await menu.press("Escape");
  await expect(menu).toHaveCount(0);
}

export async function expectTabCount(page: Page, count: number) {
  await expect(page.getByRole("button", { name: `All tabs (${count})`, exact: true })).toBeVisible();
}
