import { expect, type Page, type TestInfo } from "@playwright/test";
import { readActiveTab } from "../areaNavigation";
import { activityEditorViews, editorTitle, expectSaved, openContractMember } from "../workflowEditor";

/** Records live only in the runner-owned disposable Workbench store, which is removed at teardown. */
export async function activityDefinitionTitleJourney(page: Page, info: TestInfo, capture: (page: Page, info: TestInfo, name: string) => Promise<void>) {
  await page.goto("/workflows/activity-definitions");
  await page.locator(".studio-page-header").getByRole("button", { name: "New activity definition", exact: true }).click();
  const name = `Activity identity ${info.project.name} ${Date.now()}`;
  await page.getByRole("textbox", { name: "Display name", exact: true }).fill(name);
  const provider = page.getByRole("combobox", { name: "Implementation type", exact: true });
  if (await provider.count()) {
    const graph = provider.locator('option[value^="elsa.activity-graph|"]');
    await provider.selectOption((await graph.first().getAttribute("value"))!);
  }
  await page.locator("label.wf-root-card").filter({ has: page.getByRole("radio", { name: "Sequence", exact: true }) }).click();
  await page.getByRole("button", { name: "Create", exact: true }).click();
  const title = editorTitle(page);
  await expect(title).toHaveText(name);
  await expect.poll(() => readActiveTab(page)).toBe(`${name} · Draft`);
  const editor = new URL(page.url());
  const definitionId = editor.searchParams.get("definition");
  const draftId = editor.searchParams.get("draft");
  expect(definitionId).toBeTruthy(); expect(draftId).toBeTruthy();
  await capture(page, info, "activity-created");
  const moreActions = page.getByRole("button", { name: "More activity actions", exact: true });
  await moreActions.press("Enter");
  await expect(page.getByRole("menuitem", { name: "Versions", exact: true })).toBeVisible();
  await capture(page, info, "activity-more-actions");
  await page.keyboard.press("Escape");
  await expect(moreActions).toBeFocused();

  const views = activityEditorViews(page);
  const canvas = page.getByRole("region", { name: "Activity designer canvas", exact: true });
  for (const id of ["designer", "inputs", "outputs", "outcomes", "variables", "designer"]) {
    const target = views.locator(`[data-tab-id="${id}"]`);
    await target.click();
    await expect(target).toHaveAttribute("aria-selected", "true");
    await expect(canvas).toBeVisible({ visible: id === "designer" });
    await capture(page, info, `activity-tabs-${id}`);
  }
  await views.locator('[data-tab-id="designer"]').press("ArrowRight");
  await expect(views.locator('[data-tab-id="inputs"]')).toBeFocused();

  // Ordinary input contract editing against the real capability and property editor catalog.
  await views.locator('[data-tab-id="inputs"]').click();
  const addInput = page.getByRole("button", { name: "Add input", exact: true });
  await addInput.click();
  const newInput = page.getByRole("textbox", { name: "Input name", exact: true });
  await expect(newInput).toBeFocused();
  await newInput.fill("Notes");
  await newInput.press("Enter");
  const row = page.locator("tr[data-contract-row-kind='input'][data-contract-reference-key='notes']");
  const inputName = row.getByRole("textbox", { name: "Name", exact: true });
  await expect(inputName).toBeFocused();
  await inputName.fill("");
  await expect(inputName).toHaveAttribute("aria-invalid", "true");
  await expect(row.getByRole("alert")).toHaveText("Enter a name.");
  await capture(page, info, "input-invalid-name");
  await inputName.fill("Notes entry");
  await inputName.press("Enter");
  await expectSaved(page);
  await row.getByRole("combobox", { name: "Type", exact: true }).selectOption("String");
  const { details, toggle } = await openContractMember(page, "input", "Notes entry");
  const defaultMode = details.getByRole("combobox", { name: "Default", exact: true });
  await defaultMode.selectOption("literal");
  await expect(details.getByRole("textbox", { name: "Default value", exact: true })).toHaveValue("");
  await expect(row).toContainText("Empty text");
  await expectSaved(page);
  await capture(page, info, "input-empty-string-default");
  const advanced = details.getByRole("button", { name: "Advanced", exact: true });
  await advanced.press("Enter");
  const editorHint = details.getByRole("combobox", { name: "Editor", exact: true });
  await editorHint.selectOption("multiline");
  await expectSaved(page);
  await capture(page, info, "input-installed-hint");
  await defaultMode.selectOption("null");
  await expectSaved(page);
  await capture(page, info, "input-null-default");
  await toggle.press("Enter");
  await expect(details).toBeHidden();
  await expect(toggle).toBeFocused();
  await capture(page, info, "input-compact-list");
  await page.reload();
  await views.locator('[data-tab-id="inputs"]').click();
  await toggle.press("Enter");
  await expect(defaultMode).toHaveValue("null");
  await defaultMode.selectOption("none");
  await expectSaved(page);
  await page.reload();
  await views.locator('[data-tab-id="inputs"]').click();
  await toggle.press("Enter");
  await expect(defaultMode).toHaveValue("none");
  await advanced.press("Enter");
  await expect(editorHint).toHaveValue("multiline");
  await capture(page, info, "input-reopened");
  await views.locator('[data-tab-id="designer"]').click();

  for (const state of ["activity-reloaded", "activity-reopened"]) {
    if (state === "activity-reloaded") await page.reload();
    else {
      await page.goto("/workflows/activity-definitions");
      await page.goto(editor.href);
    }
    await expect(title).toHaveText(name);
    await expect.poll(() => readActiveTab(page)).toBe(`${name} · Draft`);
    expect(new URL(page.url()).searchParams.get("definition")).toBe(definitionId);
    expect(new URL(page.url()).searchParams.get("draft")).toBe(draftId);
    await expect(canvas).toBeVisible();
    await capture(page, info, state);
  }
}
