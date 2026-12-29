import { expect, test } from "@playwright/test";
import { addDeclaration, chooseType, closeDeclaration, declarationPanel, declarationRow, openDeclaration, typeField } from "../workflowData";
import { editorViews } from "../workflowEditor";

for (const width of [390, 1440]) {
  test.describe(`${width}px`, () => {
    test.beforeEach(async ({ page }) => {
      await page.setViewportSize({ width, height: 900 });
      await page.goto("/?mode=activity-duplicate-editor");
      await editorViews(page).getByRole("tab", { name: "Variables", exact: true }).click();
    });

    test("adds one variable after another from the keyboard", async ({ page }) => {
      const add = page.getByRole("button", { name: "Add variable", exact: true });
      await add.press("Enter");
      const name = declarationPanel(page, "New variable").getByRole("textbox", { name: "Name", exact: true });
      for (const variable of ["Customer", "Total", "customer"]) {
        await expect(name).toBeFocused();
        await expect(name).toHaveValue("");
        await page.keyboard.type(variable);
        await page.keyboard.press("Enter");
      }
      await expect(name).toHaveAccessibleDescription("There is already a variable with this name.");
      await page.keyboard.press("Escape");
      await expect(add).toBeFocused();
      await expect(page.locator("[data-declaration-key]:visible").getByRole("rowheader")).toHaveText(["Customer", "Total"]);

      await declarationRow(page, "Total").press("Enter");
      await expect(declarationPanel(page, "Total").getByRole("textbox", { name: "Name", exact: true })).toBeFocused();
      await page.keyboard.press("Escape");
      await expect(declarationRow(page, "Total")).toBeFocused();
    });

    test("chooses a type and its collection as one, and gives a dropped default back", async ({ page }) => {
      await addDeclaration(page, "variable", "Tags");
      const panel = await openDeclaration(page, "Tags");
      // The arrow stands where the other select fields have theirs.
      const [field, arrow] = await Promise.all([typeField(panel).boundingBox(), typeField(panel).locator("svg").boundingBox()]);
      expect(field!.x + field!.width - arrow!.x - arrow!.width).toBeLessThan(16);
      const types = page.getByRole("dialog", { name: "Choose a type", exact: true });
      await typeField(panel).click();
      await expect(types.getByRole("combobox", { name: "Search types", exact: true })).toBeFocused();
      await types.getByRole("radio", { name: "List", exact: true }).check();
      await page.keyboard.press("Escape");
      await expect(typeField(panel)).toBeFocused();
      await expect(typeField(panel)).toContainText("List of String");
      await panel.getByRole("button", { name: "Add item", exact: true }).click();
      await expect(panel.getByRole("textbox", { name: "Item 1", exact: true })).toBeFocused();
      await page.keyboard.type("urgent");

      // This host has no collections of JSON, so the choice falls back to one value.
      await chooseType(panel, "JSON");
      await expect(typeField(panel)).not.toContainText("List");
      await typeField(panel).click();
      await expect(types.getByRole("radio")).toHaveCount(0);
      await page.keyboard.press("Escape");
      await expect(page.getByText("Cleared the default of Tags, because it doesn't fit the new type.")).toBeVisible();
      await page.getByRole("button", { name: "Undo", exact: true }).filter({ hasText: "Undo" }).click();
      await expect(typeField(panel)).toContainText("List of String");
      await expect(panel.getByRole("textbox", { name: "Item 1", exact: true })).toHaveValue("urgent");
    });

    test("deletes a variable and brings it back", async ({ page }) => {
      await addDeclaration(page, "variable", "Customer");
      await addDeclaration(page, "variable", "Total");
      await (await openDeclaration(page, "Customer")).getByRole("button", { name: "Delete variable", exact: true }).click();
      await expect(declarationRow(page, "Total")).toBeFocused();
      const notice = page.getByRole("status").filter({ hasText: "Deleted Customer." });
      await expect(notice).toBeInViewport({ ratio: 1 });
      const { x, width: noticeWidth } = (await notice.boundingBox())!;
      expect(width - x - noticeWidth).toBeGreaterThanOrEqual(x);
      await page.getByRole("button", { name: "Undo", exact: true }).filter({ hasText: "Undo" }).click();
      await expect(declarationPanel(page, "Customer")).toBeVisible();
      await closeDeclaration(page);
      await expect(page.locator("[data-declaration-key]:visible").getByRole("rowheader")).toHaveText(["Customer", "Total"]);
    });
  });
}
