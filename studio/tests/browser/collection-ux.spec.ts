import { expect, test } from "@playwright/test";

test("an executable opens from its row and leads to its workflow's publication, by keyboard", async ({ page }) => {
  await page.goto("/collection-ux.html");
  const row = page.getByRole("table", { name: "Executables", exact: true }).getByRole("row", { name: /Hello World/ });
  await row.focus();
  await page.keyboard.press("Enter");
  await expect(page).toHaveURL(/\/workflows\/executables\/hello-artifact$/);
  await page.goBack();
  await row.getByRole("button", { name: "Actions for Hello World", exact: true }).focus();
  await page.keyboard.press("Enter");
  await page.getByRole("menuitem", { name: "Manage publication", exact: true }).focus();
  await page.keyboard.press("Enter");
  await expect(page).toHaveURL(/\/workflows\/definitions\?definition=hello&panel=artifacts$/);
});

for (const width of [360, 1280]) for (const theme of ["light", "dark"]) for (const collection of ["dashboards", "questions"] as const) {
  test(`${collection} no-row states use the shared collection surface at ${width}px ${theme}`, async ({ page }, info) => {
    await page.setViewportSize({ width, height: 900 });
    await page.goto(`/collection-ux.html?view=${collection}&theme=${theme}`);
    const empty = page.locator(".studio-page[data-studio-collection] .studio-result-state");
    await expect(page.getByRole("heading", { name: collection === "dashboards" ? "Dashboards" : "Questions", exact: true })).toBeVisible();
    await expect(empty).toBeVisible();
    await expect(empty).not.toHaveAttribute("data-tone", "danger");
    const emptyHeading = empty.locator(":is(h2, h3)");
    const initialHeading = (await emptyHeading.textContent())!;
    expect(initialHeading).toContain("No");
    const frame = (await empty.boundingBox())!;
    expect(frame.width).toBeGreaterThan(width - 64);
    expect(frame.height).toBeGreaterThanOrEqual(140);
    await expect(empty).toHaveCSS("border-top-style", "solid");
    await expect(empty).toHaveCSS("border-top-width", "1px");
    const newAction = { name: collection === "dashboards" ? "New dashboard" : "New question", exact: true };
    const headerButton = page.locator(".studio-page-header").getByRole("button", newAction);
    await expect(page.getByRole("button", newAction)).toHaveCount(2);
    for (const button of [headerButton, empty.getByRole("button", newAction)]) {
      await expect(button).toBeVisible();
      await expect(button).toBeEnabled();
    }
    await page.screenshot({ path: info.outputPath(`${collection}-empty.png`), fullPage: true });

    await page.getByRole("searchbox", { name: `Search ${collection}`, exact: true }).fill(`missing ${collection}`);
    await page.getByRole("button", { name: "Search", exact: true }).click();
    await expect(emptyHeading).not.toHaveText(initialHeading);
    await expect(empty).toBeVisible();
    await expect(empty.getByRole("button", { name: "Clear search", exact: true })).toBeVisible();
    await expect(page.getByRole("button", newAction)).toHaveCount(1);
    await expect(headerButton).toBeVisible();
    await expect(headerButton).toBeEnabled();
    expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true);
  });
}

for (const width of [360, 1280]) for (const theme of ["light", "dark"]) {
  test(`empty Executables collection uses the shared panel at ${width}px ${theme}`, async ({ page }) => {
    await page.setViewportSize({ width, height: 900 });
    await page.goto(`/collection-ux.html?empty&theme=${theme}`);
    await expect(page.getByRole("heading", { name: "No executables yet", exact: true })).toBeVisible();
    const empty = page.locator(".studio-collection-empty");
    await expect(empty).toBeVisible();
    expect((await empty.boundingBox())!.width).toBeGreaterThan(width - 64);
    expect((await empty.boundingBox())!.height).toBeGreaterThanOrEqual(140);
    await expect(empty).toHaveCSS("border-top-width", "1px");
    await expect(page.getByRole("table", { name: "Executables" })).toHaveCount(0);
  });
}

