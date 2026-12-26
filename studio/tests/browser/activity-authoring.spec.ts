import { activityEditorViews, editorViews, expectSaved, openContractMember } from "../workflowEditor";
import { expect, test, type Page } from "@playwright/test";

for (const theme of ["light", "dark"]) {
  test(`activity variables have a view of their own (${theme})`, async ({ page }, testInfo) => {
    await page.setViewportSize({ width: 1440, height: 950 });
    await page.goto(`/?mode=activity-authoring&theme=${theme}`);
    const views = activityEditorViews(page);
    await views.getByRole("tab", { name: /^Variables/ }).click();
    const variables = page.getByRole("tabpanel", { name: /^Variables/ });
    await variables.getByRole("button", { name: "Add variable", exact: true }).click();
    const storage = variables.getByRole("combobox", { name: "Variable storage driver", exact: true });
    await expect(storage).toBeEnabled();
    expect(await storage.locator("option").evaluateAll(options => options.map(option => (option as HTMLOptionElement).value))).toEqual(["", "elsa.json"]);
    await storage.selectOption("elsa.json");
    await variables.getByRole("textbox", { name: "Variable name", exact: true }).fill("LineCount");
    await variables.getByRole("textbox", { name: "Variable default value", exact: true }).fill("0");
    await expectSaved(page);
    await page.screenshot({ path: testInfo.outputPath("activity-variables.png") });

    await variables.getByRole("button", { name: "Add variable", exact: true }).click();
    await expectSaved(page);
    await page.reload();
    await views.getByRole("tab", { name: /^Variables/ }).click();
    await expect(variables.getByRole("textbox", { name: "Variable name", exact: true })).toHaveCount(2);
    await expect(variables.getByRole("textbox", { name: "Variable name", exact: true }).first()).toHaveValue("LineCount");

    await openActivityCode(page);
    const projection = JSON.parse(await page.getByRole("textbox", { name: "Activity Definition JSON" }).inputValue());
    expect(projection.implementation.payload.variables[0]).toMatchObject({ name: "LineCount", storageDriverKey: "elsa.json", initialValue: { syntax: "Literal", value: "0" } });
    expect(projection.contract.inputs.map((input: { name: string }) => input.name)).toEqual(["Subtotal", "Shipping"]);

    await page.setViewportSize({ width: 390, height: 844 });
    await views.getByRole("tab", { name: /^Variables/ }).click();
    expect(await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth)).toBe(true);
  });
}

test("edits a reusable activity interface without losing an invalid default or saved bindings", async ({ page }) => {
  await page.goto("/?mode=activity-authoring&theme=dark");
  await activityEditorViews(page).getByRole("tab", { name: /^Inputs/ }).click();
  const subtotal = await openContractMember(page, "input", "Subtotal");
  await subtotal.details.getByRole("button", { name: "Advanced", exact: true }).click();
  await expect(subtotal.details.getByRole("textbox", { name: "Reference key", exact: true })).toHaveValue("subtotal");
  await page.getByRole("button", { name: "Add input", exact: true }).click();
  await page.getByRole("textbox", { name: "Input name", exact: true }).fill("Discount");
  await page.getByRole("textbox", { name: "Input name", exact: true }).press("Enter");
  const { row, details } = await openContractMember(page, "input", "Discount");
  await expect(row.getByRole("textbox", { name: "Name", exact: true })).toBeFocused();
  await row.getByRole("combobox", { name: "Type", exact: true }).selectOption("Decimal");
  await details.getByRole("combobox", { name: "Default", exact: true }).selectOption("literal");
  const value = details.getByRole("textbox", { name: "Default value", exact: true });
  await value.fill("2x");
  await expect(value).toHaveAttribute("aria-invalid", "true");
  await expect(row).toContainText("Needs a correction");
  await expect(page.getByRole("button", { name: "Test run", exact: true })).toBeDisabled();
  await openContractMember(page, "input", "Shipping");
  await openContractMember(page, "input", "Discount");
  await expect(value).toHaveValue("2x");
  await value.fill("2.5");
  await expectSaved(page);
  await page.reload();
  await activityEditorViews(page).getByRole("tab", { name: /^Inputs/ }).click();
  await openContractMember(page, "input", "Discount");
  await expect(value).toHaveValue("2.5");
  await openActivityCode(page);
  const projection = JSON.parse(await page.getByRole("textbox", { name: "Activity Definition JSON" }).inputValue());
  expect(projection.contract.inputs.find((input: { referenceKey: string }) => input.referenceKey === "discount").default).toEqual({ syntax: "Literal", value: 2.5 });
  expect(projection.implementation.payload.outputMappings).toEqual([{ outputReferenceKey: "amount", source: { syntax: "Input", value: { referenceKey: "subtotal" } } }]);
  expect(projection.implementation.payload.outcomeMappings).toEqual([{ sourceOutcomeReferenceKey: "done", boundaryOutcomeReferenceKey: "quoted" }]);
});

