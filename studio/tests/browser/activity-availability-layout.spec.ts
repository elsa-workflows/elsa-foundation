import { expect, test, type Page } from "@playwright/test";

async function open(page: Page, mode: string, width: number, parameters: string) {
  await page.setViewportSize({ width, height: 900 });
  await page.addInitScript(mode => localStorage.setItem("elsa-studio-theme-mode", mode), mode);
  await page.goto(`/studio-shell.html?screen=availability&bottom-panel${parameters}`);
  await expect(page.getByRole("heading", { name: "Activity availability", exact: true })).toBeVisible();
}

// A row says why an activity is unavailable however narrow the page, and the page never scrolls sideways (#6407).
const blocked = [
  ["Wait For Approval", "This activity waits before it finishes, which this host does not run for installed activities yet."],
  ["Send Approval Reminder Email", "This activity takes child activities (a structure input), which this host does not run for installed activities yet."]
] as const;

for (const width of [320, 390, 1440]) for (const mode of ["light", "dark"]) {
  test(`shows blocked activities and their reasons whole at ${width}px in ${mode}`, async ({ page }) => {
    await open(page, mode, width, "&short&installed");
    await page.getByRole("searchbox", { name: "Search activities" }).fill("Approval");
    for (const [name, reason] of blocked) {
      await expect(page.getByRole("checkbox", { name, exact: true })).toBeDisabled();
      const text = page.getByText(reason, { exact: true });
      await text.scrollIntoViewIfNeeded();
      const hidden = await text.evaluate(element => [element.scrollWidth - element.clientWidth, element.scrollHeight - element.clientHeight]);
      expect(Math.max(...hidden), `${name}: the reason isn't cut short`).toBeLessThanOrEqual(0);
    }
    expect(await page.locator(".content").evaluate(element => element.scrollWidth - element.clientWidth)).toBeLessThanOrEqual(0);
  });
}

test("cuts a long description short until its details are open", async ({ page }) => {
  await open(page, "light", 390, "&short");
  const description = page.getByText(/^A long description/);
  const isCut = () => description.evaluate(element => element.scrollHeight > element.clientHeight);
  expect(await isCut()).toBe(true);
  await page.getByRole("button", { name: "Details of Fixture activity 002", exact: true }).click();
  expect(await isCut()).toBe(false);
});

test("keeps Save in view on a long page, with nothing showing below it", async ({ page }) => {
  await open(page, "light", 1440, "");
  await page.getByRole("checkbox", { name: "Fixture activity 002", exact: true }).uncheck();
  const save = page.getByRole("button", { name: "Save", exact: true });
  await expect(save).toBeInViewport();
  const gap = await save.evaluate(button => button.closest(".content")!.getBoundingClientRect().bottom - button.closest("footer")!.getBoundingClientRect().bottom);
  expect(Math.abs(gap)).toBeLessThan(1);
});
