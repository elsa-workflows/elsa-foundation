import { expect, test, type Locator, type Page } from "@playwright/test";

const deepest = "International support and retention level 16";

for (const theme of ["light", "dark"]) for (const width of [320, 390, 1440]) {
  test(`the list, its filters and sixteen levels of folders fit the page (${theme}, ${width}px)`, async ({ page }, info) => {
    await page.setViewportSize({ width, height: 900 });
    await page.goto(`/?mode=workflow-library&theme=${theme}&folder-layout=1&deep-folders=1&folderId=layout-depth-15&includeDescendants=true&columns=tags,location`);
    const organize = page.getByRole("complementary", { name: "Organize" });
    if (width < 1440) {
      await expect(organize.getByRole("tree")).toBeHidden();
      await organize.getByRole("button", { name: `Organize: ${deepest}` }).click();
    }
    await expect(organize.getByRole("treeitem", { name: deepest })).toBeVisible();
    await page.getByRole("button", { name: /^Filters/ }).click();
    await expect.poll(() => overflow(page)).toBe(false);
    await page.screenshot({ path: info.outputPath("folders.png"), fullPage: true });

    await organize.getByRole("treeitem", { name: "All workflows" }).click();
    const payment = row(page, "Collect overdue payment");
    const name = payment.getByRole("link", { name: "Collect overdue payment" });
    await expect(name).toBeVisible();
    expect((await name.boundingBox())!.height, "the name fits on one line").toBeLessThan(30);
    await expect(payment.getByText("Published", { exact: true })).toBeVisible();
    await expect.poll(() => overflow(page)).toBe(false);
    if (width < 1440) await expect(organize.getByRole("tree")).toBeHidden();
    await page.screenshot({ path: info.outputPath("list.png"), fullPage: true });
  });
}

test("the Organize sidebar filters tags, Filters opens tag rules, and Columns adds a column", async ({ page }) => {
  await page.goto("/?mode=workflow-library");
  const organize = page.getByRole("complementary", { name: "Organize" });
  await expect(organize.getByRole("button", { name: "Manage tags", exact: true })).toBeVisible();
  await organize.getByRole("button", { name: "Rules", exact: true }).click();
  await expect(page.getByRole("button", { name: "Add tag condition" })).toBeVisible();

  await page.getByRole("button", { name: "Columns" }).click();
  await page.getByRole("menuitemcheckbox", { name: "Folder" }).click();
  await expect(page.getByRole("columnheader", { name: "Folder" })).toBeVisible();
  await page.keyboard.press("Escape");
  await expect(page.getByRole("button", { name: "Columns" })).toBeFocused();
});

test("tags, a saved view and favorites organize a workflow", async ({ page }) => {
  await page.goto("/?mode=workflow-library");
  await openMenu(page, "Collect overdue payment", "Edit tags");
  const tags = page.getByRole("dialog", { name: "Tags for Collect overdue payment" });
  await chooseTag(tags, "Critical");
  await tags.getByRole("button", { name: "Save tags" }).click();
  await expect(tags).toBeHidden();
  await expect(menuButton(page, "Collect overdue payment")).toBeFocused();

  await page.getByRole("button", { name: /^Filters/ }).click();
  await page.getByRole("button", { name: "Add tag condition" }).click();
  await expect(row(page, "Welcome new customer")).toHaveCount(0);
  await page.getByRole("button", { name: "Save view" }).click();
  const save = page.getByRole("dialog", { name: "Save view" });
  await expect(save.getByRole("textbox", { name: "Name" })).toBeFocused();
  await save.getByRole("textbox", { name: "Name" }).fill("Critical workflows");
  await save.getByRole("checkbox", { name: "Share with everyone in this tenant" }).check();
  await page.keyboard.press("Enter");
  await expect(save).toBeHidden();
  await expect(page.getByRole("button", { name: "Views: Critical workflows (shared)" })).toBeVisible();

  await openMenu(page, "Collect overdue payment", "Add to favorites");
  await expect(row(page, "Collect overdue payment").getByRole("img", { name: "Favorite" })).toBeVisible();
  await expect(menuButton(page, "Collect overdue payment")).toBeFocused();

  await page.getByRole("button", { name: "Manage", exact: true }).click();
  await page.getByRole("menuitem", { name: "Manage saved views", exact: true }).click();
  const saved = page.getByRole("row").filter({ hasText: "Critical workflows" });
  await expect(saved).toContainText("Everyone in this tenant");
  await saved.getByRole("button", { name: "Actions for Critical workflows" }).click();
  await page.getByRole("menuitem", { name: "Edit" }).click();
  const edit = page.getByRole("dialog", { name: "Edit saved view" });
  await edit.getByRole("textbox", { name: "Name" }).fill("Priority workflows");
  await edit.getByRole("button", { name: "Save" }).click();
  await page.getByRole("button", { name: "Actions for Priority workflows" }).click();
  await page.getByRole("menuitem", { name: "Delete" }).click();
  await page.getByRole("button", { name: "Delete", exact: true }).click();
  await expect(page.getByRole("heading", { name: "No saved views yet" })).toBeVisible();
});