for (const width of [360, 1280]) for (const theme of ["light", "dark"]) {
  test(`Connections no-row states use the shared collection panel at ${width}px ${theme}`, async ({ page }) => {
    await page.setViewportSize({ width, height: 900 });
    await page.route("**/connections?*", route => route.fulfill({ json: { items: [] } }));
    await page.route("**/connections/descriptors", route => route.fulfill({ json: { types: [], schemes: [] } }));
    await page.goto(`/?mode=connections&theme=${theme}`);
    const empty = page.locator(".studio-collection-empty");
    await expect(page.getByRole("heading", { name: "No connections yet", exact: true })).toBeVisible();
    await expect(empty).toBeVisible();
    expect((await empty.boundingBox())!.width).toBeGreaterThan(width - 64);
    expect((await empty.boundingBox())!.height).toBeGreaterThanOrEqual(140);
    await expect(empty.getByRole("button", { name: "New connection", exact: true })).toBeVisible();
    await page.getByRole("searchbox", { name: "Search connections" }).fill("missing");
    await expect(page.getByRole("heading", { name: "No connections match your search", exact: true })).toBeVisible();
    await expect(empty.getByRole("button", { name: "Clear search", exact: true })).toBeVisible();
  });
}

test("dashboard collection errors remain errors instead of becoming empty results", async ({ page }) => {
  await page.goto("/collection-ux.html?view=dashboards&dashboard-error");
  await expect(page.getByRole("alert")).toContainText("Dashboard collection unavailable.");
  await expect(page.locator(".studio-collection-empty")).toHaveCount(0);
  await expect(page.locator(".studio-page[data-studio-collection] .studio-result-state")).not.toHaveCSS("border-top-width", "1px");
});

for (const width of [320, 1440, 2552]) for (const theme of ["light", "dark"]) {
  test(`collection spacing at ${width}px ${theme}`, async ({ page }, testInfo) => {
    await page.setViewportSize({ width, height: 1000 });
    await page.goto(`/collection-ux.html?theme=${theme}`);
    const table = page.getByRole("table", { name: "Executables", exact: true });
    await expect(table.getByText("Hello World", { exact: true })).toBeVisible();
    const toolbar = page.locator(".studio-collection-toolbar");
    const bounds = (await table.boundingBox())!;
    expect(bounds.y - (await toolbar.boundingBox())!.y - (await toolbar.boundingBox())!.height).toBeGreaterThanOrEqual(12);
    expect(bounds.height).toBeLessThan(300);
    await page.screenshot({ path: testInfo.outputPath("executables.png"), fullPage: true });
    await page.goto(`/collection-ux.html?view=runs&theme=${theme}`);
    await expect(page.getByRole("heading", { name: "No workflow runs yet", exact: true })).toBeVisible();
    await expect(page.locator(".studio-collection-empty")).toBeVisible();
    const runFilters = page.getByRole("form", { name: "Workflow run filters" });
    const more = runFilters.getByText("More filters", { exact: true });
    const primary = runFilters.locator(".studio-collection-toolbar");
    expect((await more.boundingBox())!.y - (await primary.boundingBox())!.y - (await primary.boundingBox())!.height).toBeGreaterThanOrEqual(8);
    expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true);
    await page.screenshot({ path: testInfo.outputPath("runs-empty.png"), fullPage: true });
    const disclosure = runFilters.getByRole("button", { name: /More filters/ });
    await expect(disclosure).toHaveAttribute("aria-expanded", "false");
    await disclosure.click();
    await expect(disclosure).toHaveAttribute("aria-expanded", "true");
    const advancedFilters = runFilters.locator(".wf-run-advanced-panel");
    await expect(advancedFilters).toBeVisible();
    const fieldWidths: number[] = [];
    for (const [name, fieldCount] of [["Run attributes", 2], ["Workflow identifiers", 3], ["Date range", 2]] as const) {
      const group = advancedFilters.getByRole("group", { name });
      const fields = group.locator(".wf-run-filter-field");
      await expect(fields).toHaveCount(fieldCount);
      const positions = await fields.evaluateAll(elements => elements.map(element => {
        const { x, y, width: fieldWidth } = element.getBoundingClientRect();
        return { x: Math.round(x), y: Math.round(y), width: Math.round(fieldWidth) };
      }));
      expect(new Set(positions.map(position => position.y)).size).toBe(width <= 320 ? fieldCount : 1);
      expect(new Set(positions.map(position => position.x)).size).toBe(width <= 320 ? 1 : fieldCount);
      expect(Math.max(...positions.map(position => position.width)) - Math.min(...positions.map(position => position.width))).toBeLessThanOrEqual(1);
      fieldWidths.push(...positions.map(position => position.width));
    }
    expect(Math.max(...fieldWidths) - Math.min(...fieldWidths)).toBeLessThanOrEqual(1);
    for (const label of ["Workflow run execution id", "Workflow run executable", "Workflow run correlation", "Workflow run from", "Workflow run to"]) {
      const control = advancedFilters.getByLabel(label);
      await expect(control).toBeVisible();
      expect(await control.evaluate(element => element.scrollWidth <= element.clientWidth)).toBe(true);
    }
    await expect(advancedFilters.getByRole("button", { name: "Apply filters", exact: true })).toBeVisible();
    expect(await advancedFilters.evaluate(element => element.scrollWidth <= element.clientWidth)).toBe(true);
    expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true);
    await page.screenshot({ path: testInfo.outputPath("runs-filters-expanded.png"), fullPage: true });
    await disclosure.click();
    await expect(disclosure).toHaveAttribute("aria-expanded", "false");
    await expect(advancedFilters).toBeHidden();
    await page.goto(`/collection-ux.html?view=agents&theme=${theme}`);
    await expect(page.getByRole("heading", { name: "No agents yet", exact: true })).toBeVisible();
    await expect(page.locator(".studio-collection-empty")).toBeVisible();
    const createAgent = page.locator(".studio-collection-empty").getByRole("button", { name: "New agent", exact: true });
    const createBounds = (await createAgent.boundingBox())!;
    expect(createBounds.x).toBeGreaterThanOrEqual(0);
    expect(createBounds.x + createBounds.width).toBeLessThanOrEqual(width);
    await createAgent.click();
    await expect(page.getByRole("textbox", { name: "Name", exact: true })).toBeFocused();
    await expect(page.getByRole("searchbox")).toHaveCount(0);
    await expect(page.getByRole("table")).toHaveCount(0);
    await page.screenshot({ path: testInfo.outputPath("new-agent.png"), fullPage: true });
    await page.getByRole("button", { name: "Cancel", exact: true }).click();
    await expect(createAgent).toBeFocused();
  });
}

