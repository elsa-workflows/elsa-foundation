import { expect, test } from "@playwright/test";

const url = "/studio-look.html?screen=logs-panel";

test("a column follows the pointer, is remembered and resets on a double-click", async ({ page }) => {
  await page.setViewportSize({ width: 1280, height: 800 });
  await page.goto(url);
  const table = page.getByRole("table", { name: "Structured logs", exact: true });
  const header = table.getByRole("columnheader", { name: "Category", exact: true });
  const cell = table.getByRole("row").nth(1).getByRole("cell").nth(3);
  const handle = table.getByRole("separator", { name: "Resize Category column" });
  const width = async () => (await header.boundingBox())!.width;
  const original = await width();

  const box = (await handle.boundingBox())!;
  await page.mouse.move(box.x + 5, box.y + 10);
  await page.mouse.down();
  await page.mouse.move(box.x + 125, box.y + 60, { steps: 4 });
  await page.mouse.up();
  expect(await width()).toBeCloseTo(original + 120, 0);
  expect((await cell.boundingBox())!.width).toBeCloseTo(original + 120, 0);
  expect((await cell.boundingBox())!.x).toBeCloseTo((await header.boundingBox())!.x, 0);

  await page.reload();
  await expect.poll(width).toBeCloseTo(original + 120, 0);
  await handle.dblclick();
  await expect.poll(width).toBeCloseTo(original, 0);
});

test("wide columns scroll sideways inside the table and keep the message readable", async ({ page }) => {
  await page.setViewportSize({ width: 900, height: 700 });
  await page.goto(url);
  const table = page.getByRole("table", { name: "Structured logs", exact: true });
  const handle = table.getByRole("separator", { name: "Resize Category column" });
  await handle.press("End");
  await expect(handle, "the focused handle stays in view").toBeInViewport({ ratio: 1 });
  expect(await table.evaluate(element => element.scrollWidth - element.clientWidth)).toBeGreaterThan(300);
  expect((await table.getByRole("columnheader", { name: "Message" }).boundingBox())!.width).toBeGreaterThanOrEqual(200);
  const row = (await table.getByRole("row").nth(1).boundingBox())!;
  expect(row.width).toBeCloseTo((await table.getByRole("row").first().boundingBox())!.width, 0);
  expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(900);
});

test("the default columns fit a panel of 768px", async ({ page }) => {
  // The fixture puts the panel beside the navigation and inside page padding.
  await page.setViewportSize({ width: 880, height: 700 });
  await page.goto(url);
  const table = page.getByRole("table", { name: "Structured logs", exact: true });
  await expect(table).toBeVisible();
  expect((await table.boundingBox())!.width).toBe(768);
  expect(await table.evaluate(element => element.scrollWidth - element.clientWidth)).toBe(0);
});

for (const width of [360, 850]) test(`cards replace columns that don't fit (${width}px)`, async ({ page }) => {
  await page.setViewportSize({ width, height: 700 });
  await page.goto(url);
  await expect(page.getByRole("table", { name: "Structured logs", exact: true })).toBeVisible();
  await expect(page.getByRole("separator", { name: /Resize/ })).toHaveCount(0);
});