test("a saved view with a long name stays inside a phone", async ({ page }) => {
  await page.setViewportSize({ width: 360, height: 900 });
  await page.goto("/?mode=workflow-library");
  const views = page.getByRole("button", { name: /^Views:/ });
  await views.click();
  await page.getByRole("menuitem", { name: "Save current view…" }).click();
  await page.getByLabel("Name", { exact: true }).fill("Deleted order workflows of the finance department");
  await page.getByRole("button", { name: "Save as new view" }).click();
  await expect(views).toHaveAccessibleName("Views: Deleted order workflows of the finance department");
  const box = (await views.boundingBox())!;
  expect(box.x + box.width).toBeLessThanOrEqual(360);
});

test("Saved views identify Definitions as their parent", async ({ page }) => {
  await page.goto("/workflows/views?mode=workflow-library");

  const breadcrumbs = page.getByRole("navigation", { name: "Breadcrumb", exact: true });
  const definitions = breadcrumbs.getByRole("link", { name: "Definitions", exact: true });
  await expect(definitions).toHaveAttribute("href", /workflows\/definitions/);
  await expect(breadcrumbs.locator('[aria-current="page"]')).toHaveText("Saved views");

  await definitions.focus();
  await page.keyboard.press("Enter");
  await expect(page.getByRole("heading", { name: "Workflow definitions", exact: true })).toBeVisible();
});

test("moving a workflow keeps the keyboard in the dialog and then in the list", async ({ page }) => {
  await page.setViewportSize({ width: 390, height: 420 });
  await page.goto("/?mode=workflow-library");
  await openMenu(page, "Collect overdue payment", "Move to folder");
  const move = page.getByRole("dialog", { name: "Move workflow definitions" });
  await expect(move.getByRole("radio", { name: "Unfiled" })).toBeFocused();
  await expect(move.getByRole("button", { name: "Move", exact: true })).toBeInViewport();
  await move.getByRole("button", { name: "Move", exact: true }).focus();
  await page.keyboard.press("Tab");
  await expect(move.getByRole("button", { name: "Close dialog" })).toBeFocused();
  await page.keyboard.press("Escape");
  await expect(move).toBeHidden();
  await expect(menuButton(page, "Collect overdue payment")).toBeFocused();

  await openMenu(page, "Collect overdue payment", "Move to folder");
  await move.getByRole("button", { name: "Move", exact: true }).click();
  await expect(move).toBeHidden();
  await expect(menuButton(page, "Collect overdue payment")).toBeFocused();
});

