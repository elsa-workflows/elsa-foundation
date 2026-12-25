import { expect, test, type Page } from "@playwright/test";
import { createForm, showFormCanvas, showFormControls, showFormProperties, turnOffFormAutosave } from "../taskFormEditor";

const desktop = { width: 1440, height: 900 };
const phone = { width: 390, height: 844 };
const row = (page: Page) => page.getByRole("table", { name: "Task forms" }).locator("tbody tr").first();
const fieldOrder = (page: Page) => page.getByRole("group", { name: "Form fields" }).getByRole("button", { name: /^Select / }).allInnerTexts();
const requests = (page: Page) => page.evaluate(() => (window as unknown as { formRequests: { path: string; body: unknown }[] }).formRequests);
const fitsWidth = (page: Page) => page.evaluate(() => document.documentElement.scrollWidth <= innerWidth);
const addField = (page: Page, name: string) => page.getByRole("complementary", { name: "Controls", exact: true }).getByRole("button", { name, exact: true }).click();

test.describe("list of task forms", () => {
  test("opens a form from the keyboard and leads back", async ({ page }) => {
    await page.goto("/form-designer.html");
    await row(page).press("Enter");
    await expect(page.getByRole("heading", { name: "Contact form", exact: true })).toBeVisible();
    await page.getByRole("button", { name: "Task forms", exact: true }).click();
    await expect(page.getByRole("region", { name: "Task forms", exact: true }).first()).toBeFocused();
  });

  test("deletes a form only after a confirmation, and keeps the focus in the list", async ({ page }) => {
    await page.goto("/form-designer.html");
    const remove = async () => {
      await row(page).getByRole("button", { name: "Actions for Contact form" }).click();
      await page.getByRole("menuitem", { name: "Delete", exact: true }).click();
    };
    page.once("dialog", dialog => dialog.dismiss());
    await remove();
    await expect(row(page).getByRole("button", { name: "Actions for Contact form" })).toBeFocused();
    expect(await requests(page)).toEqual([]);
    page.once("dialog", dialog => dialog.accept());
    await remove();
    await expect(page.getByRole("heading", { name: "No forms yet" })).toBeVisible();
    expect(await requests(page)).toEqual([{ path: "/user-tasks/forms/contact/delete", body: { revision: 0 } }]);
    expect(await page.evaluate(() => document.activeElement !== document.body)).toBe(true);
  });

  test("keeps the form and says why when it could not be deleted", async ({ page }) => {
    await page.goto("/form-designer.html?delete-fails");
    page.once("dialog", dialog => dialog.accept());
    await row(page).getByRole("button", { name: "Actions for Contact form" }).click();
    await page.getByRole("menuitem", { name: "Delete", exact: true }).click();
    await expect(page.getByRole("alert")).toContainText("Delete failed in fixture.");
    await expect(row(page)).toContainText("Contact form");
  });
});

for (const colorScheme of ["light", "dark"] as const) for (const [size, viewport] of Object.entries({ desktop, phone })) {
  test(`fills the window and stays usable on a ${size} in ${colorScheme}`, async ({ page }, testInfo) => {
    await page.setViewportSize(viewport);
    await page.emulateMedia({ colorScheme });
    await page.goto("/form-designer.html");
    await createForm(page, "Purchase request");
    const editor = page.getByRole("region", { name: "Purchase request", exact: true });
    expect(await editor.boundingBox()).toEqual({ x: 0, y: 0, ...viewport });
    await showFormControls(page);
    for (const name of ["Text input", "Yes / no"]) {
      expect((await page.getByRole("button", { name, exact: true }).boundingBox())!.height).toBeGreaterThanOrEqual(32);
      await addField(page, name);
    }
    await showFormCanvas(page);
    const actions = page.getByRole("button", { name: /^(Move|Duplicate|Remove) Text field 1/ });
    await expect(actions).toHaveCount(4);
    for (const action of await actions.all()) {
      const { width, height } = (await action.boundingBox())!;
      expect(Math.min(width, height)).toBeGreaterThanOrEqual(32);
    }
    await page.screenshot({ path: testInfo.outputPath("designer.png"), animations: "disabled" });
    for (const view of ["Source", "Preview", "Versions"]) {
      await page.getByRole("tab", { name: view, exact: true }).click();
      expect(await fitsWidth(page)).toBe(true);
      await page.screenshot({ path: testInfo.outputPath(`${view}.png`), animations: "disabled" });
    }
  });
}

