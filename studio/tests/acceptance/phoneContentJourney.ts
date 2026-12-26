import { expect, type Page, type TestInfo } from "@playwright/test";
import { openPage } from "../areaNavigation";
import { closeSidePanels, editorTitle, inspectorCloser, inspectorOpener, openInspector } from "../workflowEditor";

export async function phoneContentJourney(page: Page, info: TestInfo, capture: (page: Page, info: TestInfo, name: string) => Promise<void>) {
  const original = page.viewportSize()!;
  await page.setViewportSize({ width: 390, height: 844 });
  await page.goto("/workflows/activity-definitions");
  await page.locator(".studio-page-header").getByRole("button", { name: "New activity definition", exact: true }).click();
  const activityName = `Phone authoring ${info.project.name} ${Date.now()}`;
  await page.getByRole("textbox", { name: "Display name", exact: true }).fill(activityName);
  const provider = page.getByRole("combobox", { name: "Implementation type", exact: true });
  if (await provider.count()) {
    const graph = provider.locator('option[value^="elsa.activity-graph|"]');
    await provider.selectOption((await graph.first().getAttribute("value"))!);
  }
  await page.locator("label.wf-root-card").filter({ has: page.getByRole("radio", { name: "Sequence", exact: true }) }).click();
  await page.getByRole("button", { name: "Create", exact: true }).click();
  await expect(page.getByRole("region", { name: "Activity designer canvas", exact: true })).toBeVisible();
  await expect(editorTitle(page)).toHaveText(activityName);
  const editorUrl = page.url();
  const canvas = page.getByRole("region", { name: "Activity designer canvas", exact: true });
  const expectCanvas = async () => expect.poll(async () => (await canvas.boundingBox())!.width).toBeGreaterThanOrEqual(260);
  await expectCanvas();
  await capture(page, info, "phone-authoring-entry");
  await page.reload(); await expectCanvas();
  await expect(editorTitle(page)).toHaveText(activityName);
  await inspectorOpener(page).press("Enter");
  await expect(inspectorCloser(page)).toBeVisible();
  await capture(page, info, "phone-inspector");
  await closeSidePanels(page);
  await expectCanvas();
  await page.getByRole("button", { name: "Activities", exact: true }).press("Enter");
  await page.getByRole("searchbox", { name: "Search activity palette", exact: true }).fill("Write");
  await capture(page, info, "phone-activities");
  await closeSidePanels(page);
  await expectCanvas();
  for (const width of [768, 1280]) {
    await page.setViewportSize({ width, height: 900 });
    await openInspector(page);
    await expect(inspectorCloser(page)).toBeVisible();
    await expectCanvas();
    await capture(page, info, `authoring-${width}`);
  }
  await page.setViewportSize({ width: 390, height: 844 }); await page.goto(editorUrl); await expectCanvas();
  await expect(editorTitle(page)).toHaveText(activityName);

  await page.goto("/settings/appearance");
  await openPage(page, "Settings", "Features");
  await expect(page.getByRole("heading", { name: "Features", level: 2, exact: true })).toBeVisible();
  await capture(page, info, "phone-settings-navigation");
  await page.setViewportSize(original);
}
