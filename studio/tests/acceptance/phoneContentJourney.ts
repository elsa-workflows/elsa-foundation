import { expect, type Page, type TestInfo } from "@playwright/test";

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
  await expect(page.getByRole("region", { name: "Provider implementation editor", exact: true })).toBeVisible();
  await expect(page.locator("#activity-draft-title")).toHaveText(activityName);
  const editorUrl = page.url();
  const canvas = page.locator(".ad-graph-canvas");
  const expectCanvas = async () => expect.poll(async () => (await canvas.boundingBox())!.width).toBeGreaterThanOrEqual(260);
  await expect(page.getByRole("button", { name: "Expand inspector panel", exact: true })).toBeVisible();
  await expectCanvas();
  await capture(page, info, "phone-authoring-entry");
  await page.reload(); await expectCanvas();
  await expect(page.locator("#activity-draft-title")).toHaveText(activityName);
  await page.getByRole("button", { name: "Expand inspector panel", exact: true }).press("Enter");
  await capture(page, info, "phone-inspector");
  await page.getByRole("button", { name: "Maximize inspector panel", exact: true }).click();
  await expect(page.getByRole("button", { name: "Restore inspector panel", exact: true })).toBeVisible();
  await capture(page, info, "phone-inspector-maximized");
  await page.keyboard.press("Escape");
  await expect(page.getByRole("button", { name: "Collapse inspector panel", exact: true })).toBeVisible();
  await page.getByRole("button", { name: "Collapse inspector panel", exact: true }).click();
  await expectCanvas();
  await page.getByRole("button", { name: "Expand activities panel", exact: true }).press("Enter");
  const search = page.getByRole("searchbox", { name: "Search activity palette", exact: true });
  await search.fill("Write");
  await capture(page, info, "phone-activities");
  await page.getByRole("button", { name: "Collapse activities panel", exact: true }).click();
  await expectCanvas();
  for (const width of [768, 1280]) {
    await page.setViewportSize({ width, height: 900 });
    if (width === 768) {
      await expect(page.getByRole("button", { name: "Expand inspector panel", exact: true })).toBeVisible();
      await expectCanvas();
      await page.getByRole("button", { name: "Expand inspector panel", exact: true }).click();
      await expect(page.getByRole("button", { name: "Back to canvas", exact: true })).toBeVisible();
      await expect(canvas).toBeHidden();
      await capture(page, info, `authoring-${width}`);
      await page.getByRole("button", { name: "Back to canvas", exact: true }).click();
      await expect(canvas).toBeVisible();
    } else {
      await expect(page.getByRole("button", { name: "Collapse inspector panel", exact: true })).toBeVisible();
      await expectCanvas();
      await capture(page, info, `authoring-${width}`);
    }
  }
  await page.setViewportSize({ width: 390, height: 844 }); await page.goto(editorUrl); await expectCanvas();
  await expect(page.locator("#activity-draft-title")).toHaveText(activityName);

  await page.setViewportSize({ width: 1280, height: 900 });
  await page.goto("/settings/appearance");
  const sections = page.getByRole("navigation", { name: "Settings sections", exact: true });
  await sections.getByRole("link", { name: "Appearance", exact: true }).focus();
  await page.setViewportSize({ width: 390, height: 844 });
  const sectionSelect = page.getByRole("combobox", { name: "Settings section", exact: true });
  await expect(sectionSelect).toBeFocused();
  await sectionSelect.selectOption({ label: "Features" });
  await expect(page.getByRole("heading", { name: "Features", level: 2, exact: true })).toBeVisible();
  await capture(page, info, "phone-settings-navigation");
  await page.setViewportSize(original);
}
