import { expect, type Page, type TestInfo } from "@playwright/test";
import { readActiveTab } from "../areaNavigation";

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
  const title = page.locator("#activity-draft-title");
  await expect(title).toHaveText(name);
  await expect.poll(() => readActiveTab(page)).toBe(`${name} · Draft`);
  const editor = new URL(page.url());
  const definitionId = editor.searchParams.get("definition");
  const draftId = editor.searchParams.get("draft");
  expect(definitionId).toBeTruthy(); expect(draftId).toBeTruthy();
  await capture(page, info, "activity-created");
  const moreActions = page.locator(".ad-authoring-more-actions > summary");
  await moreActions.press("Enter");
  await page.locator(".ad-authoring-advanced > summary").press("Enter");
  await page.getByRole("button", { name: "Validate saved revision", exact: true }).press("Enter");
  await expect(moreActions).toBeFocused();
  await expect(page.locator(".ad-authoring-more-actions")).toHaveJSProperty("open", true);
  await capture(page, info, "activity-more-actions");
  await page.keyboard.press("Escape");
  await expect(page.locator(".ad-authoring-more-actions")).toHaveJSProperty("open", false);

  const views = page.getByRole("tablist", { name: "Activity Definition authoring views" });
  const geometry = () => views.evaluate(element => {
    const box = element.getBoundingClientRect(), style = getComputedStyle(element);
    return { x: box.x, y: box.y, width: box.width, height: box.height, padding: style.padding, margin: style.margin,
      buttons: Array.from(element.querySelectorAll("button"), button => {
        const bounds = button.getBoundingClientRect();
        return { x: bounds.x - box.x + element.scrollLeft, y: bounds.y, width: bounds.width, height: bounds.height };
      }) };
  });
  const designerGeometry = await geometry();
  let interfaceGeometry: Awaited<ReturnType<typeof geometry>> | undefined;
  const graph = page.locator(".ad-graph-workspace");
  await graph.evaluate(element => element.setAttribute("data-interface-journey", "mounted"));
  for (const id of ["designer", "inputs", "outputs", "outcomes", "variables", "designer"]) {
    const target = views.locator(`[data-tab-id="${id}"]`);
    await target.click();
    await expect(target).toHaveAttribute("aria-selected", "true");
    await expect.poll(() => target.evaluate(button => {
      const viewport = button.closest('[role="tablist"]')!.getBoundingClientRect();
      const bounds = button.getBoundingClientRect();
      return bounds.left >= viewport.left - 1 && bounds.right <= viewport.right + 1;
    })).toBe(true);
    await expect(graph).toHaveAttribute("data-interface-journey", "mounted");
    if (id === "designer") {
      expect(await geometry()).toEqual(designerGeometry);
    } else {
      await expect(graph.locator(".wf-palette")).toBeHidden();
      await expect(graph.locator(".wf-inspector")).toBeHidden();
      const current = await geometry();
      if (interfaceGeometry) expect(current).toEqual(interfaceGeometry);
      else interfaceGeometry = current;
    }
    await capture(page, info, `activity-tabs-${id}`);
  }
  // Arrow navigation must preserve focus and geometry too.
  await views.locator('[data-tab-id="designer"]').focus();
  await page.keyboard.press("ArrowRight");
  await expect(views.locator('[data-tab-id="inputs"]')).toBeFocused();
  expect(await geometry()).toEqual(interfaceGeometry);
  await views.locator('[data-tab-id="designer"]').click();
  await expect(page.getByRole("region", { name: "Provider implementation editor", exact: true })).toBeVisible();


  // Ordinary input contract editing against the real capability and property editor catalog.
  await views.locator('[data-tab-id="inputs"]').click();
  const addInput = page.getByRole("button", { name: "Add input", exact: true });
  await addInput.click();
  const newInput = page.getByRole("textbox", { name: "Input name", exact: true });
  await expect(newInput).toBeFocused();
  await newInput.fill("Notes");
  await newInput.press("Enter");
  const row = page.locator("tr[data-contract-row-kind='input'][data-contract-reference-key='notes']");
  const pane = page.locator("section[data-contract-kind='input'][data-contract-reference-key='notes']");
  await expect(row.locator("input, select")).toHaveCount(0);
  const inputName = pane.getByRole("textbox", { name: "Name", exact: true });
  await expect(inputName).toBeFocused();
  await inputName.fill("");
  await pane.getByRole("button", { name: "Done editing", exact: true }).click();
  await expect(pane).toBeVisible();
  await expect(inputName).toBeFocused();
  await expect(inputName).toHaveAttribute("aria-invalid", "true");
  await expect(pane.getByRole("alert")).toContainText("Name cannot be blank");
  await capture(page, info, "input-invalid-name");
  await inputName.fill("Notes entry");
  await inputName.press("Enter");
  await expect(page.locator(".wf-editor-save-status")).toHaveText("Saved");
  await pane.getByRole("combobox", { name: "Type", exact: true }).selectOption("String");
  const defaultMode = pane.getByRole("combobox", { name: "Default", exact: true });
  await defaultMode.selectOption("literal");
  const defaultValue = pane.getByRole("textbox", { name: "Value", exact: true });
  await expect(defaultValue).toHaveValue("");
  await pane.getByRole("button", { name: "Apply default", exact: true }).click();
  await expect(page.locator(".wf-editor-save-status")).toHaveText("Saved");
  await capture(page, info, "input-empty-string-default");
  await defaultValue.fill("Unapplied replacement");
  await pane.getByRole("button", { name: "Discard default changes", exact: true }).click();
  await expect(defaultValue).toHaveValue("");
  await pane.getByRole("tab", { name: "Presentation", exact: true }).click();
  const search = pane.getByRole("searchbox", { name: "Search editor hints", exact: true });
  await search.fill("multi");
  const hint = pane.getByRole("combobox", { name: "UI hint", exact: true });
  await hint.selectOption("multiline");
  await expect(page.locator(".wf-editor-save-status")).toHaveText("Saved");
  await capture(page, info, "input-installed-hint");
  await pane.getByRole("tab", { name: "General", exact: true }).click();
  await expect(defaultMode.locator('option[value="null"]')).toBeEnabled();
  await defaultMode.selectOption("null");
  await pane.getByRole("button", { name: "Apply default", exact: true }).click();
  await expect(page.locator(".wf-editor-save-status")).toHaveText("Saved");
  await capture(page, info, "input-null-default");
  await pane.getByRole("button", { name: "Done editing", exact: true }).click();
  const edit = row.getByRole("button", { name: "Edit input Notes entry", exact: true });
  await expect(edit).toBeFocused();
  await capture(page, info, "input-compact-list");
  await page.reload();
  await views.locator('[data-tab-id="inputs"]').click();
  await edit.click();
  await expect(defaultMode).toHaveValue("null");
  await defaultMode.selectOption("none");
  await pane.getByRole("button", { name: "Apply default", exact: true }).click();
  await expect(page.locator(".wf-editor-save-status")).toHaveText("Saved");
  await page.reload();
  await views.locator('[data-tab-id="inputs"]').click();
  await edit.click();
  await expect(defaultMode).toHaveValue("none");
  await pane.getByRole("tab", { name: "Presentation", exact: true }).click();
  await expect(hint).toHaveValue("multiline");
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
    await expect(page.getByRole("region", { name: "Provider implementation editor", exact: true })).toBeVisible();
    await capture(page, info, state);
  }
}
