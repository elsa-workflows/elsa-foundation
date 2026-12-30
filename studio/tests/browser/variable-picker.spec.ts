import { expect, test } from "@playwright/test";
import { chooseVariable, closeDeclaration, openDeclaration, openVariableChoices, typeField, variableField } from "../workflowData";
import { editorViews, inspectorTab, untilNextUndoStep } from "../workflowEditor";

for (const width of [390, 1440]) {
  test.describe(`${width}px`, () => {
    test.beforeEach(async ({ page }) => {
      await page.setViewportSize({ width, height: 900 });
    });

    test("captures an output into a variable that it creates, as one step to undo", async ({ page }) => {
      await page.goto("/?mode=activity-duplicate-editor&step-variables");
      await page.getByText("Notify buyer").first().click();
      await inspectorTab(page, "Outputs").click();
      const target = variableField(page, "Status code Capture into");
      await untilNextUndoStep(page);

      const choices = await openVariableChoices(page, target);
      await page.keyboard.type("orderStatus");
      await expect(choices.getByRole("option")).toHaveText(["New variable “orderStatus” Integer"]);
      await page.keyboard.press("Enter");
      await expect(target).toBeFocused();
      await expect(target).toContainText("orderStatus");
      await expect(page.getByText("Created orderStatus as Integer. Change its type or default in Variables.")).toBeVisible();

      await page.getByRole("button", { name: "Undo", exact: true }).click();
      await expect(target).toContainText("Not captured");
      await expect(editorViews(page).getByRole("tab", { name: "Variables", exact: true })).toContainText("0");
      await page.getByRole("button", { name: "Redo", exact: true }).click();
      await expect(target).toContainText("orderStatus");

      await editorViews(page).getByRole("tab", { name: "Variables", exact: true }).click();
      await expect(typeField(await openDeclaration(page, "orderStatus"))).toContainText("Integer");
      await closeDeclaration(page);
    });
  });
}

test("captures an output of a step in a reusable activity into a new variable", async ({ page }) => {
  await page.setViewportSize({ width: 1440, height: 900 });
  await page.goto("/?mode=activity-duplicate-editor&step-variables&host=activity");
  await page.locator(".wf-sequence-step").first().click();
  await inspectorTab(page, "Outputs").click();
  const target = variableField(page, "Status code Capture into");
  const choices = await openVariableChoices(page, target);
  await page.keyboard.type("orderStatus");
  await expect(choices.getByRole("option")).toHaveText(["New variable “orderStatus” Integer"]);
  await page.keyboard.press("Enter");
  await expect(target).toContainText("orderStatus");
  await page.getByRole("button", { name: "Undo", exact: true }).click();
  await expect(target).toContainText("Not captured");
  await page.getByRole("button", { name: "Redo", exact: true }).click();
  await expect(target).toContainText("orderStatus");
  // The new variable is offered to the next choice as well.
  await chooseVariable(page, target, "orderStatus");
});

test("keeps long names inside the inspector, and Tab goes on from the field", async ({ page }) => {
  await page.setViewportSize({ width: 390, height: 900 });
  await page.goto("/?mode=activity-duplicate-editor&step-variables");
  await page.getByText("Notify buyer").first().click();
  await inspectorTab(page, "Outputs").click();
  const target = variableField(page, "Status code Capture into");
  await openVariableChoices(page, target);
  const name = "customerOrder".repeat(12);
  await page.keyboard.type(name);
  await page.keyboard.press("Enter");
  await expect(target).toContainText(name);
  const [row, field] = await Promise.all([page.locator(".wf-output-row").boundingBox(), target.boundingBox()]);
  expect(row!.x + row!.width).toBeLessThanOrEqual(390);
  expect(field!.x + field!.width).toBeLessThan(row!.x + row!.width);

  const choices = await openVariableChoices(page, target);
  await page.keyboard.press("Tab");
  await expect(choices).toBeHidden();
  await expect(target).not.toBeFocused();
  await expect(page.locator("body")).not.toBeFocused();
});

test("binds an input to a variable that it creates", async ({ page }) => {
  await page.setViewportSize({ width: 1440, height: 900 });
  await page.goto("/?mode=activity-duplicate-editor&step-variables");
  await page.getByText("Notify buyer").first().click();
  await page.locator("button.wf-syntax-picker-trigger").first().click();
  await page.getByRole("option", { name: /^Variable/ }).click();
  await page.getByRole("button", { name: "Replace value", exact: true }).click();
  const field = variableField(page, "Text");
  await openVariableChoices(page, field);
  await page.keyboard.type("customer");
  await page.keyboard.press("Enter");
  await expect(field).toContainText("customer");
  await expect(page.getByText(/^Created customer as String\./)).toBeVisible();
});

test("closes the list when a narrower window hides its field", async ({ page }) => {
  const desktop = { width: 1440, height: 900 };
  const phone = { width: 390, height: 900 };
  await page.setViewportSize(phone);
  await page.goto("/?mode=activity-duplicate-editor&step-variables");
  await page.getByText("Notify buyer").first().click();
  // Closing it on a phone makes the canvas its view, so that narrowing the window again hides the field.
  await page.getByRole("button", { name: "Close inspector", exact: true }).click();
  await page.setViewportSize(desktop);
  await inspectorTab(page, "Outputs").click();
  const target = variableField(page, "Status code Capture into");
  const choices = await openVariableChoices(page, target);
  await page.setViewportSize(phone);
  await expect(target).toBeHidden();
  await expect(choices).toBeHidden();
});
