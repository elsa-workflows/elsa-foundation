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
}
