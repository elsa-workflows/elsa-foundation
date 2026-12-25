import type { Page } from "@playwright/test";

/**
 * Checks the page that is open now in light, dark and high contrast, at desktop and phone width. Throws with every
 * serious accessibility problem and every width at which the page scrolls sideways.
 */
export function checkStudioPage(page: Page): Promise<void>;
