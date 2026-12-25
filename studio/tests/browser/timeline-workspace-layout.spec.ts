import { expect, test, type Locator } from "@playwright/test";
import { openRunEvents } from "./executionDetails";

for (const width of [320, 900, 1440]) {
  test(`run history keeps the shared control height and keyboard behavior (${width}px)`, async ({ page }) => {
    await page.setViewportSize({ width, height: 1000 });
    await page.goto("/golden-runs.html?workbench-shell=1");
    await page.getByRole("button", { name: "Inspect workflow run run-01 · Billing workflow", exact: true }).click();
    const timeline = await openRunEvents(page);
    await timeline.getByRole("button", { name: "Filter events", exact: true }).click();
    const filterDialog = page.getByRole("dialog", { name: "Filter events", exact: true });
    const search = filterDialog.getByRole("searchbox", { name: "Search recorded events", exact: true });
    const submit = filterDialog.getByRole("button", { name: "Search", exact: true });
    const surfaces: Array<[string, Locator]> = [
      ["Search field", search.locator("xpath=ancestor::*[contains(concat(' ', normalize-space(@class), ' '), ' studio-form-control ')][1]")],
      ["Search surface", search.locator("..")],
      ...["History scope", "History detail", "History category"].map(name => [name, filterDialog.getByRole("combobox", { name, exact: true })] as [string, Locator]),
      ["Search button", submit]
    ];
    for (const [name, control] of surfaces) {
      await expect(control).toBeVisible();
      await expect.poll(() => control.evaluate(element =>
        Number.parseFloat(getComputedStyle(element).getPropertyValue("--studio-control-height"))),
      { message: `${name}: the shared control height is active` }).toBe(32);
      await expect.poll(() => control.evaluate(element =>
        element.getBoundingClientRect().height + 0.5 - Number.parseFloat(getComputedStyle(element).getPropertyValue("--studio-control-height"))),
      { message: `${name}: rendered height honors the public role` }).toBeGreaterThanOrEqual(0);
    }
    await search.focus();
    await page.keyboard.press("Tab");
    await expect(submit).toBeFocused();
    await expect(submit).toHaveCSS("outline-style", "solid");
    await expect(submit).toHaveCSS("outline-width", "2px");
    await page.keyboard.press("Shift+Tab");
    await expect(search).toBeFocused();
    await search.fill("bookmark");
    expect(new URL(page.url()).searchParams.get("historySearch")).toBeNull();
    await page.keyboard.press("Tab");
    await page.keyboard.press("Enter");
    await expect.poll(() => new URL(page.url()).searchParams.get("historySearch")).toBe("bookmark");
    await filterDialog.getByRole("button", { name: "Clear filters", exact: true }).press("Enter");
    await expect(search).toHaveValue("");
    await expect.poll(() => new URL(page.url()).searchParams.get("historySearch")).toBeNull();
    await page.keyboard.press("Escape");
    const live = timeline.getByRole("button", { name: "Pause live updates", exact: true });
    await live.press("Enter");
    await expect(timeline.getByRole("button", { name: "Resume live updates", exact: true })).toHaveAttribute("aria-pressed", "false");
    const follow = timeline.getByRole("button", { name: "Follow latest", exact: true });
    await follow.press("Enter");
    await expect(timeline.getByRole("button", { name: "Following latest", exact: true })).toHaveAttribute("aria-pressed", "true");
    await expect(timeline.getByRole("button", { name: "Resume live updates", exact: true })).toHaveAttribute("aria-pressed", "false");
    await expect.poll(() => page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true);
    await page.screenshot({ path: test.info().outputPath("run-history.png"), fullPage: true });
  });
}


for (const width of [320, 1440]) {
  test(`Timeline respects the public typography scale (${width}px)`, async ({ page }) => {
    await page.setViewportSize({ width, height: 1000 });
    await page.goto("/?mode=activity-duplicate-editor&host=instance&run-canvas=repeated&timeline-entries&theme=light");
    const timeline = await openRunEvents(page);
    await page.evaluate(() => {
      document.documentElement.style.setProperty("--studio-label-size", "19px");
      document.documentElement.style.setProperty("--studio-body-size", "21px");
    });
    await page.evaluate(() => {
      document.documentElement.style.setProperty("--studio-focus", "rgb(1, 80, 240)");
      document.documentElement.style.setProperty("--studio-selection-mark", "rgb(230, 50, 0)");
    });
    const filterButton = timeline.getByRole("button", { name: "Filter events", exact: true });
    await filterButton.focus();
    await page.keyboard.press("Tab");
    await page.keyboard.press("Shift+Tab");
    await expect(filterButton).toBeFocused();
    await expect(filterButton).toHaveCSS("outline-color", "rgb(1, 80, 240)");
    await expect(timeline.locator(".wf-history-embedded-label")).toHaveCSS("font-size", "19px");
    await expect(timeline.locator(".wf-history-footer .wf-history-count").first()).toHaveCSS("font-size", "19px");
    await expect(timeline.locator(".wf-history-event-body strong").first()).toHaveCSS("font-size", "21px");
    await expect.poll(() => timeline.evaluate(element => element.scrollWidth <= element.clientWidth + 1)).toBe(true);
    await page.screenshot({ path: test.info().outputPath("timeline-typography.png"), fullPage: true });
  });
}
