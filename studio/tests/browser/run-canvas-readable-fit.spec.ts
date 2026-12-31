import { expect, test, type Locator } from "@playwright/test";

// A run canvas opens with the whole workflow in view while its activities stay recognisable. When they
// would get too small, as on a phone, it shows a full-size part from the first activity on, with
// outcome labels at a readable rendered size (>= 10px, #4064). Fit View still gives the full overview.
// #4196: on a short phone-width pane the zoom controls must not cover an activity card either.
// "narrow-short" shrinks the window until the run canvas pane is as short as the run workbench allows
// (its minimum height is 400px). readOnlyMinimap.test.ts holds the shorter 245px pane that #4196 reported.
const viewports: { name: string; width: number; height: number; paneHeight?: number }[] = [
  { name: "narrow", width: 360, height: 900 },
  { name: "narrow-short", width: 360, height: 900, paneHeight: 400 }
];
const outcomes = ["Approve", "Reject", "Unmatched"];

const renderedFont = (label: Locator) => label.evaluate(element => {
  const viewport = element.closest(".react-flow__viewport");
  if (!viewport) throw new Error("Run canvas viewport is unavailable");
  const matrix = new DOMMatrixReadOnly(getComputedStyle(viewport).transform);
  return Number.parseFloat(getComputedStyle(element).fontSize) * Math.hypot(matrix.a, matrix.b);
});

type Box = { x: number; y: number; width: number; height: number };
const overlaps = (a: Box, b: Box) => a.x < b.x + b.width && a.x + a.width > b.x && a.y < b.y + b.height && a.y + a.height > b.y;

/** Ids of the activity cards that the floating zoom controls cover. */
const cardsUnderControls = async (canvas: Locator) => {
  const controls = await canvas.locator(".react-flow__controls").boundingBox();
  if (!controls) throw new Error("Run canvas zoom controls are unavailable");
  const cards = await Promise.all((await canvas.locator(".react-flow__node").all())
    .map(async card => ({ id: await card.getAttribute("data-id"), box: await card.boundingBox() })));
  return cards.filter(card => card.box && overlaps(card.box, controls)).map(card => card.id);
};

/** Ids of the activity cards that are not fully inside the pane. */
const activitiesOutside = async (canvas: Locator) => {
  const pane = (await canvas.locator(".react-flow__pane").boundingBox())!;
  const cards = await Promise.all((await canvas.locator(".react-flow__node").all())
    .map(async card => ({ id: await card.getAttribute("data-id"), box: (await card.boundingBox())! })));
  return cards.filter(({ box }) => box.x < pane.x || box.y < pane.y
    || box.x + box.width > pane.x + pane.width || box.y + box.height > pane.y + pane.height).map(card => card.id);
};

for (const width of [1280, 1440]) {
  test(`run canvas opens with the whole workflow in view (${width}px)`, async ({ page }) => {
    await page.setViewportSize({ width, height: 900 });
    await page.goto("/?mode=activity-duplicate-editor&host=instance&run-canvas=unique&adaptive-ports=outcomes&theme=light");
    const canvas = page.getByRole("region", { name: "Workflow run canvas", exact: true });
    await expect(canvas.locator(".react-flow__node")).toHaveCount(3);
    await expect.poll(() => activitiesOutside(canvas)).toEqual([]);
    await expect.poll(() => cardsUnderControls(canvas)).toEqual([]);
  });
}

for (const viewport of viewports) {
  for (const theme of ["light", "dark"]) {
    test(`run canvas opens with a readable part on a narrow pane (${viewport.name}, ${theme})`, async ({ page }, testInfo) => {
      await page.setViewportSize({ width: viewport.width, height: viewport.height });
      await page.goto(`/?mode=activity-duplicate-editor&host=instance&run-canvas=unique&adaptive-ports=outcomes&theme=${theme}`);
      const canvas = page.getByRole("region", { name: "Workflow run canvas", exact: true });
      const pane = canvas.locator(".react-flow__pane");
      const task = canvas.locator('.react-flow__node[data-id="write-one"]');
      const label = (name: string) => task.locator(".wf-node-port-label").filter({ hasText: new RegExp(`^${name}$`) });
      await expect(task.locator('.source[data-handleid="Unmatched"]')).toBeAttached();
      if (viewport.paneHeight) {
        // The untouched first view re-fits when the pane shrinks, as it does when run feedback appears.
        // Shrink the window by the pane's surplus until the pane is the target height, in case
        // something around the canvas (a loading note) changes its height between measurements.
        const target = viewport.paneHeight;
        let windowHeight = viewport.height;
        await expect.poll(async () => {
          const paneHeight = Math.round((await pane.boundingBox())?.height ?? 0);
          if (Math.abs(paneHeight - target) <= 1) return true;
          windowHeight -= paneHeight - target;
          await page.setViewportSize({ width: viewport.width, height: windowHeight });
          return false;
        }, { message: `run canvas pane is ${target}px tall` }).toBe(true);
      }

      const fonts: Record<string, number> = {};
      for (const name of outcomes) {
        await expect(label(name)).toBeVisible();
        await expect.poll(() => renderedFont(label(name))).toBeGreaterThanOrEqual(10);
        fonts[name] = await renderedFont(label(name));
        // The readable first view shows the labels themselves, not just a readable scale.
        await expect.poll(async () => {
          const box = await label(name).boundingBox();
          const bounds = await pane.boundingBox();
          // The zoom controls and the MiniMap (three nodes here) float over the pane; a label under one is not readable.
          const panels = await Promise.all((await canvas.locator(".react-flow__controls:visible, .react-flow__minimap:visible").all()).map(panel => panel.boundingBox()));
          const underPanel = panels.some(panel => box && panel && box.x < panel.x + panel.width && box.x + box.width > panel.x
            && box.y < panel.y + panel.height && box.y + box.height > panel.y);
          return Boolean(box && bounds && !underPanel && box.x >= bounds.x && box.x + box.width <= bounds.x + bounds.width
            && box.y >= bounds.y && box.y + box.height <= bounds.y + bounds.height);
        }, { message: `${name} label is inside the run canvas and clear of its controls and MiniMap` }).toBe(true);
      }
      await expect.poll(() => cardsUnderControls(canvas), { message: "no activity card is under the zoom controls in the first view" }).toEqual([]);
      await testInfo.attach("initial-outcome-font.json", { body: JSON.stringify(fonts), contentType: "application/json" });
      await page.screenshot({ path: testInfo.outputPath(`initial-${viewport.name}-${theme}.png`) });

      // Fit View remains the whole-graph overview the user asks for.
      await canvas.getByRole("button", { name: "Fit View", exact: true }).click();
      await expect.poll(() => activitiesOutside(canvas)).toEqual([]);
      await expect.poll(() => cardsUnderControls(canvas), { message: "no activity card is under the zoom controls after Fit View" }).toEqual([]);
      await page.screenshot({ path: testInfo.outputPath(`fit-view-${viewport.name}-${theme}.png`) });
    });
  }
}
