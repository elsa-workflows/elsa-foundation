import { expect, type Page } from "@playwright/test";

/** At phone width the open properties panel covers the designer, so leave it before opening the controls. */
export async function showFormControls(page: Page) {
  const backToCanvas = page.getByRole("button", { name: "Back to canvas", exact: true });
  if (await backToCanvas.isVisible()) await backToCanvas.click();
  const expand = page.getByRole("button", { name: "Expand controls panel", exact: true });
  if (await expand.isVisible()) await expand.click();
  await expect(page.getByRole("button", { name: "Collapse controls panel", exact: true })).toBeVisible();
}

export async function showFormProperties(page: Page) {
  const expand = page.getByRole("button", { name: "Expand properties panel", exact: true });
  if (await expand.isVisible()) await expand.click();
  await expect(page.getByRole("button", { name: "Collapse properties panel", exact: true })).toBeVisible();
}

/** Autosave stores a draft 1.2 seconds after an edit and disables Save. Turn it off to test a manual save. */
export async function turnOffFormAutosave(page: Page) {
  await page.getByRole("button", { name: "Form actions", exact: true }).click();
  const autosave = page.getByRole("menuitemcheckbox", { name: /Autosave/ });
  await expect(autosave).toHaveAttribute("aria-checked", "true");
  await autosave.click();
  await page.getByRole("button", { name: "Form actions", exact: true }).click();
  await expect(autosave).toHaveAttribute("aria-checked", "false");
  await autosave.press("Escape");
  await expect(autosave).toBeHidden();
}
