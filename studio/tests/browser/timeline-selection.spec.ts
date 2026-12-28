import { expect, test } from "@playwright/test";
import { openRunEvents } from "./executionDetails";

// Goal/reference: browse the run timeline shown in the owner's screenshot and return to it from Activity.
// Cover repeated selection, keyboard focus, explicit details navigation, and narrow/light/dark layouts.
// These fixture-backed checks support interaction acceptance; composed-host acceptance is separate.
for (const theme of ["light", "dark"]) for (const width of [390, 1440]) {
  test(`timeline selection retains its tab and exact occurrence (${theme}, ${width}px)`, async ({ page }) => {
    await page.setViewportSize({ width, height: 1000 });
    await page.goto(`/?mode=activity-duplicate-editor&host=instance&run-canvas=repeated&timeline-entries&theme=${theme}`);
    const panel = page.getByLabel("Run details panel", { exact: true });
    const timeline = await openRunEvents(page);
    const entries = timeline.getByRole("list", { name: "Run history events", exact: true }).getByRole("button").filter({ hasText: "Notify buyer" });
    await expect(entries).toHaveCount(10);
    const selectedEntry = entries.nth(3);
    await entries.first().click();
    await expect(entries.first()).toHaveAttribute("aria-pressed", "true");
    await selectedEntry.focus();
    await selectedEntry.press("Enter");
    await expect(selectedEntry).toBeFocused();
    await expect(entries.first()).toHaveAttribute("aria-pressed", "false");
    await expect(selectedEntry).toHaveAttribute("aria-pressed", "true");
    await page.screenshot({ path: test.info().outputPath("timeline-selection.png"), fullPage: true });

    await panel.getByRole("button", { name: "Inspect owning execution →", exact: true }).click();
    await panel.getByRole("tab", { name: "Overview", exact: true }).click();
    const technical = panel.locator(".wf-activity-execution-details");
    await technical.locator("summary").click();
    await expect(technical.getByLabel("Activity Execution ID: activity-exec-write-one-4", { exact: true })).toBeVisible();
    await expect(selectedEntry).toHaveAttribute("aria-pressed", "false");
    // Each layout has one way back, and each must restore the selection without the other.
    const wayBack = width === 390
      ? page.getByRole("tab", { name: "Timeline", exact: true })
      : page.getByRole("button", { name: "Events", exact: true });
    await wayBack.click();
    await expect(selectedEntry).toHaveAttribute("aria-pressed", "true");
  });
}

test.describe("event times", () => {
  test.use({ locale: "en-CA", timezoneId: "UTC" });
  for (const width of [390, 1440]) test(`a long 12-hour time stays on one line at ${width}px`, async ({ page }) => {
    await page.setViewportSize({ width, height: 1000 });
    await page.goto("/?mode=activity-duplicate-editor&host=instance&run-canvas=repeated&timeline-entries");
    const time = (await openRunEvents(page)).getByRole("list", { name: "Run history events", exact: true }).locator("time").first();
    await expect(time).toHaveText(/^10:00:00\sa\.m\.$/);
    const lines = await time.evaluate(element => {
      const text = document.createRange();
      text.selectNodeContents(element);
      return new Set([...text.getClientRects()].map(line => line.top)).size;
    });
    expect(lines).toBe(1);
  });
});

for (const width of [360, 1440]) test(`the panel of a run shows all its tab names at ${width}px`, async ({ page }) => {
  await page.setViewportSize({ width, height: 800 });
  await page.goto("/?mode=activity-duplicate-editor&host=instance&run-canvas=repeated&timeline-entries&run-variables&theme=light");
  const timeline = await openRunEvents(page);
  await timeline.getByRole("list", { name: "Run history events", exact: true }).getByRole("button").filter({ hasText: "Notify buyer" }).first().click();
  const tabs = page.getByRole("tablist", { name: "Run details tabs", exact: true });
  await expect(tabs.getByRole("tab")).toHaveText(["Activity", /^Issues/, "Variables", "Details"]);
  await tabs.getByRole("tab", { name: "Issues" }).locator("span").last().evaluate(label => { label.textContent = "Issues (12)"; });
  expect(await tabs.evaluate(list => list.scrollWidth - list.clientWidth)).toBe(0);
});
