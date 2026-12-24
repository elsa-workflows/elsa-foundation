import { expect, type Locator } from "@playwright/test";

/** Each region stays at least 16px inside both sides of its dialog, whichever element supplies the padding. */
export async function expectDialogInsets(dialog: Locator, selectors: string[]) {
  for (const selector of selectors) {
    const region = dialog.locator(selector);
    await expect(region).toBeVisible();
    const insets = await region.evaluate(element => {
      const bounds = element.getBoundingClientRect();
      const edge = element.closest('[role="dialog"]')!.getBoundingClientRect();
      return { left: bounds.left - edge.left, right: edge.right - bounds.right };
    });
    expect(insets.left, `${selector} left inset`).toBeGreaterThanOrEqual(16);
    expect(insets.right, `${selector} right inset`).toBeGreaterThanOrEqual(16);
  }
}