test("deleting the chosen workflows leaves the keyboard in the list", async ({ page }) => {
  await page.goto("/?mode=workflow-library");
  await page.getByRole("checkbox", { name: "Select Collect overdue payment" }).check();
  await page.getByRole("group", { name: "Selected workflows" }).getByRole("button", { name: "Delete" }).click();
  await page.getByRole("alertdialog").or(page.getByRole("dialog")).getByRole("button", { name: "Delete" }).click();
  await expect(row(page, "Collect overdue payment")).toHaveCount(0);
  await expect(page.getByRole("tabpanel", { name: "All", exact: true })).toBeFocused();
});

test("bulk edits name the workflows they change and keep mixed outcomes visible", async ({ page }) => {
  await page.setViewportSize({ width: 390, height: 780 });
  await page.goto("/?mode=workflow-library&bulk=partial&theme=dark");
  for (const name of ["Collect overdue payment", "Welcome new customer"]) await page.getByRole("checkbox", { name: `Select ${name}` }).check();
  await page.getByRole("button", { name: "Edit tags", exact: true }).click();
  const dialog = page.getByRole("dialog", { name: "Edit tags on 2 workflows" });
  await chooseTag(dialog, "Critical");
  await expect(dialog.getByRole("button", { name: "Apply tag changes" })).toHaveCount(0);
  await dialog.getByRole("button", { name: "Preview changes" }).click();
  await expect(dialog.getByRole("region", { name: "Bulk tag preview" })).toContainText("Collect overdue payment");
  await expect(dialog.getByRole("region", { name: "Bulk tag preview" })).toContainText("Welcome new customer");
  await dialog.getByRole("button", { name: "Apply tag changes" }).click();
  await expect(dialog.getByRole("status", { name: "Bulk tag results" })).toContainText("success");
  await expect(dialog.getByRole("status", { name: "Bulk tag results" })).toContainText("conflict");
  const box = await dialog.boundingBox();
  expect(box!.x).toBeGreaterThanOrEqual(0); expect(box!.x + box!.width).toBeLessThanOrEqual(390);
  expect(box!.y).toBeGreaterThanOrEqual(0); expect(box!.y + box!.height).toBeLessThanOrEqual(780);
  await dialog.getByRole("button", { name: "Close", exact: true }).click();
  await expect(page.getByRole("button", { name: "Edit tags", exact: true })).toBeFocused();
});

test("bulk removal can clear different values of a single-valued classification across workflows", async ({ page }) => {
  await page.goto("/?mode=workflow-library");
  await page.getByRole("checkbox", { name: "Select all loaded items" }).check();
  await page.getByRole("button", { name: "Edit tags", exact: true }).click();
  const dialog = page.getByRole("dialog", { name: "Edit tags on 2 workflows" });
  await dialog.getByRole("combobox", { name: "Bulk tag change" }).selectOption("remove");
  await chooseTag(dialog, "Owning team: Billing");
  await chooseTag(dialog, "Owning team: Support");
  await expect(dialog.getByRole("button", { name: "Remove Owning team: Billing", exact: true })).toBeVisible();
  await dialog.getByRole("button", { name: "Preview changes" }).click();
  await expect(dialog.getByRole("region", { name: "Bulk tag preview" })).toContainText("Remove 2 tag assignments");
  await dialog.getByRole("button", { name: "Apply tag changes" }).click();
  await expect(dialog.getByRole("status")).toContainText("success");
});

test("a stale organization write retains the intended change until an explicit reload", async ({ page }) => {
  await page.goto("/?mode=workflow-library&conflict=tags");
  await openMenu(page, "Collect overdue payment", "Edit tags");
  const dialog = page.getByRole("dialog", { name: "Tags for Collect overdue payment" });
  await chooseTag(dialog, "Critical");
  await dialog.getByRole("button", { name: "Save tags", exact: true }).click();
  await expect(dialog.getByRole("alert")).toContainText("409");
  await expect(dialog.getByRole("button", { name: "Remove Critical", exact: true })).toBeVisible();
  await dialog.getByRole("button", { name: "Reload tags" }).click();
  await expect(dialog.getByRole("button", { name: "Remove Critical", exact: true })).toHaveCount(0);
});

