import { expect, test } from "@playwright/test";

test("catalog management creates controlled values and retires their stable tag identity", async ({ page }) => {
  await page.goto("/workflows/tags?mode=workflow-library");
  await page.getByRole("button", { name: "New tag", exact: true }).click();
  const dialog = page.locator(".wf-tag-page");
  await dialog.getByRole("textbox", { name: "Tag name", exact: true }).fill("Region");
  await dialog.getByRole("combobox", { name: "Tag kind" }).selectOption("controlled");
  await dialog.getByRole("combobox", { name: "Tag cardinality" }).selectOption("multiple");
  await dialog.getByRole("button", { name: "Add controlled value" }).click();
  await dialog.getByRole("textbox", { name: "Value name 1" }).fill("Europe");
  await dialog.getByRole("button", { name: "Create", exact: true }).click();
  await expect(dialog.getByRole("heading", { name: "Edit workflow tag", exact: true })).toBeVisible();
  await expect(dialog.getByRole("combobox", { name: "Tag kind" })).toBeDisabled();
  const retirement = dialog.getByRole("checkbox", { name: "Retire this tag" });
  await retirement.check();
  const save = dialog.getByRole("button", { name: "Save tag", exact: true });
  // Settle the form scroll before comparing the focused and blurred checkbox.
  await save.scrollIntoViewIfNeeded();
  await expect(retirement).toBeFocused();
  const focusedBounds = await retirement.boundingBox();
  expect(focusedBounds).not.toBeNull();
  await save.click();
  await expect(save).toBeEnabled();
  await expect(retirement).not.toBeFocused();
  await expect(retirement).toBeChecked();
  expect(await retirement.boundingBox()).toEqual(focusedBounds);
  await expect.poll(() => page.evaluate(() => (window as unknown as { workflowLibraryRequests: { method: string }[] }).workflowLibraryRequests.filter(request => request.method === "PUT").length)).toBe(1);
  const writes = await page.evaluate(() => (window as unknown as Window & { workflowLibraryRequests: { method: string; url: string; body?: unknown }[] }).workflowLibraryRequests.filter(request => request.method === "POST" || request.method === "PUT"));
  expect(writes[0].body).toMatchObject({ values: [{ id: "", name: "Europe" }] });
  expect(writes[1].body).toMatchObject({ deprecated: true, revision: "1", values: [{ id: expect.stringMatching(/^value-/), name: "Europe" }] });
});

test("catalog management preserves existing server identities when adding controlled values", async ({ page }) => {
  await page.goto("/workflows/tags?mode=workflow-library");
  await page.getByRole("link", { name: "Owning team", exact: true }).click();
  const dialog = page.locator(".wf-tag-page");
  await dialog.getByRole("button", { name: "Add controlled value" }).click();
  await dialog.getByRole("textbox", { name: "Value name 3" }).fill("Operations");
  await dialog.getByRole("button", { name: "Save tag", exact: true }).click();
  await expect(dialog.getByRole("button", { name: "Save tag", exact: true })).toBeEnabled();
  const write = await page.evaluate(() => (window as unknown as { workflowLibraryRequests: { method: string; url: string; body?: unknown }[] }).workflowLibraryRequests.find(request => request.method === "PUT" && request.url.endsWith("/tags/team")));
  expect(write?.body).toMatchObject({ revision: "1", values: [{ id: "value-billing", name: "Billing" }, { id: "value-support", name: "Support" }, { id: "", name: "Operations" }] });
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
    await expect(page.getByRole("textbox", { name: "Tag name", exact: true })).toHaveValue("Owning team");
    await expect(page.getByRole("combobox", { name: "Tag to manage", exact: true })).toHaveCount(0);
    await expect(page.getByRole("button", { name: "Save tag", exact: true })).toBeVisible();
    await expect(page.getByRole("button", { name: "Cancel", exact: true })).toBeVisible();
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
