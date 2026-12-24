import { expect, test, type Locator, type Page, type TestInfo } from "@playwright/test";

// #6391: the workflow toolbar lays out by the width of its editor, not of the window. At every width a short status
// reads in full, the action group stays inside the toolbar, the title keeps room to be recognised, and the layout is
// the one the editor's width calls for: one row from 1040px, the title and status sharing a row above the actions from
// 660px, and a stack below that. In this fixture the editor is as wide as the window unless a case narrows it, the way
// Studio's sidebar does.
const widths = [1600, 1280, 1150, 1100, 1040, 1039, 1024, 900, 768, 700, 660, 659, 640, 620, 600, 480, 390, 360];
const narrowedEditors = [{ window: 1400, editor: 880 }, { window: 1400, editor: 600 }];
const warning = "Can't paste activities from another workflow yet.";

test.use({ trace: "retain-on-failure" });

async function box(locator: Locator) {
  const bounds = await locator.boundingBox();
  expect(bounds).not.toBeNull();
  return bounds!;
}

const middle = (bounds: { y: number; height: number }) => bounds.y + bounds.height / 2;

async function expectLayout(page: Page, label: string, attention: boolean, twoRowsAtAnyWidth = false) {
  const toolbar = page.locator(".wf-workflow-toolbar");
  const editor = await box(page.locator(".wf-editor").filter({ has: toolbar }));
  const identity = await box(toolbar.locator(".wf-editor-identity"));
  const status = await box(toolbar.locator(".wf-editor-save-status"));
  const actions = await box(toolbar.locator(".wf-editor-actions"));
  const below = (upper: { y: number; height: number }, lower: { y: number }) => lower.y >= upper.y + upper.height - 0.5;
  if (editor.width >= 1040 && !twoRowsAtAnyWidth) {
    expect(Math.abs(middle(actions) - middle(identity)), `${label}: one row for the title and actions`).toBeLessThan(2);
    if (attention) expect(below(actions, status), `${label}: the warning has a row of its own`).toBe(true);
    else expect(Math.abs(middle(status) - middle(identity)), `${label}: the status shares the row`).toBeLessThan(2);
  } else if (editor.width >= 660) {
    expect(below(identity, actions), `${label}: the actions have a row of their own`).toBe(true);
    if (attention) expect(below(actions, status), `${label}: the warning has a row of its own`).toBe(true);
    else expect(Math.abs(middle(status) - middle(identity)), `${label}: the status shares the title's row`).toBeLessThan(2);
  } else {
    expect(below(identity, status) && below(status, actions), `${label}: title, status and actions stack`).toBe(true);
  }
}

async function expectToolbarFits(page: Page, info: TestInfo, label: string, status: string, name: string, twoRowsAtAnyWidth = false) {
  const toolbar = page.locator(".wf-workflow-toolbar");
  const statusText = toolbar.locator(".wf-editor-save-status > span");
  await expect(statusText).toHaveText(status);
  await expect.poll(() => statusText.evaluate(text => text.scrollWidth <= text.clientWidth),
    { message: `"${status}" is not truncated at ${label}` }).toBe(true);

  const bar = await box(toolbar);
  const actions = await box(toolbar.locator(".wf-editor-actions"));
  expect(actions.x, `actions start inside the toolbar at ${label}`).toBeGreaterThanOrEqual(bar.x - 0.5);
  expect(actions.x + actions.width, `actions end inside the toolbar at ${label}`).toBeLessThanOrEqual(bar.x + bar.width + 0.5);
  await expect(page.getByRole("button", { name: "More workflow actions", exact: true })).toBeInViewport({ ratio: 1 });

  // The title's column keeps room for the Working draft chip and the start of the name. (In Studio the breadcrumbs move to the
  // shell header; this fixture renders them in the same column, so the column is measured, not the name.)
  const identity = await box(toolbar.locator(".wf-editor-identity"));
  expect(identity.width, `the title keeps room at ${label}`).toBeGreaterThanOrEqual(Math.min(140, bar.width / 3));

  await expectLayout(page, label, name === "warning", twoRowsAtAnyWidth);

  const capture = info.outputPath(`${name}-${label}.png`);
  await toolbar.screenshot({ path: capture });
  await info.attach(`${name}-${label}.png`, { path: capture, contentType: "image/png" });
}

