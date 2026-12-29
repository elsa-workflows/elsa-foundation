import { expect, test } from "@playwright/test";

for (const [theme, width] of [["light", 900], ["dark", 900], ["dark", 320]] as const) {
  test(`aligns scalar inputs and syntax pickers horizontally (${theme}, ${width}px)`, async ({ page }) => {
    await page.setViewportSize({ width, height: 900 });
    await page.goto(`/?mode=scalar-inputs&theme=${theme}`);

    for (const name of ["Policy reference", "Proposed premium", "Renewal count", "Rate", "Duration", "Priority", "Identifier"]) {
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
      return { end: row.getBoundingClientRect().right - picker.right, below: Math.round(picker.top - (description ?? caption).bottom), size: `${picker.width}x${picker.height}` };
    }));
    expect(places.length).toBeGreaterThan(8);
    expect(new Set(places.map(place => JSON.stringify(place))).size, JSON.stringify(places)).toBe(1);
  });
}

test("keeps numeric validation below the input without stretching its syntax picker", async ({ page }) => {
  await page.goto("/?mode=scalar-inputs&theme=dark");
  const field = page.getByLabel("Renewal count", { exact: true });
  const picker = page.getByRole("button", { name: /^Renewal count expression syntax:/ });
  const before = await picker.boundingBox();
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
  expect(await picker.boundingBox()).toEqual(before);
  await expect(page.getByLabel("Renewal count expression", { exact: true })).toHaveValue("2");
  await expect(page.getByRole("button", { name: "Open expanded Renewal count editor" })).toBeVisible();
});
