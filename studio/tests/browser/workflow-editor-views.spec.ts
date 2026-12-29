import { expect, test } from "@playwright/test";
import { addDeclaration, declarationPanel, openDeclaration } from "../workflowData";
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
      { tab: "Variables", noun: "variable", name: "Customer" },
      { tab: "Inputs", noun: "input", name: "Order" },
      { tab: "Outputs", noun: "output", name: "Receipt" }
    ] as const;
    for (const item of declarations) {
      await views.getByRole("tab", { name: item.tab, exact: true }).click();
      await addDeclaration(page, item.noun, item.name);
    }
    await views.getByRole("tab", { name: "Variables", exact: true }).click();
    // The rename notice must not move the tabs: a click that lands as it appears would be lost.
    const tabsTop = (await views.boundingBox())!.y;
    const name = (await openDeclaration(page, "Customer")).getByRole("textbox", { name: "Name", exact: true });
    await name.fill("Buyer");
    await name.press("Enter");
    await expect(page.getByRole("region", { name: "Variable rename", exact: true })).toBeInViewport({ ratio: 1 });
    expect((await views.boundingBox())!.y).toBe(tabsTop);
    const renamed = declarationPanel(page, "Buyer").getByRole("textbox", { name: "Name", exact: true });
    await expect(renamed).toBeFocused();
    await renamed.fill("Customer");
    await renamed.press("Enter");
    const versions = views.getByRole("tab", { name: "Versions", exact: true });
    await versions.click();
    await expect(page.getByText(/^No versions yet\./)).toBeVisible();
    for (const item of declarations) {
      await views.getByRole("tab", { name: item.tab, exact: true }).click();
      await expect((await openDeclaration(page, item.name)).getByRole("textbox", { name: "Name", exact: true })).toHaveValue(item.name);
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
