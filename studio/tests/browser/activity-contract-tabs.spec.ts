import { expect, test } from "@playwright/test";
import axe from "axe-core";
import { activityEditorViews, expectSaved, openContractMember, openIssues } from "../workflowEditor";

for (const theme of ["light", "dark"]) for (const width of [390, 1440]) {
  test(`contract tabs isolate collections and retain changes at ${width}px ${theme}`, async ({ page }, testInfo) => {
    await page.setViewportSize({ width, height: 1000 });
    await page.goto(`/?mode=activity-authoring&provider=agent&theme=${theme}`);
    const tabs = activityEditorViews(page);
    const contractEditor = page.locator(".ad-contract-editor:visible");
    await expect(tabs.getByRole("tab")).toHaveText(["Designer", "Inputs0", "Outputs0", "Outcomes1", "Code"]);
    for (const kind of ["input", "output"] as const) {
      await tabs.getByRole("tab", { name: kind === "input" ? /^Inputs/ : /^Outputs/ }).click();
      await expect(contractEditor).toContainText(`No ${kind}s defined.`);
      await page.addScriptTag({ content: axe.source });
      const violations = await page.evaluate(async () => {
        const engine = (window as unknown as { axe: typeof axe }).axe;
        return (await engine.run([...document.querySelectorAll(".ad-contract-editor")].find(element => element.checkVisibility())!)).violations.map(item => item.id);
      });
      expect(violations).toEqual([]);
      await page.getByRole("button", { name: `Add ${kind}`, exact: true }).click();
      const name = page.getByRole("textbox", { name: `${kind === "input" ? "Input" : "Output"} name`, exact: true });
      await expect(name).toBeFocused();
      await name.fill(kind === "input" ? "Text" : "Suggestions");
      await name.press("Enter");
      const { details, toggle } = await openContractMember(page, kind, kind === "input" ? "Text" : "Suggestions");
      await toggle.click();
      await expect(details).toBeHidden();
      await toggle.click();
      await details.getByRole("textbox", { name: /^Description/ }).fill(`Saved ${kind} description.`);
      await expectSaved(page);
      expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true);
      await page.screenshot({ path: testInfo.outputPath(`${kind}s.png`), fullPage: true });
    }
    await tabs.getByRole("tab", { name: /^Outcomes/ }).click();
    const done = contractEditor.locator("tr[data-contract-row-kind='outcome'][data-contract-reference-key='done']");
    const emitted = done.getByRole("checkbox", { name: "Done emitted" });
    await expect(emitted).toBeChecked();
    await expect(emitted).toBeDisabled();
    await expect(done.getByRole("textbox", { name: "Name", exact: true })).toBeDisabled();
    await page.screenshot({ path: testInfo.outputPath("outcomes.png"), fullPage: true });
    await page.reload();
    for (const [tab, kind] of [["Inputs", "input"], ["Outputs", "output"]] as const) {
      await tabs.getByRole("tab", { name: new RegExp(`^${tab}`) }).click();
      const { details } = await openContractMember(page, kind, kind === "input" ? "Text" : "Suggestions");
      await expect(details.getByRole("textbox", { name: /^Description/ })).toHaveValue(`Saved ${kind} description.`);
    }
  });
}

test("invalid defaults survive empty tabs and keep revision-sensitive actions blocked", async ({ page }) => {
  await page.goto("/?mode=activity-authoring&contract=outcome-only");
  const tabs = activityEditorViews(page);
  await tabs.getByRole("tab", { name: /^Inputs/ }).click();
  await page.getByRole("button", { name: "Add input", exact: true }).click();
  await page.getByRole("textbox", { name: "Input name", exact: true }).fill("Quantity");
  await page.getByRole("textbox", { name: "Input name", exact: true }).press("Enter");
  const { row, details } = await openContractMember(page, "input", "Quantity");
  await row.getByRole("combobox", { name: "Type", exact: true }).selectOption("Decimal");
  await details.getByRole("combobox", { name: "Default", exact: true }).selectOption("literal");
  const value = details.getByRole("textbox", { name: "Default value", exact: true });
  await value.fill("2x");
  await expect(value).toHaveAttribute("aria-invalid", "true");
  await tabs.getByRole("tab", { name: /^Outputs/ }).click();
  await expect(page.locator(".ad-contract-editor:visible")).toContainText("No outputs defined.");
  await expect(page.getByRole("button", { name: "Test run", exact: true })).toBeDisabled();
  await tabs.getByRole("tab", { name: /^Outcomes/ }).click();
  await tabs.getByRole("tab", { name: /^Inputs/ }).click();
  await expect(value).toHaveValue("2x");
  await expect(value).toHaveAttribute("aria-invalid", "true");
  await value.fill("2");
  await expectSaved(page);
  await expect(page.getByRole("button", { name: "Test run", exact: true })).toBeEnabled();
});

test("an emptied input name says what is missing and comes back", async ({ page }) => {
  await page.goto("/?mode=activity-authoring&contract=outcome-only");
  await activityEditorViews(page).getByRole("tab", { name: /^Inputs/ }).click();
  await page.getByRole("button", { name: "Add input", exact: true }).click();
  await page.getByRole("textbox", { name: "Input name", exact: true }).fill("Notes");
  await page.getByRole("textbox", { name: "Input name", exact: true }).press("Enter");
  const row = page.locator("tr[data-contract-row-kind='input']");
  const name = row.getByRole("textbox", { name: "Name", exact: true });
  await name.fill("");
  await expect(name).toHaveAttribute("aria-invalid", "true");
  await expect(row.getByRole("alert")).toHaveText("Enter a name.");
  await name.press("Tab");
  await expect(name).toHaveValue("Notes");
  await name.fill("Corrected notes");
  await name.press("Enter");
  await expectSaved(page);
  await expect(page.getByRole("button", { name: "Hide input details for Corrected notes", exact: true })).toBeVisible();
});

test("an issue opens the matching contract view at the field it is about", async ({ page }) => {
  await page.goto("/?mode=activity-authoring&contract-diagnostics");
  for (const section of ["Inputs", "Outputs", "Outcomes"]) {
    await (await openIssues(page)).getByRole("button", { name: `Review ${section.toLowerCase()}.`, exact: true }).click();
    await expect(activityEditorViews(page).getByRole("tab", { name: new RegExp(`^${section}`) })).toHaveAttribute("aria-selected", "true");
    await expect(page.locator("[data-contract-field='name']:focus")).toBeVisible();
  }
});
