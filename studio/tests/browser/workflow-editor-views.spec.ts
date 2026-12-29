import { expect, test } from "@playwright/test";
import { editorViews, inspectorOpener } from "../workflowEditor";

for (const theme of ["light", "dark"]) for (const width of [390, 1440]) {
  test(`separates workflow views and retains edited declarations (${theme}, ${width}px)`, async ({ page }, testInfo) => {
    await page.setViewportSize({ width, height: 900 });
    await page.goto(`/?mode=activity-duplicate-editor&theme=${theme}`);
    await expect(page.getByRole("region", { name: "Workflow designer canvas", exact: true })).toBeVisible();
    if (width < 600) {
      await expect(inspectorOpener(page)).toBeVisible();
      await expect(page.getByRole("button", { name: "Activities", exact: true })).toBeVisible();
    }
    const views = editorViews(page);
    await expect(views.getByRole("tab")).toHaveText(["Designer", "Properties", "Variables0", "Inputs0", "Outputs0", "Versions", "Code"]);
    await views.getByRole("tab", { name: "Properties", exact: true }).click();
    await expect(page.locator(".wf-properties-view h3")).toHaveText(["Information", "Activation", "Failure handling", "Persistence", "Recorded values"]);
    const declarations = [
      { tab: "Variables", add: "Add variable", field: "Variable name", value: "Customer" },
      { tab: "Inputs", add: "Add input", field: "Input name", value: "Order" },
      { tab: "Outputs", add: "Add output", field: "Output name", value: "Receipt" }
    ];
    for (const item of declarations) {
      await views.getByRole("tab", { name: item.tab, exact: true }).click();
      await page.getByRole("button", { name: item.add, exact: true }).click();
      await page.getByRole("textbox", { name: item.field, exact: true }).fill(item.value);
      if (item.tab === "Variables") {
        // The rename notice must not move the tabs: a click that lands as it appears would be lost.
        const tabsTop = (await views.boundingBox())!.y;
        await page.getByRole("textbox", { name: item.field, exact: true }).blur();
        await expect(page.getByRole("region", { name: "Variable rename", exact: true })).toBeInViewport({ ratio: 1 });
        expect((await views.boundingBox())!.y).toBe(tabsTop);
        if (width === 1440) await page.screenshot({ path: testInfo.outputPath("variables-tab.png") });
        const controlBoxes = await page.locator(".wf-properties-table tbody tr .studio-field").evaluateAll(elements =>
          elements.map(field => {
            const frame = field.querySelector(".studio-form-control");
            const header = field.querySelector(".studio-form-header, .studio-form-legend");
            const control = field.querySelector("[data-studio-field-control]");
            return {
              label: header?.textContent?.trim() ?? "",
              headerHeight: header ? Math.round(header.getBoundingClientRect().height) : -1,
              fieldHeight: Math.round(field.getBoundingClientRect().height),
              frameHeight: frame ? Math.round(frame.getBoundingClientRect().height) : 0,
              controlHeight: control ? Math.round(control.getBoundingClientRect().height) : 0
            };
          })
        );
        expect(controlBoxes.length).toBeGreaterThanOrEqual(5);
        expect(controlBoxes.every(b => b.label.length > 0 && b.headerHeight >= 0 && b.headerHeight <= 1), JSON.stringify(controlBoxes)).toBe(true);
        expect(controlBoxes.map(b => b.frameHeight), JSON.stringify(controlBoxes)).toEqual(controlBoxes.map(() => controlBoxes[0].frameHeight));
        expect(controlBoxes.map(b => b.fieldHeight), JSON.stringify(controlBoxes)).toEqual(controlBoxes.map(() => controlBoxes[0].fieldHeight));
      }
    }
    const versions = views.getByRole("tab", { name: "Versions", exact: true });
    await versions.click();
    await expect(page.getByText(/^No versions yet\./)).toBeVisible();
    for (const item of declarations) {
      await views.getByRole("tab", { name: item.tab, exact: true }).click();
      await expect(page.getByRole("textbox", { name: item.field, exact: true })).toHaveValue(item.value);
    }
    await versions.focus();
    await versions.press("Home");
    await expect(views.getByRole("tab", { name: "Designer", exact: true })).toHaveAttribute("aria-selected", "true");
    await page.keyboard.press("End");
    const code = views.getByRole("tab", { name: "Code", exact: true });
    await expect(code).toHaveAttribute("aria-selected", "true");
    await expect(code).toBeInViewport();
    expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(width + 1);
    await page.screenshot({ path: testInfo.outputPath("workflow-view-tabs.png") });
  });
}
