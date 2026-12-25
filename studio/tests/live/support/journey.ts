import { expect, type Page } from "@playwright/test";
import axe from "axe-core";

// Shared steps of the live journeys: sign in, start a Test Run, and check accessibility at both widths.

export const studioUser = process.env.ELSA_STUDIO_USER ?? "admin";
export const studioPassword = process.env.ELSA_STUDIO_PASSWORD ?? "Password123!";

export async function signIn(page: Page, user = studioUser, password = studioPassword) {
  await page.goto("/");
  await page.locator("input[name=username], input[type=text]").first().fill(user);
  await page.locator("input[type=password]").first().fill(password);
  await page.locator("button[type=submit], button:has-text('Sign in')").first().click();
  await page.waitForLoadState("networkidle");
}

/** Starts a Test Run of the open workflow and returns its run id. */
export async function startTestRun(page: Page) {
  await page.getByRole("button", { name: "Test Run", exact: true }).click();
  await page.getByRole("button", { name: "Start Test Run", exact: true }).click();
  const runLink = page.locator("text=RUN / INSTANCE").locator("xpath=following-sibling::*[1]");
  await expect(runLink).not.toHaveText("", { timeout: 30_000 });
  const runId = (await runLink.innerText()).trim();
  expect(runId).toMatch(/^\S+$/);
  return runId;
}

/** Axe on one part of the page at 1200 and 390 px; serious and critical violations fail. The size is restored after. */
export async function expectAccessible(page: Page, selector: string) {
  const original = page.viewportSize();
  for (const width of [1200, 390]) {
    await page.setViewportSize({ width, height: 900 });
    await expect(page.locator(selector).first()).toBeVisible();
    await page.addScriptTag({ content: axe.source });
    const violations = await page.evaluate(async scope => {
      const result = await (window as unknown as Window & {
        axe: {
          run: (root: Element, options: object) => Promise<{
            violations: Array<{ id: string; impact: string | null; help: string; nodes: Array<{ target: unknown[]; failureSummary?: string }> }>;
          }>;
        };
      }).axe.run(document.querySelector(scope)!, { resultTypes: ["violations"] });
      return result.violations
        .filter(violation => violation.impact === "critical" || violation.impact === "serious")
        .map(violation => `${violation.id}: ${violation.help} (${violation.nodes.map(node => `${node.target.join(" ")}: ${node.failureSummary ?? ""}`).join("; ")})`);
    }, selector);
    expect(violations, `${selector} at ${width}px`).toEqual([]);
  }
  if (original) await page.setViewportSize(original);
}
