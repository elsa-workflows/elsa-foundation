import { expect, test } from "@playwright/test";
import { inspectorTab } from "../workflowEditor";

for (const theme of ["light", "dark"]) {
  test(`the inspector has one row of tabs, for the workflow or for the selected activity (${theme})`, async ({ page, context }, testInfo) => {
    await context.grantPermissions(["clipboard-read", "clipboard-write"]);
    await page.setViewportSize({ width: 1440, height: 950 });
    await page.goto(`/?mode=activity-duplicate-editor&run-canvas=unique&theme=${theme}`);
    const canvas = page.getByLabel("Workflow canvas", { exact: true });
    const node = canvas.getByRole("button", { name: /^Notify buyer\. Node ID:/ });
    const inspector = page.getByRole("complementary", { name: "Inspector", exact: true });
    const tabs = inspector.getByRole("tablist").getByRole("tab");
    await expect(node).toBeVisible();
    await expect(inspectorTab(page, "Test run")).toBeVisible();
    await expect(inspectorTab(page, "Inputs")).toHaveCount(0);

    await node.click();
    await expect(inspector.getByRole("tablist")).toHaveCount(1);
    await expect(inspector.getByRole("heading", { name: "Notify buyer", exact: true })).toBeVisible();
    await expect(tabs).toHaveText([/^Inputs\s*\d+$/, /^Outputs\s*\d+$/, "Settings"]);
    await expect(inspectorTab(page, "Test run")).toHaveCount(0);
    await page.screenshot({ path: testInfo.outputPath("activity.png") });

    // The node ID is for the rare moment that someone needs it.
    await expect(inspector.getByText("Node ID", { exact: true })).toHaveCount(0);
    await inspector.getByRole("button", { name: "More actions for Notify buyer", exact: true }).click();
    await page.getByRole("menuitem", { name: "Copy node ID", exact: true }).click();
    const nodeId = await node.evaluate(element => element.closest("[data-id]")?.getAttribute("data-id"));
    await expect.poll(() => page.evaluate(() => navigator.clipboard.readText())).toBe(nodeId);

    await inspectorTab(page, "Inputs").focus();
    await page.keyboard.press("End");
    await expect(inspectorTab(page, "Settings")).toBeFocused();
    await expect(inspectorTab(page, "Settings")).toHaveAttribute("aria-selected", "true");
    await inspector.getByRole("textbox", { name: "Display name", exact: true }).fill("Notify the buyer");
    await expect(inspector.getByRole("heading", { name: "Notify the buyer", exact: true })).toBeVisible();

    const bounds = (await canvas.boundingBox())!;
    await canvas.click({ position: { x: 40, y: bounds.height - 200 } });
    await expect(inspectorTab(page, "Test run")).toBeVisible();
    await expect(inspectorTab(page, "Settings")).toHaveCount(0);
  });
}