test("orders fields with the keyboard, the pointer and the buttons", async ({ page }) => {
  await page.setViewportSize(desktop);
  await page.goto("/form-designer.html");
  await createForm(page, "Purchase request");
  await addField(page, "Text input");
  await addField(page, "Number");
  const [first, second] = [page.getByRole("button", { name: "Reorder Text field 1" }), page.getByRole("button", { name: "Reorder Number field 1" })];

  await second.focus();
  await page.keyboard.press("Space");
  const start = (await second.boundingBox())!.y;
  await expect(page.locator(".is-dragging")).toBeVisible();
  await page.keyboard.press("ArrowUp");
  await expect.poll(async () => (await second.boundingBox())!.y).toBeLessThan(start);
  await page.keyboard.press("Space");
  await expect.poll(() => fieldOrder(page)).toEqual(["Number field 1\nNumber", "Text field 1\nText input"]);

  const source = (await second.boundingBox())!;
  const target = (await first.boundingBox())!;
  await page.mouse.move(source.x + 8, source.y + 8);
  await page.mouse.down();
  await page.mouse.move(source.x + 8, source.y + 20, { steps: 3 });
  await page.mouse.move(target.x + 8, target.y + 20, { steps: 10 });
  await page.mouse.up();
  await expect.poll(() => fieldOrder(page)).toEqual(["Text field 1\nText input", "Number field 1\nNumber"]);

  await page.getByRole("button", { name: "Move Number field 1 up" }).click();
  await expect.poll(() => fieldOrder(page)).toEqual(["Number field 1\nNumber", "Text field 1\nText input"]);
});

test("resizes, collapses and maximizes its panels, and remembers that apart from other editors", async ({ page }) => {
  await page.addInitScript(() => localStorage.setItem("elsa-studio-workflow-palette-width", "380"));
  await page.setViewportSize(desktop);
  await page.goto("/form-designer.html");
  await createForm(page, "Purchase request");
  const handle = page.getByRole("separator", { name: "Resize controls panel" });
  await expect(handle).toHaveAttribute("aria-valuenow", "260");
  await handle.press("ArrowRight");
  await expect(handle).toHaveAttribute("aria-valuenow", "276");
  await page.getByRole("button", { name: "Collapse controls panel" }).click();
  await expect(page.getByRole("button", { name: "Text input", exact: true })).toBeHidden();
  await page.getByRole("button", { name: "Expand controls panel" }).click();
  await expect(page.getByRole("button", { name: "Text input", exact: true })).toBeVisible();
  await page.getByRole("button", { name: "Maximize form properties panel" }).click();
  await expect(page.getByRole("region", { name: "Form canvas" })).toBeHidden();
  await page.keyboard.press("Escape");
  await expect(page.getByRole("region", { name: "Form canvas" })).toBeVisible();
});

// #6383
test("opens the controls and the properties as sheets on a phone", async ({ page }, testInfo) => {
  await page.setViewportSize(phone);
  await page.goto("/form-designer.html");
  await createForm(page, "Purchase request");
  const canvas = page.getByRole("region", { name: "Form canvas" });
  const width = async () => (await canvas.boundingBox())!.width;
  expect(await width()).toBe(phone.width);
  await page.screenshot({ path: testInfo.outputPath("canvas.png") });

  await page.getByRole("button", { name: "Controls", exact: true }).click();
  await addField(page, "Text input");
  const field = page.getByRole("button", { name: "Select Text field 1", exact: true });
  await expect(field).toBeInViewport();
  await page.screenshot({ path: testInfo.outputPath("controls.png") });
  await page.getByRole("button", { name: "Close controls" }).click();
  await expect(page.getByRole("button", { name: "Controls", exact: true })).toBeFocused();

  const properties = page.getByRole("complementary", { name: "Field properties" });
  for (const leave of [() => page.getByRole("textbox", { name: "Label", exact: true }).press("Escape"), () => page.getByRole("button", { name: "Close field properties" }).click()]) {
    await field.click();
    await expect(properties).toBeVisible();
    await expect(field).toBeInViewport();
    expect(await width()).toBe(phone.width);
    expect(await fitsWidth(page)).toBe(true);
    await page.screenshot({ path: testInfo.outputPath("properties.png") });
    await leave();
    await expect(properties).toBeHidden();
    await expect(field).toBeFocused();
  }
});