test("connection empty state creates and returns to populated list without another dialog", async ({ page }) => {
  let created = false;
  const connection = { tenantId: "demo", name: "example", displayName: "Example", typeName: "http", authScheme: "bearer", settings: {}, secretFieldNames: [], owner: "tenant", managedBy: "", status: "Ready", createdAt: "2026-11-03T10:00:00Z", tags: [] };
  await page.route("**/connections?*", route => route.fulfill({ json: { items: created ? [connection] : [] } }));
  await page.route("**/connections/descriptors", route => route.fulfill({ json: { types: [{ name: "http", displayName: "HTTP", supportedSchemes: ["bearer"], settings: [] }], schemes: [{ name: "bearer", displayName: "Bearer token", fields: [], hasInteractiveAuthorization: false }] } }));
  await page.route("**/connections", route => { created = true; return route.fulfill({ json: connection }); });
  await page.goto("/?mode=connections");
  const empty = page.locator(".studio-collection-empty");
  await expect(empty).toBeVisible();
  expect((await empty.boundingBox())!.height).toBeGreaterThanOrEqual(140);
  await empty.getByRole("button", { name: "New connection", exact: true }).click();
  const dialog = page.getByRole("dialog", { name: "New connection", exact: true });
  await dialog.getByRole("textbox", { name: "Name", exact: true }).fill("example");
  await dialog.getByRole("button", { name: "Create", exact: true }).click();
  await expect(page.getByRole("row", { name: /Example/ })).toBeVisible();
  await expect(page.getByRole("dialog")).toHaveCount(0);
  await expect(page.getByRole("searchbox", { name: "Search connections", exact: true })).toBeFocused();

  const row = page.getByRole("row", { name: /Example/ });
  const service = row.getByRole("cell", { name: "HTTP", exact: true });
  await service.hover();
  await expect(row).toHaveCSS("cursor", "pointer");
  await service.click();
  const details = page.getByRole("dialog", { name: "Example", exact: true });
  await expect(details).toBeVisible();
  await details.getByRole("button", { name: "Close connection details" }).click();
  await expect(details).toBeHidden();
  await row.press("Enter");
  await expect(details).toBeVisible();
});
