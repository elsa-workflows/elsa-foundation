import { expect, test } from "@playwright/test";

for (const [theme, width] of [["light", 900], ["dark", 900], ["dark", 320]] as const) {
  test(`aligns scalar inputs and syntax pickers horizontally (${theme}, ${width}px)`, async ({ page }) => {
    await page.setViewportSize({ width, height: 900 });
    await page.goto(`/?mode=scalar-inputs&theme=${theme}`);

    for (const name of ["Policy reference", "Proposed premium", "Renewal count", "Rate", "Duration", "Priority", "Content type", "Identifier"]) {
      const field = page.getByLabel(name, { exact: true });
      const picker = page.getByRole("button", { name: new RegExp(`^${name} expression syntax:`) });
      await field.scrollIntoViewIfNeeded();
      await expect(field).toHaveAttribute("data-studio-field-control", "");
      expect(await field.evaluate(element => getComputedStyle(element.closest(".studio-form-control")!).borderTopStyle)).toBe("solid");
      const fieldBox = (await field.boundingBox())!;
      const pickerBox = (await picker.boundingBox())!;
      expect(Math.abs(fieldBox.y + fieldBox.height / 2 - pickerBox.y - pickerBox.height / 2), `${name}: ${JSON.stringify({ fieldBox, pickerBox })}`).toBeLessThanOrEqual(1);
      expect(pickerBox.x).toBeGreaterThan(fieldBox.x);
      expect(pickerBox.x + pickerBox.width).toBeLessThanOrEqual(width - 20);
      if (name !== "Policy reference") expect(pickerBox.x).toBeGreaterThanOrEqual(fieldBox.x + fieldBox.width - 1);
    }

    // Whatever edits the value: the picker keeps its place at the end of the first line below the caption.
    const places = await page.locator(".wf-property-row").evaluateAll(rows => rows.map(row => {
      const caption = row.querySelector(".wf-property-row-header")!.getBoundingClientRect();
      const description = row.querySelector(":scope > p")?.getBoundingClientRect();
      const picker = row.querySelector(".wf-syntax-picker-trigger")!.getBoundingClientRect();
      return { end: row.getBoundingClientRect().right - picker.right, below: Math.round(picker.top - (description ?? caption).bottom), height: picker.height };
    }));
    expect(places.length).toBeGreaterThan(8);
    expect(new Set(places.map(place => JSON.stringify(place))).size, JSON.stringify(places)).toBe(1);
  });
}

test("wraps and grows single-line text, without taking line breaks", async ({ page }) => {
  await page.goto("/?mode=scalar-inputs&theme=light");
  const field = page.getByLabel("Identifier", { exact: true });
  const picker = page.getByRole("button", { name: /^Identifier expression syntax:/ });
  await field.fill("order");
  const before = { field: (await field.boundingBox())!, picker: (await picker.boundingBox())! };

  await field.press("End");
  await field.press("Enter");
  await expect(field).toHaveValue("order");
  await field.fill("a long identifier ".repeat(12));
  const after = { field: (await field.boundingBox())!, picker: (await picker.boundingBox())! };
  expect(after.field.height).toBeGreaterThan(before.field.height * 2);
  expect(after.picker.height).toBe(before.picker.height);
  expect(after.picker.y - after.field.y).toBe(before.picker.y - before.field.y);
  expect(await field.evaluate(element => element.scrollHeight - element.clientHeight)).toBe(0);
});

test("pasted line breaks become spaces, and the paste keeps the caret and can be undone", async ({ page, context }) => {
  await context.grantPermissions(["clipboard-read", "clipboard-write"]);
  await page.goto("/?mode=scalar-inputs&theme=light");
  const field = page.getByLabel("Identifier", { exact: true });
  await field.click();
  await page.keyboard.type("startend");
  for (let index = 0; index < 3; index++) await page.keyboard.press("ArrowLeft");
  await page.evaluate(() => navigator.clipboard.writeText("A\nB\r\nC\n"));
  await page.keyboard.press("ControlOrMeta+v");
  await page.keyboard.type("!");
  await expect(field).toHaveValue("startA B C!end");
  await page.keyboard.press("ControlOrMeta+z");
  await expect(field).toHaveValue("startend");
});

for (const theme of ["light", "dark"]) test(`offers common values in a combo box and takes any other text (${theme})`, async ({ page }, info) => {
  await page.goto(`/?mode=scalar-inputs&theme=${theme}`);
  const field = page.getByRole("combobox", { name: "Content type", exact: true });
  const list = page.getByRole("listbox", { name: "Content type suggestions" });

  await field.click();
  await expect(list.getByRole("option")).toHaveText(["application/json", "text/plain", "text/html"]);
  await page.screenshot({ path: info.outputPath("combo-box.png") });
  await field.press("ArrowDown");
  await field.press("Enter");
  await expect(field).toHaveValue("application/json");
  await expect(list).toHaveCount(0);

  await field.fill("text/");
  await expect(list.getByRole("option")).toHaveText(["text/plain", "text/html"]);
  await field.fill("application/vnd.acme+json");
  await expect(list).toHaveCount(0);

  await page.getByRole("button", { name: "Show Content type suggestions" }).click();
  await expect(list.getByRole("option")).toHaveCount(3);
  await field.press("Escape");
  await expect(list).toHaveCount(0);
  await expect(field).toBeFocused();
  await expect(field).toHaveValue("application/vnd.acme+json");
  await page.getByRole("button", { name: "Show Content type suggestions" }).click();
  await list.getByRole("option", { name: "text/html" }).click();
  await expect(field).toHaveValue("text/html");
});

test("scrolls to the last value when Arrow up opens a combo box in a low window", async ({ page }) => {
  await page.setViewportSize({ width: 900, height: 200 });
  await page.goto("/?mode=scalar-inputs&theme=light");
  const field = page.getByRole("combobox", { name: "Content type", exact: true });
  await field.focus();
  await field.press("ArrowUp");
  const list = page.getByRole("listbox", { name: "Content type suggestions" });
  await expect(list.getByRole("option", { name: "text/html" })).toBeInViewport({ ratio: 0.9 });
  expect(await list.evaluate(element => element.scrollTop)).toBeGreaterThan(0);
});

test("keeps numeric validation below the input without stretching its syntax picker", async ({ page }) => {
  await page.goto("/?mode=scalar-inputs&theme=dark");
  const field = page.getByLabel("Renewal count", { exact: true });
  const picker = page.getByRole("button", { name: /^Renewal count expression syntax:/ });
  const before = (await picker.boundingBox())!;
  await expect(picker).toHaveText("fx");
  await field.fill("1.5");
  await expect(field).toHaveAttribute("aria-invalid", "true");
  await expect(page.getByRole("alert")).toContainText("Enter a whole number");
  expect(await picker.boundingBox()).toEqual(before);
  await field.fill("2");
  await expect(field).not.toHaveAttribute("aria-invalid", "true");
  await expect(page.getByRole("alert")).toHaveCount(0);
  await picker.click();
  await page.getByRole("option", { name: "JavaScript", exact: true }).click();
  await expect(picker).toHaveAttribute("title", "JavaScript");
  await expect(picker).toHaveText("JS");
  const named = (await picker.boundingBox())!;
  expect(named.x + named.width).toBeCloseTo(before.x + before.width, 0);
  expect([named.y, named.height]).toEqual([before.y, before.height]);
  await expect(page.getByLabel("Renewal count expression", { exact: true })).toHaveValue("2");
  await expect(page.getByRole("button", { name: "Open expanded Renewal count editor" })).toBeVisible();
});
