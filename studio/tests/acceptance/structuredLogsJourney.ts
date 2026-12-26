import { expect, type Page, type TestInfo } from "@playwright/test";
import axe from "axe-core";

export async function structuredLogsJourney(page: Page, info: TestInfo, capture: (page: Page, info: TestInfo, name: string) => Promise<void>) {
  await page.goto("/diagnostics/structured-logs");
  await page.context().grantPermissions(["clipboard-read", "clipboard-write"], { origin: new URL(page.url()).origin });
  const table = page.getByRole("table", { name: "Structured logs", exact: true });
  const row = table.getByRole("row", { name: /Select Information structured log/ }).first();
  await expect(row).toBeVisible();
  await page.getByRole("button", { name: "Pause", exact: true }).click();
  const autoscroll = page.getByRole("button", { name: "Autoscroll", exact: true });
  if (await autoscroll.getAttribute("aria-pressed") === "true") await autoscroll.click();
  await expect(table.getByRole("columnheader")).toHaveCount(6);
  await expect(row.getByRole("cell")).toHaveCount(6);
  await row.scrollIntoViewIfNeeded();
  await capture(page, info, "logs-page");

  const message = await row.getByRole("cell").nth(4).innerText();
  const copy = row.getByRole("button", { name: /Copy structured log message/ });
  await copy.focus();
  await copy.press("Enter");
  await expect.poll(() => page.evaluate(() => navigator.clipboard.readText())).toBe(message);
  await expect(page.getByRole("complementary", { name: "Structured log details", exact: true })).toHaveCount(0);
  await row.focus();
  await row.press("Space");
  await expect(page.getByRole("complementary", { name: "Structured log details", exact: true })).toBeVisible();
  await capture(page, info, "logs-selected");
  await page.getByRole("button", { name: "Close structured log details", exact: true }).click();

  await page.getByRole("textbox", { name: "Filter by category", exact: true }).fill("no-match-structured-log-acceptance");
  const empty = table.getByRole("row").filter({ hasText: "No logs match these filters." });
  await expect(empty.getByRole("cell")).toHaveAttribute("aria-colspan", "6");
  await capture(page, info, "logs-empty");
  await page.addScriptTag({ content: axe.source });
  const violations = await table.evaluate(async element => {
    const result = await (window as unknown as Window & { axe: typeof axe }).axe.run(element, {
      runOnly: { type: "rule", values: ["aria-required-children", "aria-required-parent", "aria-valid-attr-value", "aria-prohibited-attr"] }
    });
    return result.violations.map(violation => violation.id);
  });
  expect(violations).toEqual([]);

  await page.getByRole("button", { name: "Expand bottom panel", exact: true }).click();
  const dock = page.getByRole("region", { name: "Bottom panel", exact: true });
  await dock.getByRole("tab", { name: "Structured Logs", exact: true }).click();
  const dockTable = dock.getByRole("table", { name: "Structured logs", exact: true });
  await expect(dockTable.getByRole("row", { name: /Select Information structured log/ }).first()).toBeVisible();
  await expect(dockTable.getByRole("columnheader")).toHaveCount(6);
  await expect(dockTable.getByRole("row", { name: /Select Information structured log/ }).first().getByRole("cell")).toHaveCount(6);
  const header = dock.locator(".studio-page-header");
  const heights = await header.locator(".studio-page-actions").evaluate(actions => [...actions.children].slice(1).map(control => {
    // The 1px border of a field runs through the middle of its label.
    const label = control.querySelector("legend")?.getBoundingClientRect();
    const { top, bottom } = control.getBoundingClientRect();
    const start = label ? label.top + label.height / 2 - .5 : top;
    return Math.round(bottom - start);
  }));
  expect(new Set(heights), "one height for buttons and fields").toEqual(new Set([32]));
  expect(await header.evaluate(element => parseFloat(getComputedStyle(element).paddingInlineStart))).toBeGreaterThanOrEqual(12);
  // A narrow dock shows cards, which have no columns to resize.
  const handle = dockTable.getByRole("separator", { name: "Resize Category column", exact: true });
  if (await handle.count() > 0) {
    const cell = dockTable.getByRole("row", { name: /Select Information structured log/ }).first().getByRole("cell").nth(3);
    const width = (await cell.boundingBox())!.width;
    await handle.focus();
    for (let step = 0; step < 5; step++) await handle.press("ArrowRight");
    await expect.poll(async () => Math.round((await cell.boundingBox())!.width - width)).toBe(40);
  } else expect(info.project.name, "a wide dock has columns to resize").toContain("narrow");
  await dock.getByRole("button", { name: "More structured log actions", exact: true }).click();
  const menu = page.locator(".studio-overflow-menu-popover");
  await expect(menu.getByRole("menuitem", { name: "Clear", exact: true })).toBeInViewport({ ratio: 1 });
  expect(await menu.evaluate(element => element.scrollHeight - element.clientHeight), "the menu fits without scrolling").toBe(0);
  await page.keyboard.press("Escape");
  await capture(page, info, "logs-dock");

  const appearance = await page.locator("html").getAttribute("data-theme-appearance");
  await page.locator(".user-menu-button").click();
  await page.getByRole("menuitemradio", { name: appearance === "dark" ? "Light" : "Dark", exact: true }).click();
  await expect(page.locator("html")).toHaveAttribute("data-theme-appearance", appearance === "dark" ? "light" : "dark");
  await capture(page, info, "logs-dock-switched");
}
