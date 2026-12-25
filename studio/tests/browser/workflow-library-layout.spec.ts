import { expect, test, type Page } from "@playwright/test";

async function open(page: Page, screen: string, width: number, extra = "") {
  await page.setViewportSize({ width, height: 960 });
  await page.goto(`/studio-look.html?screen=${screen}&visual-study=1${extra}`);
}

test.describe("definitions table width", () => {
  // UTC gives the fixture a 12-hour time with two digits, the widest one-line date.
  test.use({ timezoneId: "UTC" });
  test("fits beside the page list at 1440px", async ({ page }) => {
    await open(page, "list", 1440, "&saved-version=1");
    const boundary = page.getByRole("region", { name: "Workflow definitions table", exact: true });
    await expect(boundary.getByText("Oct 20, 2026, 12:00:00 AM UTC+00:00", { exact: true }).first()).toBeVisible();
    const overflow = () => boundary.evaluate(element => element.scrollWidth - element.clientWidth);
    await expect.poll(overflow).toBeLessThanOrEqual(1);
    // Reading why a version is a draft must not widen the table.
    await boundary.locator(".wf-definition-draft-details > summary").first().click();
    await expect(boundary.locator(".wf-definition-draft-copy").first()).toBeVisible();
    await expect.poll(overflow).toBeLessThanOrEqual(1);
  });
});

test("keeps workflow headings inside their tracks at desktop and narrow widths", async ({ page }) => {
  await open(page, "list", 1280, "&saved-version=1");
  const table = page.getByRole("table", { name: "Workflow definitions", exact: true });
  await expect(table).toBeVisible();
  const row = table.getByRole("row").nth(1);
  const latest = row.locator(".wf-definition-version").first();
  await expect(latest.locator(".wf-definition-version-number")).toHaveText("1.0.0");
  await page.evaluate(() => document.fonts.ready);
  for (const width of [1280, 1440, 320]) {
    await page.setViewportSize({ width, height: 960 });
    const versionCenters = await latest.evaluate(element => [...element.children].map(child => {
      const box = child.getBoundingClientRect();
      return box.y + box.height / 2;
    }));
    expect(versionCenters).toHaveLength(2);
    expect(Math.abs(versionCenters[0] - versionCenters[1])).toBeLessThanOrEqual(1);
    const overflowing = await table.getByRole("columnheader").evaluateAll(headers => headers.flatMap(header => {
      const label = header.textContent?.trim();
      if (!label) return [];
      const range = document.createRange();
      range.selectNodeContents(header);
      const text = range.getBoundingClientRect();
      const cell = header.getBoundingClientRect();
      return text.left < cell.left - 1 || text.right > cell.right + 1 ? [{ label, textLeft: text.left, textRight: text.right, cellLeft: cell.left, cellRight: cell.right }] : [];
    }));
    expect(overflowing, `headings at ${width}px`).toEqual([]);
    expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth + 1)).toBe(true);
  }
});

test("keeps long folder trees beside the full library view", async ({ page }, testInfo) => {
  const navigation = page.getByRole("complementary", { name: "Workflow folders", exact: true });
  for (const treeHeight of ["short", "tall"]) {
    await open(page, "library", 1440, `&folder-layout=1${treeHeight === "tall" ? "&tall-folders=1" : ""}`);
    const folder = navigation.locator('[data-folder-id="finance"]');
    await folder.focus();
    await folder.press("ArrowRight");
    const child = navigation.locator('[data-folder-id="layout-child"]');
    await expect(child).toBeVisible();
    await folder.press("ArrowRight");
    await expect(child).toBeFocused();
    const table = page.getByRole("region", { name: "Workflow definitions table", exact: true });
    await expect(table).toBeVisible();
    for (const width of [1440, 1280]) {
      await page.setViewportSize({ width, height: 960 });
      for (const filtersOpen of [false, true]) {
        if (filtersOpen) await page.getByRole("button", { name: "Filters", exact: true }).click();
        const bounds = await navigation.boundingBox();
        const tableBounds = await table.boundingBox();
        expect(tableBounds!.x).toBeGreaterThanOrEqual(bounds!.x + bounds!.width);
        const controls = await page.locator(".wf-library-toolbar").boundingBox();
        expect(Math.abs(controls!.x - tableBounds!.x)).toBeLessThanOrEqual(1);
        expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth + 1)).toBe(true);
        if (filtersOpen) await page.getByRole("button", { name: "Filters", exact: true }).click();
      }
      for (const row of [folder.locator(":scope > .wf-folder-tree-folder"), child.locator(":scope > .wf-folder-tree-folder")]) {
        expect((await row.boundingBox())!.height).toBeLessThanOrEqual(34);
        await expect(row.locator(".wf-folder-expand")).toHaveCSS("background-color", "rgba(0, 0, 0, 0)");
      }
      const folderBounds = await navigation.boundingBox();
      for (const row of await navigation.locator(".wf-folder-tree-row").all()) {
        const bounds = await row.boundingBox();
        expect(bounds!.x + bounds!.width).toBeLessThanOrEqual(folderBounds!.x + folderBounds!.width);
      }
      const label = folder.locator(".wf-folder-tree-label").first();
      await expect(label).toHaveAttribute("title", "Customer operations and international support");
      await expect(label).toHaveText("Customer operations and international support");
      await page.screenshot({ path: testInfo.outputPath(`${treeHeight}-folder-layout-${width}.png`), fullPage: true });
    }
  }
  await page.setViewportSize({ width: 320, height: 960 });
  await expect(navigation).toBeHidden();
  await page.getByRole("button", { name: "Folders", exact: true }).click();
  const drawer = page.getByRole("dialog", { name: "Workflow folders", exact: true });
  await expect(drawer).toBeVisible();
  await expect(drawer.locator('[data-folder-id="layout-child"]')).toBeVisible();
  expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth + 1)).toBe(true);
});