async function canvasShortcut(page: Page, key: "d" | "v") {
  await page.locator(".wf-canvas .react-flow__node[data-id='write-one']").evaluate((element, pressed) => {
    element.dispatchEvent(new KeyboardEvent("keydown", {
      key: pressed, code: `Key${pressed.toUpperCase()}`, ctrlKey: true, bubbles: true, cancelable: true, composed: true
    }));
  }, key);
}

async function checkBothStatuses(page: Page, info: TestInfo, window: number, label: string, editor?: number) {
  // A copy recorded in another workflow, so a paste here is refused with a warning. Every format the record has had
  // is seeded, so the case holds on either side of #6382, which moved it to a scoped localStorage key with a tab ID.
  await page.addInitScript(() => {
    const origin = { resourceKind: "workflow", definitionId: "another-workflow", count: 2 };
    sessionStorage.setItem("elsa.studio.activityClipboard.copyOrigin", JSON.stringify(origin));
    localStorage.setItem("elsa.studio.activityClipboard.copyOrigin", JSON.stringify(origin));
    localStorage.setItem(`elsa.studio.activityClipboard.copyOrigin:${JSON.stringify(["", "anonymous", "default"])}`,
      JSON.stringify({ ...origin, tabId: "another-tab" }));
  });
  await page.setViewportSize({ width: window, height: 900 });
  await page.goto("/?mode=activity-duplicate-editor&theme=light");
  if (editor) await page.addStyleTag({ content: `.activity-duplicate-editor .wf-editor { width: ${editor}px; }` });
  const node = page.locator(".wf-canvas .react-flow__node[data-id='write-one']");
  await expect(node).toBeVisible({ timeout: 15_000 });
  if (editor) expect(Math.round((await box(page.locator(".wf-editor").filter({ has: page.locator(".wf-workflow-toolbar") }))).width),
    "the editor is narrower than the window").toBe(editor);

  await canvasShortcut(page, "v");
  await expect(page.locator(".wf-workflow-toolbar .wf-editor-save-status")).toHaveAttribute("data-attention", "true");
  await expectToolbarFits(page, info, label, warning, "warning");

  await node.focus();
  await page.keyboard.press("Enter");
  await expect(node).toHaveAttribute("aria-pressed", "true");
  await canvasShortcut(page, "d");
  await expect(page.locator(".wf-workflow-toolbar .wf-editor-save-status")).not.toHaveAttribute("data-attention", "true");
  await expectToolbarFits(page, info, label, "Duplicated 1 activity.", "quiet");
}

for (const width of widths) {
  test(`the workflow toolbar fits its status and actions at ${width}px`, async ({ page }, info) => {
    await checkBothStatuses(page, info, width, `${width}px`);
  });
}

for (const { window, editor } of narrowedEditors) {
  test(`the workflow toolbar follows a ${editor}px editor in a ${window}px window`, async ({ page }, info) => {
    await checkBothStatuses(page, info, window, `${editor}px-in-${window}px`, editor);
  });
}

// A direct BPMN publication adds up to three actions, so its toolbar keeps two rows even where one row would fit the
// usual actions. This fixture has no BPMN root, so the test adds the publication's two common actions itself.
for (const width of [1600, 1100]) {
  test(`a toolbar with a BPMN publication keeps two rows at ${width}px`, async ({ page }, info) => {
    await page.setViewportSize({ width, height: 900 });
    await page.goto("/?mode=activity-duplicate-editor&theme=light");
    const node = page.locator(".wf-canvas .react-flow__node[data-id='write-one']");
    await expect(node).toBeVisible({ timeout: 15_000 });
    await node.focus();
    await page.keyboard.press("Enter");
    await canvasShortcut(page, "d");
    await expect(page.locator(".wf-workflow-toolbar .wf-editor-save-status > span")).toHaveText("Duplicated 1 activity.");
    await page.locator(".wf-workflow-toolbar .wf-editor-actions").evaluate(actions => {
      const publication = document.createElement("span");
      publication.className = "wf-direct-bpmn-publication";
      for (const label of ["Publish BPMN", "BPMN processes"]) {
        const button = document.createElement("button");
        button.type = "button";
        button.textContent = label;
        publication.append(button);
      }
      actions.insertBefore(publication, actions.children[2] ?? null);
    });
    await expect(page.locator(".wf-workflow-toolbar .wf-direct-bpmn-publication")).toHaveCount(1);
    await expectToolbarFits(page, info, `bpmn-${width}px`, "Duplicated 1 activity.", "quiet", true);
    await expect(page.locator(".wf-workflow-toolbar .wf-direct-bpmn-publication")).toHaveCount(1);
  });
}