test("Enter in tag search searches without saving pending organization changes", async ({ page }) => {
  await page.goto("/?mode=workflow-library");
  await openMenu(page, "Collect overdue payment", "Edit tags");
  const dialog = page.getByRole("dialog", { name: "Tags for Collect overdue payment", exact: true });
  await chooseTag(dialog, "Critical");
  const search = dialog.getByRole("combobox", { name: "Tags", exact: true });
  await search.fill("Owning team");
  await search.press("Enter");
  await expect(dialog).toBeVisible();
  await expect.poll(() => page.evaluate(() => (window as unknown as Window & {
    workflowLibraryRequests: { method: string; url: string }[];
  }).workflowLibraryRequests.some(request => request.method === "GET" && new URL(request.url, location.origin).searchParams.get("search") === "Owning team"))).toBe(true);
  const writes = await page.evaluate(() => (window as unknown as Window & {
    workflowLibraryRequests: { method: string; url: string }[];
  }).workflowLibraryRequests.filter(request => request.method === "PUT"));
  expect(writes).toEqual([]);
  await expect(dialog.getByRole("button", { name: "Remove Critical", exact: true })).toBeVisible();
  await expect(dialog.getByRole("button", { name: "Save tags", exact: true })).toBeEnabled();
  await dialog.getByRole("button", { name: "Save tags", exact: true }).click();
  await expect(dialog).toBeHidden();
});

test("reader permissions preserve browsing and private views while withholding mutations", async ({ page }) => {
  await page.goto("/?mode=workflow-library&permissions=read");
  await page.getByRole("button", { name: /^Filters/ }).click();
  await expect(page.getByRole("button", { name: "Add tag condition" })).toBeVisible();
  await expect(page.getByRole("button", { name: "Manage tags", exact: true })).toHaveCount(0);
  await expect(page.getByRole("button", { name: "New folder" })).toHaveCount(0);
  await page.getByRole("button", { name: "Manage", exact: true }).click();
  await expect(page.getByRole("menuitem", { name: "Manage tags", exact: true })).toHaveCount(0);
  await expect(page.getByRole("menuitem", { name: "Manage saved views", exact: true })).toBeVisible();
  await page.keyboard.press("Escape");
  await menuButton(page, "Collect overdue payment").click();
  await expect(page.getByRole("menuitem", { name: "Add to favorites", exact: true })).toBeVisible();
  for (const change of ["Move to folder", "Edit tags"])
    await expect(page.getByRole("menuitem", { name: change, exact: true })).toHaveCount(0);
  await page.keyboard.press("Escape");
  await page.getByRole("button", { name: /^Views:/ }).click();
  await page.getByRole("menuitem", { name: "Save current view…", exact: true }).click();
  await expect(page.getByRole("checkbox", { name: /^Share with everyone in this tenant/ })).toBeDisabled();
});

function row(page: Page, name: string) {
  return page.getByRole("table", { name: "Workflow definitions" }).getByRole("row").filter({ has: page.getByRole("link", { name, exact: true }) });
}

function menuButton(page: Page, name: string) {
  return page.getByRole("button", { name: `Actions for ${name}` });
}

async function openMenu(page: Page, name: string, item: string) {
  await menuButton(page, name).click();
  await page.getByRole("menuitem", { name: item, exact: true }).click();
}

async function chooseTag(dialog: Locator, label: string) {
  await dialog.getByRole("combobox", { name: "Tags", exact: true }).fill(label.split(": ")[0]);
  await dialog.getByRole("option", { name: label, exact: true }).click();
}

function overflow(page: Page) {
  return page.evaluate(() => [document.documentElement, document.querySelector("main")!].some(element => element.scrollWidth > element.clientWidth));
}