test("keeps the selected field in view when a panel opens over a full canvas", async ({ page }) => {
  await page.setViewportSize(phone);
  await page.goto("/form-designer.html");
  await createForm(page, "Purchase request");
  await showFormControls(page);
  for (let index = 0; index < 4; index++) await addField(page, "Text input");
  await showFormCanvas(page);
  await page.getByRole("button", { name: "Form properties", exact: true }).or(page.getByRole("button", { name: "Field properties", exact: true })).click();
  await expect(page.getByRole("button", { name: "Select Text field 4" })).toBeInViewport();
});

test("stays where the user scrolled when another field is removed or the window shrinks", async ({ page }) => {
  await page.setViewportSize(desktop);
  await page.goto("/form-designer.html");
  await createForm(page, "Purchase request");
  for (let index = 0; index < 9; index++) await addField(page, "Text input");
  await page.getByRole("button", { name: "Select Text field 1" }).scrollIntoViewIfNeeded();
  await page.getByRole("button", { name: "Remove Text field 1" }).press("Enter");
  await expect(page.getByRole("button", { name: "Select Text field 2" })).toBeFocused();
  await page.setViewportSize({ ...desktop, height: desktop.height - 60 });
  await expect(page.getByRole("button", { name: "Select Text field 2" })).toBeInViewport();
});

for (const [size, viewport] of Object.entries({ desktop, phone })) {
  test(`keeps the keyboard at the field on a ${size}`, async ({ page }) => {
    await page.setViewportSize(viewport);
    await page.goto("/form-designer.html");
    await createForm(page, "Purchase request");
    await showFormControls(page);
    for (let index = 0; index < 3; index++) await addField(page, "Text input");
    await showFormCanvas(page);
    const label = page.getByRole("textbox", { name: "Label", exact: true });
    const second = page.getByRole("button", { name: "Select Text field 2" });
    await second.press("Enter");
    await expect(label).toBeFocused();
    await expect(label).toHaveValue("Text field 2");
    await label.press("Escape");
    await expect(second).toBeFocused();

    const up = page.getByRole("button", { name: "Move Text field 2 up" });
    await up.press("Enter");
    await expect(up).toBeFocused();
    await expect(up).toBeDisabled();
    await page.getByRole("button", { name: "Remove Text field 1" }).press("Enter");
    await expect(page.getByRole("button", { name: "Select Text field 3" })).toBeFocused();
  });
}

test("offers the properties that fit the type of the field", async ({ page }, testInfo) => {
  await page.setViewportSize(desktop);
  await page.goto("/form-designer.html");
  await createForm(page, "Purchase request");
  await addField(page, "Text input");
  const properties = page.getByRole("complementary", { name: "Field properties" });
  const sections = properties.locator(".studio-disclosure-fold-label");
  for (const [type, expected] of [["text", ["Validation"]], ["boolean", ["Validation", "Answer labels"]], ["date", []], ["number", ["Validation"]], ["multiline", ["Validation"]], ["choice", ["Choices"]]] as const) {
    await properties.getByLabel("Type").selectOption(type);
    await expect(sections).toHaveText([...expected]);
  }
  await properties.getByRole("button", { name: "Choices" }).click();
  await properties.getByRole("textbox", { name: "Choices, one per line" }).fill("First\nSecond");
  await expect(properties.getByRole("textbox", { name: "Choices, one per line" })).toHaveValue("First\nSecond");
  await page.screenshot({ path: testInfo.outputPath("choice.png") });
});

test("leads from the list of issues to the field with the problem", async ({ page }, testInfo) => {
  await page.setViewportSize(desktop);
  await page.goto("/form-designer.html");
  await createForm(page, "Purchase request");
  await addField(page, "Text input");
  await page.getByRole("textbox", { name: "Key", exact: true }).fill("");
  await addField(page, "Number");
  await page.getByRole("tab", { name: "Preview" }).click();
  await page.getByRole("button", { name: "Publish", exact: true }).click();
  const issue = page.getByRole("button", { name: "Text field 1: Field key is required." });
  await expect(issue).toBeFocused();
  await page.screenshot({ path: testInfo.outputPath("issues.png") });
  await page.keyboard.press("Escape");
  await expect(issue).toBeHidden();
  await page.keyboard.press("Enter");
  await issue.press("Enter");
  await expect(page.getByRole("button", { name: "Select Text field 1" })).toHaveAttribute("aria-pressed", "true");
  await expect(page.getByRole("textbox", { name: "Key", exact: true })).toBeFocused();
});

