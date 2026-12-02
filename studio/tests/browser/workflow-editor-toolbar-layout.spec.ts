import { expect, test, type Locator, type Page, type TestInfo } from "@playwright/test";

// #6391: the workflow toolbar lays out by the width of its editor. At every width the status reads in full, the action
// group stays inside the toolbar, and the title keeps room to be recognised. The fixture has no shell sidebar, so the
// editor is as wide as the viewport.
const widths = [1600, 1280, 1150, 1101, 1100, 1024, 900, 768, 700, 660, 659, 640, 620, 600, 480, 390, 360];
const warning = "Can't paste activities from another workflow yet.";

test.use({ trace: "retain-on-failure" });

async function box(locator: Locator) {
  const bounds = await locator.boundingBox();
  expect(bounds).not.toBeNull();
  return bounds!;
}

async function expectToolbarFits(page: Page, info: TestInfo, width: number, status: string, name: string) {
  const toolbar = page.locator(".wf-workflow-toolbar");
  const statusText = toolbar.locator(".wf-editor-save-status > span");
  await expect(statusText).toHaveText(status);
  await expect.poll(() => statusText.evaluate(text => text.scrollWidth <= text.clientWidth),
    { message: `"${status}" is not truncated at ${width}px` }).toBe(true);

  const bar = await box(toolbar);
  const actions = await box(toolbar.locator(".wf-editor-actions"));
  expect(actions.x, `actions start inside the toolbar at ${width}px`).toBeGreaterThanOrEqual(bar.x - 0.5);
  expect(actions.x + actions.width, `actions end inside the toolbar at ${width}px`).toBeLessThanOrEqual(bar.x + bar.width + 0.5);
  await expect(page.getByRole("button", { name: "More workflow actions", exact: true })).toBeInViewport({ ratio: 1 });

  // The title's column keeps room for the Draft chip and the start of the name. (In Studio the breadcrumbs move to the
  // shell header; this fixture renders them in the same column, so the column is measured, not the name.)
  const identity = await box(toolbar.locator(".wf-editor-identity"));
  expect(identity.width, `the title keeps room at ${width}px`).toBeGreaterThanOrEqual(Math.min(140, width / 3));

  const capture = info.outputPath(`${name}-${width}.png`);
  await toolbar.screenshot({ path: capture });
  await info.attach(`${name}-${width}.png`, { path: capture, contentType: "image/png" });
}

async function canvasShortcut(page: Page, key: "d" | "v") {
  await page.locator(".wf-canvas .react-flow__node[data-id='write-one']").evaluate((element, pressed) => {
    element.dispatchEvent(new KeyboardEvent("keydown", {
      key: pressed, code: `Key${pressed.toUpperCase()}`, ctrlKey: true, bubbles: true, cancelable: true, composed: true
    }));
  }, key);
}

for (const width of widths) {
  test(`the workflow toolbar fits its status and actions at ${width}px`, async ({ page }, info) => {
    // A copy recorded in another workflow of this tab, so a paste here is refused with a warning.
    await page.addInitScript(() => sessionStorage.setItem("elsa.studio.activityClipboard.copyOrigin",
      JSON.stringify({ resourceKind: "workflow", definitionId: "another-workflow", count: 2 })));
    await page.setViewportSize({ width, height: 900 });
    await page.goto("/?mode=activity-duplicate-editor&theme=light");
    const node = page.locator(".wf-canvas .react-flow__node[data-id='write-one']");
    await expect(node).toBeVisible({ timeout: 15_000 });

    await canvasShortcut(page, "v");
    await expect(page.locator(".wf-workflow-toolbar .wf-editor-save-status")).toHaveAttribute("data-attention", "true");
    await expectToolbarFits(page, info, width, warning, "warning");

    await node.focus();
    await page.keyboard.press("Enter");
    await expect(node).toHaveAttribute("aria-pressed", "true");
    await canvasShortcut(page, "d");
    await expect(page.locator(".wf-workflow-toolbar .wf-editor-save-status")).not.toHaveAttribute("data-attention", "true");
    await expectToolbarFits(page, info, width, "Duplicated 1 activity.", "quiet");
  });
}
