import { expect, test } from "@playwright/test";
import { isFieldUnobscured } from "../visibleContent";

test("a tag with values is created, then retired under the same identity", async ({ page }) => {
  await page.goto("/workflows/tags?mode=workflow-library");
  await page.getByRole("button", { name: "New tag", exact: true }).click();
  await page.getByRole("textbox", { name: "Name", exact: true }).fill("Region");
  await page.getByRole("combobox", { name: "Kind" }).selectOption("controlled");
  await page.getByRole("combobox", { name: "Values allowed" }).selectOption("multiple");
  await page.getByRole("button", { name: "Add value" }).click();
  await expect(page.getByRole("textbox", { name: "Value 1" })).toBeFocused();
  await page.keyboard.type("Europe");
  await page.keyboard.press("Enter");
  await expect(page.getByRole("heading", { name: "Region", exact: true })).toBeVisible();
  await expect(page.getByRole("combobox", { name: "Kind" })).toBeDisabled();
  await page.getByRole("checkbox", { name: "Retire this tag" }).check();
  await page.getByRole("button", { name: "Save", exact: true }).click();
  await expect(page.locator(".studio-detail-page > header")).toContainText("Retired");
  const writes = await page.evaluate(() => (window as unknown as Window & { workflowLibraryRequests: { method: string; url: string; body?: unknown }[] }).workflowLibraryRequests.filter(request => request.method === "POST" || request.method === "PUT"));
  expect(writes).toHaveLength(2);
  expect(writes[0].body).toMatchObject({ values: [{ id: "", name: "Europe" }] });
  expect(writes[1].body).toMatchObject({ deprecated: true, revision: "1", values: [{ id: expect.stringMatching(/^value-/), name: "Europe" }] });
});

for (const theme of ["light", "dark"]) for (const width of [320, 1440]) {
  test(`tag collection and edit pages support keyboard navigation (${theme}, ${width}px)`, async ({ page }, testInfo) => {
    await page.setViewportSize({ width, height: 900 });
    await page.goto(`/workflows/tags?mode=workflow-library&theme=${theme}`);
    await expect(page.getByRole("heading", { name: "Workflow tags", exact: true })).toBeVisible();
    await expect(page.getByRole("table", { name: "Workflow tags", exact: true })).toBeVisible();
    const listBreadcrumbs = page.getByRole("navigation", { name: "Breadcrumb" });
    await expect(listBreadcrumbs.getByRole("link", { name: "Definitions", exact: true })).toHaveAttribute("href", /workflows\/definitions/);
    await expect(listBreadcrumbs.locator('[aria-current="page"]')).toHaveText("Workflow tags");
    await expect(page.getByRole("dialog")).toHaveCount(0);
    expect(await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth)).toBe(true);
    await page.screenshot({ path: testInfo.outputPath(`tags-list-${theme}-${width}.png`), fullPage: true });
    const tag = page.getByRole("link", { name: "Owning team", exact: true });
    await tag.focus();
    await page.keyboard.press("Enter");
    await expect(page).toHaveURL(/\/workflows\/tags\/team/);
    await expect(page.getByRole("textbox", { name: "Name", exact: true })).toHaveValue("Owning team");
    await expect(page.getByRole("button", { name: "Save", exact: true })).toBeInViewport();
    const editBreadcrumbs = page.getByRole("navigation", { name: "Breadcrumb" });
    await expect(editBreadcrumbs.getByRole("link", { name: "Definitions", exact: true })).toBeVisible();
    await expect(editBreadcrumbs.getByRole("link", { name: "Workflow tags", exact: true })).toBeVisible();
    await expect(editBreadcrumbs.locator('[aria-current="page"]')).toHaveText("Owning team");
    expect(await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth)).toBe(true);
    await page.screenshot({ path: testInfo.outputPath(`tags-edit-${theme}-${width}.png`), fullPage: true });
    const tagsLink = editBreadcrumbs.getByRole("link", { name: "Workflow tags", exact: true });
    await tagsLink.focus();
    await page.keyboard.press("Enter");
    await expect(page.getByRole("link", { name: "Owning team", exact: true })).toBeVisible();
    const definitionsLink = page.getByRole("navigation", { name: "Breadcrumb" }).getByRole("link", { name: "Definitions", exact: true });
    await definitionsLink.focus();
    await page.keyboard.press("Enter");
    await expect(page.getByRole("heading", { name: "Workflow definitions", exact: true })).toBeVisible();
  });
}

for (const [width, height] of [[390, 844], [1440, 700]]) {
  test(`the error of an invalid value stays clear of the save bar (${width}px)`, async ({ page }) => {
    await page.setViewportSize({ width, height });
    await page.goto("/workflows/tags?mode=workflow-library");
    await page.getByRole("button", { name: "New tag", exact: true }).click();
    await page.getByRole("textbox", { name: "Name", exact: true }).fill("Region");
    await page.getByRole("combobox", { name: "Kind" }).selectOption("controlled");
    for (let value = 1; value <= 12; value++) {
      await page.getByRole("button", { name: "Add value" }).click();
      if (value !== 8) await page.getByRole("textbox", { name: `Value ${value}`, exact: true }).fill("Europe");
    }
    const invalid = page.getByRole("textbox", { name: "Value 8", exact: true });
    // In view, right above the bar: the browser then sees no reason to scroll when the field gets the focus.
    const placeAboveSaveBar = () => invalid.evaluate(element => {
      const gap = document.querySelector(".studio-save-bar")!.getBoundingClientRect().top - element.getBoundingClientRect().bottom;
      for (let parent = element.parentElement; parent; parent = parent.parentElement) {
        const top = parent.scrollTop;
        parent.scrollTop -= gap - 4;
        if (parent.scrollTop !== top) return;
      }
    });

    await placeAboveSaveBar();
    await page.getByRole("button", { name: "Save", exact: true }).click();
    await expect(invalid).toBeFocused();
    await expect(page.getByText("Enter a name.", { exact: true })).toBeVisible();
    await expect.poll(() => invalid.evaluate(isFieldUnobscured)).toBe(true);

    await page.getByRole("button", { name: "Remove value 7", exact: true }).focus();
    await placeAboveSaveBar();
    await page.keyboard.press("Tab");
    await expect(invalid).toBeFocused();
    await expect.poll(() => invalid.evaluate(isFieldUnobscured)).toBe(true);
  });
}
