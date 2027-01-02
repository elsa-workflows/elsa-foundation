import { expect, test } from "@playwright/test";
import { areaEntry } from "../areaNavigation";
import axe from "axe-core";

async function expectNoSeriousAxeViolations(page: import("@playwright/test").Page) {
  await page.addScriptTag({ content: axe.source });
  const violations = await page.evaluate(async () => {
    const root = document.querySelector(".home-page");
    if (!root) return [{ id: "missing-home-page", impact: "critical", help: "Home page root was not in the document.", nodes: [] }];
    const result = await (window as Window & {
      axe: { run: (context: Element, options: object) => Promise<{ violations: Array<{ id: string; impact: string | null; help: string; nodes: unknown[] }> }> };
    }).axe.run(root, { resultTypes: ["violations"] });
    return result.violations.filter(violation => violation.impact === "critical" || violation.impact === "serious");
  });
  await test.info().attach("axe-critical-serious.json", {
    body: JSON.stringify(violations, null, 2),
    contentType: "application/json"
  });
  expect(violations).toEqual([]);
}

test.describe("customizable Home", () => {
  test.use({
    viewport: { width: 1600, height: 1000 },
    deviceScaleFactor: 2
  });

  test("shows what needs attention first and fits a laptop screen", async ({ page }) => {
    await page.setViewportSize({ width: 1440, height: 900 });
    for (const theme of ["light", "dark"]) {
      await page.goto(`/?mode=home&theme=${theme}`);
      await expect(page.getByRole("heading", { level: 2, name: "Home" })).toBeVisible();
      await expect(page.getByRole("heading", { name: "1 run needs attention" })).toBeVisible();
      await expect(page.getByRole("article")).toHaveCount(3);
      await expect(page.getByRole("link", { name: "Review all" })).toHaveAttribute("href", /\/workflows\/instances\?.*needsAttention=true/);
      await expect(page.getByRole("list", { name: "Recent runs" }).getByText("Completed")).toBeVisible();
      await expect(page.getByRole("list", { name: "Recent workflows" }).getByText("Draft")).toBeVisible();
      await expect(page.getByRole("list", { name: "Recent workflows" }).getByRole("listitem")).toHaveCount(8);
      await expect(areaEntry(page, "Home")).toBeVisible();
      const [attention, runs, workflows] = await page.getByRole("article").evaluateAll(articles => articles.map(article => article.getBoundingClientRect().toJSON()));
      expect(attention.bottom).toBeLessThan(runs.top);
      expect(workflows.top).toBe(runs.top);
      expect(workflows.left).toBeGreaterThan(runs.right);
      expect(await page.locator(".content").evaluate(content => content.scrollHeight - content.clientHeight)).toBe(0);
      await expectNoSeriousAxeViolations(page);
    }
  });

  test("is one quiet line when no run needs attention", async ({ page }) => {
    await page.goto("/?mode=home&state=clear");
    await expect(page.getByText("No runs need attention")).toBeVisible();
    await expect(page.getByRole("link", { name: "Review all" })).toHaveCount(0);
    expect((await page.getByRole("article", { name: "Needs attention" }).boundingBox())!.height).toBeLessThan(40);
  });

  test("starts a new installation with the first step", async ({ page }) => {
    await page.goto("/?mode=home&state=new&keep=one#home-anchor");
    await expect(page.getByRole("heading", { name: "Create your first workflow" })).toBeVisible();
    await expect(page.getByRole("article", { name: "Needs attention" })).toBeHidden();
    await expect(page.getByText("Runs appear here once a workflow has run.")).toBeVisible();
    await expect(page.getByRole("link", { name: "Try Elsa locally" })).toBeVisible();
    await expectNoSeriousAxeViolations(page);

    // The step has the button, so the header does not repeat it.
    await page.getByRole("link", { name: "New workflow" }).click();
    const location = new URL(page.url());
    expect(location.pathname).toBe("/workflows/definitions");
    expect(location.searchParams.get("homeAction")).toBe("create");
  });

  test("creates a workflow from the header and opens Edit home with the keyboard", async ({ page }) => {
    await page.goto("/?mode=home");
    await page.getByRole("button", { name: "Edit home" }).focus();
    await page.keyboard.press("Enter");
    await expect(page.getByRole("link", { name: "New workflow" })).toHaveCount(0);
    const addWidget = page.getByRole("button", { name: "Add widget" }).first();
    await addWidget.focus();
    await page.keyboard.press("Enter");
    const dialog = page.getByRole("dialog", { name: "Add widget" });
    await expect(dialog.getByLabel("Search widgets")).toBeFocused();
    await expect(dialog.getByRole("button", { name: "Workflow run health" })).toHaveAccessibleDescription("Run outcomes, start activity and workflow failures.");
    await page.keyboard.press("Escape");
    await expect(dialog).toHaveCount(0);
    await expect(addWidget).toBeFocused();
    await expectNoSeriousAxeViolations(page);
    await page.getByRole("button", { name: "Done" }).press("Enter");
    await expect(page.getByRole("button", { name: "Edit home" })).toBeFocused();

    await page.getByRole("link", { name: "New workflow" }).click();
    await expect.poll(() => new URL(page.url()).searchParams.get("homeAction")).toBe("create");
  });

  test("keeps a widget's title, link and menu on one line at the narrowest two-column width", async ({ page }) => {
    await page.setViewportSize({ width: 1056, height: 800 });
    await page.goto("/?mode=home");
    await expect(page.getByRole("heading", { name: "1 run needs attention" })).toBeVisible();
    const recent = page.getByRole("article", { name: "Recent workflows" });
    await expect(recent.getByRole("list", { name: "Recent workflows" })).toBeVisible();

    // Measure one frame. Loading the widget above can move the entire row between reads.
    const header = await Promise.all([
      recent.getByRole("heading", { name: "Recent workflows" }).elementHandle(),
      recent.getByRole("link", { name: "All workflows" }).elementHandle(),
      recent.getByRole("button", { name: "Recent workflows actions" }).elementHandle()
    ]);
    const [title, link, menu] = await page.evaluate(elements => elements.map(element => {
      if (!element?.isConnected) throw new Error("A Recent workflows header control is missing.");
      const { left, right, top, bottom } = element.getBoundingClientRect();
      return { left, right, top, bottom, overflow: element.scrollWidth - element.clientWidth };
    }), header);
    expect(title.overflow).toBe(0);
    expect(title.right).toBeLessThanOrEqual(link.left);
    expect(link.right).toBeLessThanOrEqual(menu.left);
    expect(Math.max(title.top, link.top, menu.top)).toBeLessThan(Math.min(title.bottom, link.bottom, menu.bottom));
  });

  test("stays within a phone's width while viewing and editing", async ({ page }) => {
    await page.setViewportSize({ width: 320, height: 800 });
    for (const state of ["ready", "new"]) {
      await page.goto(`/?mode=home&state=${state}`);
      await expect(page.getByRole("article", { name: "Recent runs" })).toHaveAttribute("aria-busy", "false");
      for (const editing of [false, true]) {
        if (editing) await page.getByRole("button", { name: "Edit home" }).click();
        expect(await page.locator(".content").evaluate(content => content.scrollWidth - content.clientWidth)).toBe(0);
        const overflowing = await page.getByRole("article").evaluateAll(articles => articles.filter(article => article.scrollWidth > article.clientWidth).map(article => article.getAttribute("aria-label")));
        expect(overflowing).toEqual([]);
      }
    }
  });

  test("renders run trends, exact buckets, definition names, and portfolio counts from the real widgets", async ({ page }) => {
    await page.goto("/?mode=home&statistics&state=ready");
    await expect(page.getByRole("heading", { level: 2, name: "Home" })).toBeVisible();
    await expect(page.getByRole("heading", { name: "Workflow run health" })).toBeVisible();
    await expect(page.getByRole("heading", { name: "Workflow portfolio" })).toBeVisible();
    expect(await page.locator(".dashboard-grid > article.dashboard-widget").evaluateAll(articles =>
      articles.map(article => article.getAttribute("data-widget-id"))
    )).toEqual([
      "home.needs-attention",
      "home.recent-runs",
      "home.recent-workflows",
      "workflows.run-health",
      "workflows.portfolio"
    ]);
    await expect(page.locator('[data-widget-id="workflows.run-health"] [role="img"]')).toHaveAttribute("aria-label", /Run starts by hour: 12 starts/);
    await expect(page.locator('[data-widget-id="workflows.portfolio"] [data-metric="Active definitions"] .studio-stat-tile-value')).toHaveText("12");
    await expect(page.getByRole("link", { name: "View all failed runs for Orders" })).toHaveAttribute("href", "/workflows/instances?definitionId=orders&status=Faulted&runKind=PublishedRun");

    await page.getByText("View exact bucket counts").click();
    await expect(page.locator('[data-widget-id="workflows.run-health"] tbody tr')).toHaveCount(24);
    const request = await page.evaluate(() => (window.__homeRequests ?? []).find(value => value.startsWith("/_elsa/workflows/dashboard/runs?")) ?? "");
    const query = new URL(request, "https://backend.example").searchParams;
    expect(query.get("bucket")).toBe("hour");
    expect(query.get("includeTestRuns")).toBe("false");
    expect(query.get("from")).not.toBeNull();
    expect(query.get("to")).not.toBeNull();
    await expectNoSeriousAxeViolations(page);
    await page.setViewportSize({ width: 768, height: 1000 });
    await expect.poll(() => page.locator(".workflow-run-health").evaluate(element => element.scrollWidth - element.clientWidth)).toBeLessThanOrEqual(0);
    // Every count column is readable without scrolling the table sideways.
    const counts = page.getByRole("region", { name: "Exact bucket counts", exact: true });
    const [region, last] = [await counts.boundingBox(), await counts.getByRole("columnheader", { name: "Incident-bearing runs", exact: true }).boundingBox()];
    expect(last!.x + last!.width).toBeLessThanOrEqual(region!.x + region!.width);
  });

  test("distinguishes an empty start window from unavailable aggregate data", async ({ page }) => {
    await page.goto("/?mode=home&statistics&state=empty");
    const health = page.locator('[data-widget-id="workflows.run-health"]');
    await expect(health.getByText("No workflow starts in this window.")).toBeVisible();
    await expect(health.locator('[data-metric="Started"] .studio-stat-tile-value')).toHaveText("0");
    await expect(health.locator('[data-metric="Running now"] .studio-stat-tile-value')).toHaveText("2");
    await expect(health.getByRole("img")).toHaveCount(0);
    await expect(page.locator('[data-widget-id="workflows.portfolio"] [data-metric="Active definitions"] .studio-stat-tile-value')).toHaveText("0");

    await page.goto("/?mode=home&statistics&state=unavailable");
    await expect(page.getByText("Run statistics are unavailable.")).toBeVisible();
    await expect(page.getByText("Portfolio statistics are unavailable.")).toBeVisible();
    await expect(page.getByText("Try refreshing the widget.").first()).toBeVisible();
    await expect(page.locator('[data-widget-id="workflows.run-health"] [data-metric="Started"]')).toHaveCount(0);
    await expect(page.locator('[data-widget-id="workflows.portfolio"] [data-metric="Active definitions"]')).toHaveCount(0);
  });

  test("does not request aggregate widgets without dashboard read permission", async ({ page }) => {
    await page.goto("/?mode=home&statistics&state=denied");
    await expect(page.getByRole("heading", { name: "Recent runs" })).toBeVisible();
    await expect(page.getByRole("heading", { name: "Workflow run health" })).toHaveCount(0);
    await expect(page.getByRole("heading", { name: "Workflow portfolio" })).toHaveCount(0);
    await expect.poll(() => page.evaluate(() => (window.__homeRequests ?? []).some(value => value === "/design/workflows/definitions"))).toBe(true);
    const aggregateRequests = await page.evaluate(() => (window.__homeRequests ?? []).filter(value => value.startsWith("/_elsa/workflows/dashboard/")));
    expect(aggregateRequests).toEqual([]);
  });

  test("keeps edited run-health options when the widget is removed and added again", async ({ page }) => {
    await page.goto("/?mode=home&statistics&state=ready");
    const health = page.locator('[data-widget-id="workflows.run-health"]');
    await expect(health).toBeVisible();
    await page.getByRole("button", { name: "Edit home" }).click();
    await health.getByRole("button", { name: "Settings for Workflow run health" }).click();
    const dialog = page.getByRole("dialog", { name: "Workflow run health settings" });
    await dialog.getByLabel("Date range").selectOption({ label: "7 days" });
    await dialog.getByLabel("Include test runs").check();
    await dialog.getByRole("button", { name: "Save" }).click();
    await expect.poll(() => page.evaluate(() => (window.__homeRequests ?? []).some(value => {
      if (!value.startsWith("/_elsa/workflows/dashboard/runs?")) return false;
      const query = new URL(value, "https://backend.example").searchParams;
      return query.get("bucket") === "day" && query.get("includeTestRuns") === "true";
    }))).toBe(true);

    await page.getByRole("button", { name: "Hide Workflow run health" }).click();
    await expect(page.locator('[data-widget-id="workflows.run-health"]')).toHaveCount(0);
    await page.getByRole("button", { name: "Add widget" }).first().click();
    const picker = page.getByRole("dialog", { name: "Add widget" });
    await picker.getByRole("button", { name: "Workflow run health" }).click();
    await expect(page.locator('[data-widget-id="workflows.run-health"]')).toBeVisible();
    await expect.poll(() => page.evaluate(() => (window.__homeLayouts ?? []).length)).toBeGreaterThanOrEqual(3);
    const savedOptions = await page.evaluate(() => {
      const layouts = window.__homeLayouts ?? [];
      const layout = layouts.at(-1) as { widgets?: Array<{ id: string; options?: unknown }> } | undefined;
      return layout?.widgets?.find(entry => entry.id === "workflows.run-health")?.options;
    });
    expect(savedOptions).toMatchObject({ range: "7d", includeTestRuns: true, keepVisible: true });
    await expect(page.locator('[data-widget-id="workflows.run-health"] .workflow-run-health__scope')).toContainText("day");
    await expect(page.locator('[data-widget-id="workflows.run-health"] .workflow-run-health__scope')).toContainText("Test runs included");
    await page.getByRole("button", { name: "View exact bucket counts", exact: true }).click();
    await expect(page.locator('[data-widget-id="workflows.run-health"] tbody tr')).toHaveCount(7);
  });

  test("contains widget settings focus and keeps an invalid draft until a valid save", async ({ page }) => {
    await page.goto("/?mode=home&state=settings");
    const widget = page.locator('[data-widget-id="fixture.settings"]');
    await expect(widget.getByText("This widget needs configuration.")).toBeVisible();

    const menuTrigger = widget.getByRole("button", { name: "Fixture settings actions" });
    await menuTrigger.focus();
    await page.keyboard.press("Enter");
    const menu = page.getByRole("menu", { name: "Fixture settings actions" });
    await expect(menu.getByRole("menuitem", { name: "Options…" })).toBeFocused();
    await page.keyboard.press("Enter");

    const dialog = page.getByRole("dialog", { name: "Fixture settings settings" });
    const message = dialog.getByLabel("Message");
    await expect(message).toBeFocused();
    const close = dialog.getByRole("button", { name: "Close dialog" });
    await page.keyboard.press("Shift+Tab");
    await expect(close).toBeFocused();
    await page.keyboard.press("Shift+Tab");
    await expect(dialog.getByRole("button", { name: "Save" })).toBeFocused();
    await page.keyboard.press("Tab");
    await expect(close).toBeFocused();
    await page.keyboard.press("Tab");
    await expect(message).toBeFocused();

    const editHome = page.getByRole("button", { name: "Edit home", includeHidden: true });
    const bounds = await editHome.boundingBox();
    if (!bounds) throw new Error("Edit Home control was not measurable behind the settings dialog.");
    await page.mouse.click(bounds.x + bounds.width / 2, bounds.y + bounds.height / 2);
    await expect(dialog).toBeVisible();
    await expect(editHome).toBeVisible();

    await page.keyboard.press("Escape");
    await expect(dialog).toHaveCount(0);
    await expect(menuTrigger).toBeFocused();

    await editHome.click();
    const settingsButton = widget.getByRole("button", { name: "Settings for Fixture settings" });
    await settingsButton.click();
    const editDialog = page.getByRole("dialog", { name: "Fixture settings settings" });
    await expect(editDialog.getByLabel("Message")).toBeFocused();
    await editDialog.getByRole("button", { name: "Cancel" }).click();
    await expect(editDialog).toHaveCount(0);
    await expect(settingsButton).toBeFocused();

    await settingsButton.click();
    const saveDialog = page.getByRole("dialog", { name: "Fixture settings settings" });
    await saveDialog.getByLabel("Message").fill("not ready");
    await saveDialog.getByRole("button", { name: "Save" }).click();
    await expect(saveDialog.getByRole("alert")).toHaveText("Review the settings and try again.");
    await expect(saveDialog.getByLabel("Message")).toHaveValue("not ready");
    expect(await page.evaluate(() => window.__homeLayouts?.length ?? 0)).toBe(0);

    await saveDialog.getByLabel("Message").fill("ready");
    await saveDialog.getByRole("button", { name: "Save" }).click();
    await expect(saveDialog).toHaveCount(0);
    await expect.poll(() => page.evaluate(() => window.__homeLayouts?.length ?? 0)).toBe(1);
    const options = await page.evaluate(() => {
      const layouts = window.__homeLayouts ?? [];
      const layout = layouts.at(-1) as { widgets?: Array<{ id: string; options?: unknown }> } | undefined;
      return layout?.widgets?.find(entry => entry.id === "fixture.settings")?.options;
    });
    expect(options).toEqual({ message: "ready" });
  });
});