test("the supported sixteen folder levels retain bounded labels and tree semantics", async ({ page }, testInfo) => {
  await open(page, "library", 1440, "&folder-layout=1&deep-folders=1");
  const navigation = page.getByRole("complementary", { name: "Workflow folders", exact: true });
  const id = (depth: number) => depth === 0 ? "finance" : depth === 1 ? "layout-child" : `layout-depth-${depth}`;
  for (let depth = 0; depth < 15; depth++) {
    const parent = navigation.locator(`[data-folder-id="${id(depth)}"]`);
    await parent.focus();
    await parent.press("ArrowRight");
    await expect(navigation.locator(`[data-folder-id="${id(depth + 1)}"]`)).toBeVisible();
  }
  await expect(navigation.getByRole("treeitem")).toHaveCount(18);
  const checkBounds = async (container: import("@playwright/test").Locator) => {
    const boundary = await container.boundingBox();
    for (const row of await container.locator(".wf-folder-tree-row").all()) {
      const bounds = await row.boundingBox();
      expect(bounds!.x + bounds!.width).toBeLessThanOrEqual(boundary!.x + boundary!.width);
      expect(bounds!.height).toBeLessThanOrEqual(34);
    }
    for (const label of await container.locator(".wf-folder-tree-label").all()) {
      await expect(label).toBeVisible();
      expect((await label.boundingBox())!.width).toBeGreaterThanOrEqual(40);
    }
  };
  await checkBounds(navigation);
  await page.screenshot({ path: testInfo.outputPath("deep-folders-1440.png"), fullPage: true });
  await page.setViewportSize({ width: 320, height: 960 });
  await page.getByRole("button", { name: "Folders", exact: true }).click();
  const drawer = page.getByRole("dialog", { name: "Workflow folders", exact: true });
  await expect(drawer.getByRole("treeitem")).toHaveCount(18);
  await checkBounds(drawer);
});

test("keeps library fields and buttons aligned beside folders", async ({ page }, testInfo) => {
  await page.addInitScript(() => localStorage.setItem("elsa-studio-theme-mode", "dark"));
  await open(page, "library", 1440, "&folder-layout=1");
  const controls = page.getByRole("region", { name: "Workflow library organization", exact: true });
  const table = page.getByRole("region", { name: "Workflow definitions table", exact: true });
  await expect(table).toBeVisible();
  for (const width of [1440, 1329]) {
    await page.setViewportSize({ width, height: 960 });
    const sort = await controls.getByLabel("Sort workflows", { exact: true }).boundingBox();
    for (const button of ["Favorites", "Filters"].map(name => controls.getByRole("button", { name, exact: true }))) {
      const bounds = await button.boundingBox();
      expect(Math.abs(bounds!.y + bounds!.height / 2 - sort!.y - sort!.height / 2)).toBeLessThanOrEqual(1);
    }
    const view = await controls.getByLabel("Saved workflow view", { exact: true }).boundingBox();
    for (const name of ["Save view", "Manage tags"]) {
      const bounds = await controls.getByRole(name === "Manage tags" ? "link" : "button", { name, exact: true }).boundingBox();
      expect(Math.abs(bounds!.y + bounds!.height / 2 - view!.y - view!.height / 2)).toBeLessThanOrEqual(1);
    }
    const navigation = await page.getByRole("complementary", { name: "Workflow folders", exact: true }).boundingBox();
    expect((await table.boundingBox())!.x).toBeGreaterThanOrEqual(navigation!.x + navigation!.width);
    expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth + 1)).toBe(true);
  }
  await page.screenshot({ path: testInfo.outputPath("folders-1329.png"), fullPage: true });
});

