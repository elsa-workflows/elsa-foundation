import { expect, type Locator, type Page } from "@playwright/test";

/** The settings of a variable, input or output, in the panel beside the list. */
export function declarationPanel(page: Page, name: string): Locator {
  return page.getByRole("region", { name, exact: true });
}

/** The row of a variable, input or output in the list of the open view. */
export function declarationRow(page: Page, name: string): Locator {
  return page.locator("[data-declaration-key]:visible").filter({ has: page.getByText(name, { exact: true }) });
}

/** Opens the settings of a variable, input or output. A narrow window shows them in place of the list. */
export async function openDeclaration(page: Page, name: string): Promise<Locator> {
  const panel = declarationPanel(page, name);
  if (!await panel.isVisible()) {
    await closeDeclaration(page);
    await declarationRow(page, name).press("Enter");
  }
  await expect(panel).toBeVisible();
  return panel;
}

export async function closeDeclaration(page: Page) {
  const close = page.locator(".wf-declaration-panel:visible").getByRole("button", { name: "Close", exact: true });
  if (await close.isVisible()) await close.click();
}

/** Adds a declaration in the open view. `configure` fills in more than its name before it is added. */
export async function addDeclaration(page: Page, noun: "variable" | "input" | "output", name: string, configure?: (panel: Locator) => Promise<void>) {
  await closeDeclaration(page);
  await page.getByRole("button", { name: `Add ${noun}`, exact: true }).click();
  const panel = declarationPanel(page, `New ${noun}`);
  await expect(panel.getByRole("textbox", { name: "Name", exact: true })).toBeFocused();
  await panel.getByRole("textbox", { name: "Name", exact: true }).fill(name);
  await configure?.(panel);
  await panel.getByRole("button", { name: `Add ${noun}`, exact: true }).click();
  await closeDeclaration(page);
  await expect(declarationRow(page, name)).toBeVisible();
}

/** The field that shows a type and its collection as one choice, such as "List of String". */
export function typeField(panel: Locator): Locator {
  return panel.getByRole("button", { name: /^Type / });
}

/** The field that chooses a variable, such as "Value" or, on the Outputs tab, "Data Capture into". */
export function variableField(scope: Page | Locator, label: string): Locator {
  // The button beside it that changes the expression type carries the label as well.
  return scope.getByRole("button", { name: new RegExp(`^${label} (?!expression syntax)`) });
}

/** Opens the choices of a variable field. Typing a name that is not among them offers a new variable. */
export async function openVariableChoices(page: Page, field: Locator): Promise<Locator> {
  await field.click();
  const choices = page.getByRole("dialog", { name: "Choose a variable", exact: true });
  await expect(choices.getByRole("combobox")).toBeFocused();
  return choices;
}

export async function chooseVariable(page: Page, field: Locator, name: string) {
  const choices = await openVariableChoices(page, field);
  await choices.getByRole("combobox").fill(name);
  await choices.getByRole("option", { name: new RegExp(`^${name} `) }).click();
  await expect(field).toContainText(name);
}

export async function chooseType(panel: Locator, name: string) {
  await typeField(panel).click();
  await panel.page().getByRole("dialog", { name: "Choose a type", exact: true }).getByRole("option", { name, exact: true }).click();
  await expect(typeField(panel)).toContainText(name);
}
