import type { Locator, Page } from "@playwright/test";

/** The button that opens the menu of one field in the inspector. */
export function fieldMenu(scope: Page | Locator, field: string) {
  return scope.getByRole("button", { name: `Options for ${field}`, exact: true });
}

export async function chooseFieldAction(page: Page, field: string, action: "Choose data…" | "Show conversion" | "Show activity input bindings" | "Hide activity input bindings") {
  await fieldMenu(page, field).click();
  await page.getByRole("menuitem", { name: action, exact: true }).click();
}
