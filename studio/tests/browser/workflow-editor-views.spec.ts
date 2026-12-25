import { expect, test } from "@playwright/test";

for (const theme of ["light", "dark"]) for (const width of [390, 1440]) {
  test(`separates workflow views and retains edited declarations (${theme}, ${width}px)`, async ({ page }, testInfo) => {
    await page.setViewportSize({ width, height: 900 });
    await page.goto(`/?mode=activity-duplicate-editor&theme=${theme}`);
    const canvas = page.locator(".wf-canvas-shell");
    await expect(canvas).toHaveAttribute("aria-label", "Workflow designer canvas");
    expect(await canvas.evaluate(element => element.tagName)).toBe("SECTION");
    if (width < 600) {
      await expect(page.getByRole("button", { name: "Expand inspector panel", exact: true })).toBeVisible();
      await expect(page.getByRole("button", { name: "Expand activities panel", exact: true })).toBeVisible();
    }
    const views = page.getByRole("tablist", { name: "Editor view tabs" });
    await expect(views.getByRole("tab")).toHaveText(["Designer", "Code", "Properties", "Variables", "Inputs", "Outputs", "Versions"]);
    await views.getByRole("tab", { name: "Properties", exact: true }).click();
    await expect(page.locator(".wf-canvas-shell .wf-properties-view h3")).toHaveText(["Information", "Failure handling", "Persistence", "Recorded values"]);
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
        const controlBoxes = await page.locator(".wf-properties-table tbody tr .studio-form-control").evaluateAll(elements =>
          elements.map(element => {
            const legend = element.querySelector(".studio-form-legend");
            const control = element.querySelector("[data-studio-field-control]");
            return {
              label: legend?.textContent?.trim(),
              fieldset: Math.round(element.getBoundingClientRect().height),
              legend: legend ? Math.round(legend.getBoundingClientRect().height) : 0,
              control: control ? Math.round(control.getBoundingClientRect().height) : 0
            };
          })
        );
        expect(controlBoxes.length).toBeGreaterThanOrEqual(5);
        expect(controlBoxes.map(b => b.fieldset), JSON.stringify(controlBoxes)).toEqual(controlBoxes.map(() => controlBoxes[0].fieldset));
      }
    }
    const versions = views.getByRole("tab", { name: "Versions", exact: true });
    await versions.click();
    await expect(page.getByText("No published versions yet.", { exact: true })).toBeVisible();
    for (const item of declarations) {
      await views.getByRole("tab", { name: item.tab, exact: true }).click();
      await expect(page.getByRole("textbox", { name: item.field, exact: true })).toHaveValue(item.value);
    }
    await versions.focus();
    await versions.press("Home");
    await expect(views.getByRole("tab", { name: "Designer", exact: true })).toHaveAttribute("aria-selected", "true");
    await page.keyboard.press("End");
    await expect(versions).toHaveAttribute("aria-selected", "true");
    await expect(versions).toBeInViewport();
    expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(width + 1);
    await page.screenshot({ path: testInfo.outputPath("workflow-view-tabs.png") });
  });
}
