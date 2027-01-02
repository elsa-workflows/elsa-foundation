import { expect, type Locator, type Page } from "@playwright/test";

function button(page: Page, name: string) {
  return page.getByRole("button", { name, exact: true });
}

// A wide window has a collapsible panel on each side of the canvas; a phone opens one at a time as a sheet.
export function inspectorOpener(page: Page) {
  return button(page, "Expand inspector panel").or(button(page, "Inspector"));
}

export function inspectorCloser(page: Page) {
  return button(page, "Collapse inspector panel").or(button(page, "Close inspector"));
}

function activitiesCloser(page: Page) {
  return button(page, "Collapse activities panel").or(button(page, "Close activities"));
}

export async function openInspector(page: Page) {
  // Switching back to Designer can leave both controls absent until the canvas mounts.
  const opener = inspectorOpener(page);
  await expect(opener.or(inspectorCloser(page))).toBeVisible();
  if (await opener.isVisible()) await opener.click();
}

export async function closeSidePanels(page: Page) {
  for (const closer of [inspectorCloser(page), activitiesCloser(page)]) {
    // A narrowing layout can close the panel itself between the check and the click; then nothing is left to do.
    if (await closer.isVisible()) await closer.click({ timeout: 5_000 }).catch(async error => { if (await closer.isVisible()) throw error; });
  }
}

/** The tabs of the workflow editor: Designer, Properties, Variables, Inputs, Outputs, Versions and Code. */
export function editorViews(page: Page) {
  return page.getByRole("tablist").filter({ has: page.getByRole("tab", { name: "Versions", exact: true }) });
}

/** What the inspector shows: the name of the selected activity, or "Workflow" when nothing is selected. */
export function inspectorTitle(page: Page) {
  return page.getByRole("complementary", { name: "Inspector", exact: true }).getByRole("heading", { level: 3 });
}

/** The tabs of the reusable activity editor: Designer, Inputs, Outputs, Outcomes, Variables and Code. */
export function activityEditorViews(page: Page) {
  return page.getByRole("tablist").filter({ has: page.getByRole("tab", { name: /^Outcomes/ }) });
}

/** The name of the workflow or the activity that is open in an editor. */
export function editorTitle(page: Page) {
  return page.locator(".studio-editor-header").getByRole("heading", { level: 2 });
}

/** A tab of the inspector: Inputs, Outputs and Settings of the selected activity, or Test run and Triggers of the workflow. */
export function inspectorTab(page: Page, name: string) {
  return page.getByRole("tablist", { name: "Inspector", exact: true }).getByRole("tab", { name, exact: true });
}

/** Picks a command from the "…" menu of the selected activity. */
export async function chooseActivityCommand(page: Page, name: string) {
  await page.getByRole("complementary", { name: "Inspector", exact: true }).getByRole("button", { name: /^More actions for / }).click();
  await page.getByRole("menuitem", { name, exact: true }).click();
}

export function saveStatus(page: Page) {
  return page.locator(".studio-editor-save");
}

export async function expectSaved(page: Page) {
  await expect(saveStatus(page)).toHaveAttribute("data-state", "saved", { timeout: 30_000 });
}

/** Autosave can save the changes first, which takes the button away. */
export async function saveWorkflow(page: Page) {
  await expect(async () => {
    if (await button(page, "Save").isVisible()) await button(page, "Save").click({ timeout: 1_000 });
    await expect(saveStatus(page)).toHaveAttribute("data-state", "saved", { timeout: 5_000 });
  }).toPass({ timeout: 30_000 });
}

export async function setAutosave(page: Page, enabled: boolean) {
  await button(page, "More workflow actions").click();
  const autosave = page.getByRole("menuitemcheckbox", { name: "Autosave", exact: true });
  if (await autosave.getAttribute("aria-checked") !== String(enabled)) await autosave.click();
  await page.keyboard.press("Escape");
}

/** What the last command did or refused, such as "Copied 1 activity." */
export function actionMessage(page: Page) {
  return page.locator(".wf-action-message");
}

export async function reviewPublication(page: Page) {
  await button(page, "Publish options").click();
  await page.getByRole("menuitem", { name: "Review & publish", exact: true }).click();
}

export async function runLiveVersion(page: Page) {
  await button(page, "Test run options").click();
  await page.getByRole("menuitem", { name: /^Run live version/ }).click();
}

export function issuesToggle(page: Page) {
  return page.locator(".studio-editor-status-bar [aria-expanded]");
}

export function issueList(page: Page) {
  return page.getByRole("list", { name: "Issues", exact: true });
}

export async function openIssues(page: Page): Promise<Locator> {
  if (!await issueList(page).isVisible()) await issuesToggle(page).click();
  await expect(issueList(page)).toBeVisible();
  return issueList(page);
}

export async function expectNoIssues(page: Page) {
  await expect(page.locator(".studio-editor-status-bar")).toHaveText("No issues", { timeout: 30_000 });
}

/** An input, output or outcome of a reusable activity: its table row, and the details below it, which this opens. */
export async function openContractMember(page: Page, kind: "input" | "output" | "outcome", name: string) {
  const toggle = page.getByRole("button", { name: new RegExp(`^(Show|Hide) ${kind} details for ${name}$`) });
  if (await toggle.getAttribute("aria-expanded") !== "true") await toggle.press("Enter");
  return { row: page.getByRole("row").filter({ has: toggle }), details: page.getByRole("region", { name: `${name} details`, exact: true }), toggle };
}

/** Edits that follow each other within 250 ms are one undo step. Wait before an edit that must be undone alone. */
export async function untilNextUndoStep(page: Page) {
  await page.waitForTimeout(300);
}