test("a host without folders keeps workflow and Recycle bin navigation", async ({ page }) => {
  await open(page, "library", 1440, "&folders=unavailable");
  const table = page.getByRole("region", { name: "Workflow definitions table", exact: true });
  await expect(table).toBeVisible();
  const navigation = page.getByRole("complementary", { name: "Workflows", exact: true });
  await expect(navigation).toBeVisible();
  await expect(navigation.getByRole("treeitem", { name: "All workflows", exact: true })).toBeVisible();
  await expect(navigation.getByRole("treeitem")).toHaveCount(1);
  await expect(navigation.getByRole("button", { name: "Recycle bin", exact: true })).toBeVisible();
  await expect(page.getByRole("button", { name: "Folders", exact: true })).toHaveCount(0);
  await expect(page.getByRole("searchbox", { name: "Search all workflows", exact: true })).toBeVisible();
  await expect(page.getByRole("region", { name: "Workflow library organization", exact: true })).toBeVisible();
  const navigationBounds = await navigation.boundingBox();
  const bounds = await table.boundingBox();
  expect(bounds!.x).toBeGreaterThanOrEqual(navigationBounds!.x + navigationBounds!.width);
  expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth + 1)).toBe(true);

  await page.setViewportSize({ width: 430, height: 760 });
  await page.getByRole("button", { name: "Workflows", exact: true }).click();
  const drawer = page.getByRole("dialog", { name: "Workflows", exact: true });
  await expect(drawer.getByRole("button", { name: "Recycle bin", exact: true })).toBeVisible();
  await drawer.getByRole("button", { name: "Recycle bin", exact: true }).click();
  await expect(drawer).toHaveCount(0);
  expect(new URL(page.url()).searchParams.get("state")).toBe("deleted");
});

for (const width of [320, 1440]) test(`integrates folders, tags, favorites and saved views at ${width}px`, async ({ page }, testInfo) => {
  await open(page, "library", width);
  const payment = page.getByRole("row", { name: "Open workflow definition Collect overdue payment", exact: true });
  await expect(payment).toBeVisible();
  await payment.getByRole("button", { name: "Actions for Collect overdue payment", exact: true }).click();
  await page.getByRole("menuitem", { name: "Edit tags…", exact: true }).click();
  const organize = page.getByRole("dialog", { name: "Tags for Collect overdue payment", exact: true });
  await expect(organize.getByRole("button", { name: "Remove Owning team: Billing", exact: true })).toBeVisible();
  await organize.getByRole("combobox", { name: "Tags", exact: true }).fill("Critical");
  await organize.getByRole("option", { name: "Critical", exact: true }).click();
  await expect(organize.getByRole("button", { name: "Save tags", exact: true })).toBeEnabled();
  await page.screenshot({ path: testInfo.outputPath(`organization-${width}.png`), fullPage: true });
  await organize.getByRole("button", { name: "Save tags", exact: true }).click();
  await expect(organize).toBeHidden();
  await page.getByRole("button", { name: "Filters", exact: true }).click();
  await page.getByRole("button", { name: "Add tag filter", exact: true }).click();
  await page.getByRole("checkbox", { name: "Tags", exact: true }).check();
  await page.getByRole("checkbox", { name: "Location", exact: true }).check();
  await page.getByRole("button", { name: "Save view", exact: true }).click();
  const save = page.getByRole("dialog", { name: "Save workflow view", exact: true });
  await save.getByRole("textbox", { name: "View name", exact: true }).fill("Critical workflows");
  await save.getByRole("checkbox", { name: "Share within this tenant", exact: true }).check();
  await save.getByRole("button", { name: "Save as new view", exact: true }).click();
  await expect(save).toBeHidden();
  await page.getByRole("combobox", { name: "Saved workflow view", exact: true }).selectOption({ label: "Critical workflows · Shared" });
  await expect(page).toHaveURL(/view=view-/);
  await expect(page.getByRole("columnheader", { name: "Tags", exact: true })).toBeVisible();
  await expect(page.getByRole("columnheader", { name: "Location", exact: true })).toBeVisible();
  const boundary = (await page.getByRole("region", { name: "Workflow definitions table", exact: true }).boundingBox())!;
  const actions = (await payment.getByRole("button", { name: "Actions for Collect overdue payment", exact: true }).boundingBox())!;
  expect(actions.x + actions.width).toBeLessThanOrEqual(boundary.x + boundary.width + 1);
  await payment.getByRole("button", { name: "Actions for Collect overdue payment", exact: true }).click();
  await page.getByRole("menuitem", { name: "Add to favorites", exact: true }).click();
  await page.getByRole("button", { name: "Favorites", exact: true }).click();
  await expect(payment).toBeVisible();
  expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth + 1)).toBe(true);
  await page.screenshot({ path: testInfo.outputPath(`library-${width}.png`), fullPage: true });
});
