import { expect, type Locator, type Page } from "@playwright/test";

/** The Blocks menu button in the editor's canvas tools. The named block commands live in its menu (#5360). */
export function blocksMenu(page: Page): Locator {
  return page.getByRole("group", { name: "Named block commands", exact: true }).getByRole("button", { name: "Blocks", exact: true });
}

/**
 * Opens the Blocks menu, unless it is open already, and returns the named command in it. With `keyboard`, the menu
 * opens from the focused Blocks button with Enter, as a keyboard-only author opens it.
 */
export async function blockCommand(page: Page, name: string, options: { keyboard?: boolean } = {}): Promise<Locator> {
  const menu = page.getByRole("menu", { name: "Block commands", exact: true });
  if (!(await menu.isVisible())) {
    if (options.keyboard) { await blocksMenu(page).focus(); await blocksMenu(page).press("Enter"); }
    else await blocksMenu(page).click();
  }
  await expect(menu).toBeVisible();
  return menu.getByRole("menuitem", { name, exact: true });
}

/** Chooses a named block command from the Blocks menu. */
export async function chooseBlockCommand(page: Page, name: string) {
  await (await blockCommand(page, name)).click();
}

/** Checks that each named block command is unavailable, then closes the menu. */
export async function expectBlockCommandsDisabled(page: Page, names: readonly string[]) {
  for (const name of names) await expect(await blockCommand(page, name)).toBeDisabled();
  await page.keyboard.press("Escape");
  await expect(page.getByRole("menu", { name: "Block commands", exact: true })).toBeHidden();
}