for (const theme of ["light", "dark"]) {
  test(`keeps focused interface editing inside a narrow ${theme} viewport`, async ({ page }) => {
    await page.setViewportSize({ width: 390, height: 844 });
    await page.goto(`/?mode=activity-authoring&theme=${theme}`);
    await activityEditorViews(page).getByRole("tab", { name: /^Inputs/ }).click();
    await expect((await openContractMember(page, "input", "Subtotal")).details).toBeVisible();
    expect(await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth)).toBe(true);
    await activityEditorViews(page).getByRole("tab", { name: /^Outputs/ }).click();
    await page.getByRole("button", { name: "Add output", exact: true }).click();
    await expect(page.getByRole("textbox", { name: "Output name", exact: true })).toBeFocused();
    await page.getByRole("textbox", { name: "Output name", exact: true }).press("Escape");
    await expect(page.getByRole("button", { name: "Add output", exact: true })).toBeFocused();
  });
}

test("keeps existing members visible without misclassifying a capability outage", async ({ page }) => {
  await page.goto("/?mode=activity-authoring&theme=dark&capabilities=unavailable");
  await expect(page.getByRole("region", { name: "Activity designer canvas", exact: true })).toBeVisible();
  await activityEditorViews(page).getByRole("tab", { name: /^Inputs/ }).click();
  const requests = () => page.evaluate(() => performance.getEntriesByName("activity-capabilities-unavailable", "mark").length);
  const unavailable = page.getByText("The available types can't be loaded, so nothing can be changed here now.", { exact: true });
  await expect(unavailable).toBeVisible();
  const settledRequests = await requests();
  expect(settledRequests).toBeGreaterThan(0);
  await expect((await openContractMember(page, "input", "Subtotal")).details).toBeVisible();
  await expect(page.getByRole("button", { name: "Add input", exact: true })).toBeDisabled();
  await expect(page.getByText(/This mutable draft is invalid until/)).toHaveCount(0);
  await expect(unavailable).toBeVisible();
  expect(await requests()).toBe(settledRequests);
});

for (const theme of ["light", "dark"]) for (const width of [390, 1440]) {
  test(`Add variable has shared themed hover, focus and disabled styling (${theme}, ${width})`, async ({ page }) => {
    await page.setViewportSize({ width, height: 950 });
    await page.goto(`/?mode=activity-authoring&theme=${theme}`);
    await activityEditorViews(page).getByRole("tab", { name: /^Variables/ }).click();
    const panel = page.getByRole("tabpanel", { name: /^Variables/ });
    const add = panel.getByRole("button", { name: "Add variable", exact: true });
    const bounds = (await add.boundingBox())!;
    expect(bounds.height).toBeGreaterThanOrEqual(30);
    expect(bounds.width).toBeGreaterThanOrEqual(95);
    const normal = await add.evaluate(element => getComputedStyle(element).backgroundColor);
    await add.hover();
    await expect.poll(() => add.evaluate(element => getComputedStyle(element).backgroundColor)).not.toBe(normal);
    await add.focus();
    await page.keyboard.press("Tab");
    await page.keyboard.press("Shift+Tab");
    await expect(add).toBeFocused();
    expect(await add.evaluate(element => getComputedStyle(element).outlineStyle)).toBe("solid");
    expect(await add.evaluate(element => parseFloat(getComputedStyle(element).outlineWidth))).toBeGreaterThanOrEqual(2);
    await add.click();
    await expect(panel.getByRole("textbox", { name: "Variable name", exact: true })).toHaveCount(1);
    await expectSaved(page);
    // The shared editor also runs inside disabled fieldsets in read-only views.
    await panel.locator("fieldset.wf-container-variables").evaluate(element => { (element as HTMLFieldSetElement).disabled = true; });
    await expect(add).toBeDisabled();
    await expect.poll(() => add.evaluate(element => parseFloat(getComputedStyle(element).opacity))).toBeLessThan(1);
    expect(await add.evaluate(element => getComputedStyle(element).cursor)).toBe("not-allowed");
    expect(await page.evaluate(() => document.documentElement.scrollWidth - innerWidth)).toBeLessThanOrEqual(0);
  });
}

for (const theme of ["light", "dark"]) {
  test(`workflow Variables tab uses the same add-variable button (${theme})`, async ({ page }) => {
    await page.goto(`/?mode=activity-duplicate-editor&theme=${theme}`);
    await editorViews(page).getByRole("tab", { name: /^Variables/ }).click();
    const variables = page.locator(".wf-properties-section").filter({ has: page.getByRole("heading", { name: "Variables", exact: true }) });
    const add = variables.getByRole("button", { name: "Add variable", exact: true });
    await expect(add).toBeVisible();
    expect((await add.boundingBox())!.height).toBeGreaterThanOrEqual(30);
    await add.focus();
    await page.keyboard.press("Tab");
    await page.keyboard.press("Shift+Tab");
    await expect(add).toBeFocused();
    expect(await add.evaluate(element => getComputedStyle(element).outlineStyle)).toBe("solid");
    await add.click();
    await expect(variables.getByRole("textbox", { name: "Variable name", exact: true })).toHaveCount(1);
  });
}

async function openActivityCode(page: Page) {
  await activityEditorViews(page).getByRole("tab", { name: "Code", exact: true }).click();
}