test("keeps edits that could not be saved", async ({ page }, testInfo) => {
  await page.setViewportSize(phone);
  await page.goto("/form-designer.html?save-fails");
  await row(page).press("Enter");
  await showFormProperties(page);
  await page.getByRole("textbox", { name: "Name", exact: true }).fill("Contact us");
  await expect(page.getByRole("alert")).toContainText("Draft save failed in fixture.");
  await page.screenshot({ path: testInfo.outputPath("failed.png") });
  await page.getByRole("button", { name: "Try again", exact: true }).click();
  await expect.poll(async () => (await requests(page)).length).toBe(2);
  await expect(page.getByRole("textbox", { name: "Name", exact: true })).toHaveValue("Contact us");
});

test("edits the form as JSON, and saves or publishes only what is applied", async ({ page }) => {
  await page.setViewportSize(desktop);
  await page.goto("/form-designer.html?nullable-settings&custom-control");
  await row(page).press("Enter");
  await page.getByRole("tab", { name: "Source" }).click();
  const source = page.locator("[data-studio-code-editor] .cm-content");
  // The server sends null for a setting that was left out.
  await expect(source).toContainText('"trueLabel": null');
  const form = JSON.parse(await source.innerText()) as { id: string; fields: { key: string; label: string }[] };
  await source.fill(JSON.stringify({ ...form, id: "other" }, null, 2));
  await page.getByRole("tab", { name: "Designer" }).click();
  await page.getByRole("button", { name: "Open source" }).click();
  await page.getByRole("button", { name: "Apply", exact: true }).click();
  await expect(page.locator(".user-task-designer__source-error")).toContainText("identifier cannot be changed");
  await page.getByRole("button", { name: "Reset", exact: true }).click();

  form.fields.unshift({ ...form.fields[1], key: "first", label: "First" });
  await source.fill(JSON.stringify(form, null, 2));
  await page.getByRole("button", { name: "Publish", exact: true }).click();
  await expect(page.getByRole("button", { name: /^The source has changes that are not applied/ })).toBeFocused();
  // Longer than the pause before an autosave.
  await page.waitForTimeout(1500);
  expect(await requests(page)).toEqual([]);
  await page.getByRole("button", { name: "Apply", exact: true }).click();
  await page.getByRole("tab", { name: "Designer" }).click();
  await page.getByRole("button", { name: "Select First", exact: true }).click();
  await page.getByRole("textbox", { name: "Label", exact: true }).fill("Changed");
  expect((await fieldOrder(page)).map(text => text.split("\n")[0])).toEqual(["Changed", "Accept terms", "Amount", "Rating"]);
  await page.getByRole("button", { name: "Publish", exact: true }).click();
  await expect(page.getByText("Version 2 is live", { exact: true })).toBeVisible();
});

for (const viewport of [desktop, phone]) {
  test(`shows the published versions at ${viewport.width}px, while the edits stay`, async ({ page }, testInfo) => {
    await page.setViewportSize(viewport);
    await page.goto("/form-designer.html?history");
    await row(page).press("Enter");
    await turnOffFormAutosave(page);
    await showFormProperties(page);
    await page.getByRole("textbox", { name: "Name", exact: true }).fill("Unsaved name");
    await page.getByRole("tab", { name: "Designer" }).press("End");
    const versions = page.getByRole("region", { name: "Published form versions", exact: true });
    await expect(versions.getByText("Work email", { exact: true })).toBeVisible();
    await versions.getByRole("button", { name: "Load more", exact: true }).click();
    await versions.getByRole("button", { name: "Select version 1" }).click();
    await expect(versions.getByText("Email address", { exact: true })).toBeVisible();
    expect(await fitsWidth(page)).toBe(true);
    await page.screenshot({ path: testInfo.outputPath("versions.png") });
    await page.getByRole("tab", { name: "Designer" }).click();
    await expect(page.getByRole("textbox", { name: "Name", exact: true })).toHaveValue("Unsaved name");
  });
}

test("a reader sees the form and its versions, but no actions", async ({ page }) => {
  await page.setViewportSize(desktop);
  await page.goto("/form-designer.html?read-only&history&history-fails");
  await expect(page.getByRole("button", { name: "New form" })).toHaveCount(0);
  await row(page).press("Enter");
  await expect(page.getByRole("textbox", { name: "Name", exact: true })).toBeDisabled();
  await expect(page.getByRole("button", { name: "Publish", exact: true })).toHaveCount(0);
  await page.getByRole("tab", { name: "Versions" }).click();
  await page.getByRole("button", { name: "Load more", exact: true }).click();
  await expect(page.getByRole("alert")).toContainText("Older versions failed in fixture.");
  await expect(page.getByRole("button", { name: "Select version 2" })).toBeVisible();
});
