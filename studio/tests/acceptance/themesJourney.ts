import { expect, type Page, type TestInfo } from "@playwright/test";

type Capture = (page: Page, info: TestInfo, name: string) => Promise<void>;

const themes = ["Workbench", "Rose", "Orange", "Yellow", "Green", "Violet", "Graphite"];

/** A person tries each theme, keeps one, and finds it back on another screen and after a reload. */
export async function themesJourney(page: Page, info: TestInfo, capture: Capture) {
  const html = page.locator("html");
  const choice = (name: string) => page.getByRole("radiogroup", { name: "Theme", exact: true }).getByRole("radio", { name: new RegExp(`^${name}`) });

  await page.goto("/settings/appearance");
  await expect(choice("Workbench")).toBeChecked();
  for (const theme of themes) {
    await choice(theme).click();
    await expect(choice(theme)).toBeChecked();
    await expect(html).toHaveAttribute("data-studio-theme", new RegExp(`${theme.toLowerCase()}$`));
    await capture(page, info, `theme-${theme.toLowerCase()}`);
  }

  await choice("Graphite").press("ArrowLeft");
  await expect(choice("Violet")).toBeFocused();
  await expect(choice("Violet")).toBeChecked();
  await choice("Yellow").click();
  await page.goto("/workflows/definitions");
  await expect(page.getByRole("heading", { name: "Workflow definitions", exact: true })).toBeVisible();
  await expect(html).toHaveAttribute("data-studio-theme", "rose yellow");
  await capture(page, info, "theme-kept");

  // The top bar has the same choices on every screen.
  await page.getByRole("button", { name: "Appearance", exact: true }).click();
  await page.getByRole("menuitemradio", { name: "Green", exact: true }).click();
  await expect(html).toHaveAttribute("data-studio-theme", "rose green");
  await capture(page, info, "appearance-menu");
  await page.getByRole("menuitemradio", { name: "High contrast", exact: true }).click();
  await expect(html).toHaveAttribute("data-theme-appearance", "high-contrast");
  await capture(page, info, "appearance-menu-high-contrast");
  await page.keyboard.press("Escape");
  await expect(page.getByRole("button", { name: "Appearance", exact: true })).toBeFocused();
}
