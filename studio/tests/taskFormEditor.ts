import { expect, type Page } from "@playwright/test";
import { confirmNewResource } from "./newResourceDialog";

/** Creates a form in the list of task forms, and opens it. */
export async function createForm(page: Page, name: string, id?: string) {
  await page.getByRole("button", { name: "New form", exact: true }).first().click();
  if (id) await page.getByRole("textbox", { name: "Form ID", exact: true }).fill(id);
  await confirmNewResource(page, "form", name);
  await expect(page.getByRole("heading", { name, exact: true })).toBeVisible();
}

/** Closes the sheet that shows the controls or the properties on a phone. */
export async function showFormCanvas(page: Page) {
  const close = page.getByRole("button", { name: /^Close (controls|(form|field) properties)$/ });
  if (await close.isVisible()) await close.click();
}

/** Opens a panel: with the button below the canvas on a phone, or from its rail when it is collapsed. */
async function showPanel(page: Page, name: RegExp) {
  const panel = page.getByRole("complementary", { name });
  const isOpen = () => panel.getByRole("button", { name: /^(Collapse|Close) / }).isVisible();
  if (!await isOpen()) {
    await showFormCanvas(page);
    const expand = panel.getByRole("button", { name: /^Expand / });
    await (await expand.isVisible() ? expand : page.getByRole("button", { name })).click();
  }
  await expect.poll(isOpen).toBe(true);
}

export const showFormControls = (page: Page) => showPanel(page, /^Controls$/);
export const showFormProperties = (page: Page) => showPanel(page, /^(Form|Field) properties$/);

/** Autosave stores a draft 1.2 seconds after an edit. Turn it off to save with the Save button. */
export async function turnOffFormAutosave(page: Page) {
  await page.getByRole("button", { name: "More form actions", exact: true }).click();
  const autosave = page.getByRole("menuitemcheckbox", { name: /Autosave/ });
  await expect(autosave).toHaveAttribute("aria-checked", "true");
  await autosave.click();
  await page.getByRole("button", { name: "More form actions", exact: true }).click();
  await expect(autosave).toHaveAttribute("aria-checked", "false");
  await autosave.press("Escape");
  await expect(autosave).toBeHidden();
}
