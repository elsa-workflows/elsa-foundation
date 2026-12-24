import { expect, test } from "@playwright/test";

const browseUrl = "/?mode=workflow-definition-browse&folderId=folder-operations&state=all&search=renewal";

type BrowseWindow = Window & {
  workflowBrowseTestControl?: {
    deferNext(searchTerm: string): void;
    resolvePending(searchTerm: string): void;
    rejectPending(searchTerm: string, message: string): void;
  };
};

async function recordedPageRequests(page: import("@playwright/test").Page) {
  return page.evaluate(() =>
    (window as Window & { workflowDefinitionPageRequests?: Record<string, string>[] })
      .workflowDefinitionPageRequests ?? []);
}

async function expectRestoredPageRequest(page: import("@playwright/test").Page, requestCountBeforeOpen: number) {
  await expect.poll(
    async () => (await recordedPageRequests(page)).slice(requestCountBeforeOpen),
    { message: "return should request the saved browse page with its observed API cursor" }
  ).toEqual(expect.arrayContaining([expect.objectContaining({
    pageSize: "25",
    continuationToken: "opaque-cursor/next+002",
    searchTerm: "renewal",
    folderId: "folder-operations",
    state: "all"
  })]));
}

async function openSecondPage(page: import("@playwright/test").Page, url = browseUrl) {
  await page.goto(url);
  await expect(page.getByRole("searchbox", { name: "Search selected folder" })).toHaveValue("renewal");
  await expect(page.getByText("First page renewal", { exact: true })).toBeVisible();
  await expect(page.getByRole("navigation", { name: "Folder breadcrumb" }).getByRole("button", { name: "Operations" })).toBeVisible();
  await page.getByLabel("Rows").selectOption("25");
  await expect.poll(async () => (await recordedPageRequests(page)).some(request => request.pageSize === "25")).toBe(true);
  await page.getByRole("button", { name: "Next page" }).click();
  await expect(page.getByText("Page 2", { exact: false })).toBeVisible();
  await expect(page.getByText("Second page renewal", { exact: true })).toBeVisible();
}

async function expectPriorPageIsDisplayOnly(page: import("@playwright/test").Page) {
  await expect(page.getByText("Second page renewal", { exact: true })).toBeVisible();
  await expect(page.getByRole("link", { name: "Second page renewal" })).toHaveCount(0);
  await expect(page.getByLabel("Select workflow definition Second page renewal")).toHaveCount(0);
  await expect(page.locator(".studio-collection-footer")).toHaveCount(0);
  await expect(page.getByRole("button", { name: /^Identifiers for / })).toHaveCount(0);
  await expect(page.getByRole("dialog", { name: /^Workflow definition identifiers for / })).toHaveCount(0);
}

async function recordedSearchRequests(page: import("@playwright/test").Page, searchTerm: string) {
  return (await recordedPageRequests(page)).filter(request => request.searchTerm === searchTerm);
}

test.beforeEach(async ({ page }) => {
  await page.addInitScript(() => {
    window.addEventListener("popstate", () => {
      const parameters = new URLSearchParams(window.location.search);
      const historyEvents = (window as Window & { workflowDefinitionHistoryEvents?: unknown[] })
        .workflowDefinitionHistoryEvents ?? [];
      historyEvents.push({
        definitionId: parameters.get("definition"),
        search: parameters.get("search"),
        folderId: parameters.get("folderId"),
        state: parameters.get("state"),
        editorMounted: Boolean(document.querySelector("[data-studio-workflow-editor]"))
      });
      (window as Window & { workflowDefinitionHistoryEvents?: unknown[] }).workflowDefinitionHistoryEvents = historyEvents;
    });
  });
});

test("narrow keyboard users preserve workflow browse context through global search, history, and reload", async ({ page }) => {
  await page.setViewportSize({ width: 430, height: 760 });
  await page.goto("/?theme=light&mode=folder-restructure&folderId=folder-operations&state=all&search=workflow");

  await expect(page.getByText("Operations workflow")).toBeVisible();
  await expect(page.getByRole("searchbox", { name: "Search selected folder" })).toHaveValue("workflow");
  await expect(page.getByText("All workflow states", { exact: true })).toBeVisible();
  await expect(page.getByRole("button", { name: "All states" })).toHaveCount(0);

  await page.getByRole("button", { name: "Search all workflows" }).click();
  await expect(page.getByText("All workflow", { exact: true })).toBeVisible();
  await expect(page).not.toHaveURL(/folderId=/);
  await expect(page).toHaveURL(/state=all/);
  await expect(page).toHaveURL(/search=workflow/);

  await page.getByRole("button", { name: "Identifiers for All workflow", exact: true }).click();
  const resultBreadcrumb = page.getByRole("navigation", { name: "Folder for All workflow" });
  const operations = resultBreadcrumb.getByRole("button", { name: "Operations" });
  await operations.focus();
  await page.keyboard.press("Enter");
  await expect(page.getByText("Operations workflow")).toBeVisible();
  await expect(page).toHaveURL(/folderId=folder-operations/);
  await expect(page).not.toHaveURL(/definition=/);

  await page.goBack();
  await expect(page.getByText("All workflow", { exact: true })).toBeVisible();
  await expect(page.getByRole("searchbox", { name: "Search all workflows" })).toHaveValue("workflow");
  await page.goBack();
  await expect(page.getByText("Operations workflow")).toBeVisible();
  await expect(page.getByRole("searchbox", { name: "Search selected folder" })).toHaveValue("workflow");

  await page.goForward();
  await expect(page.getByText("All workflow", { exact: true })).toBeVisible();
  await expect(page.getByRole("searchbox", { name: "Search all workflows" })).toHaveValue("workflow");
  await page.goBack();
  await expect(page.getByText("Operations workflow")).toBeVisible();

  const requests = await page.evaluate(() =>
    (window as Window & { browseRequests?: string[] }).browseRequests ?? []);
  expect(requests.some(url => url.includes("folderId=folder-operations") && url.includes("state=all") && url.includes("searchTerm=workflow"))).toBe(true);
  expect(requests.some(url => !url.includes("folderId=") && url.includes("state=all") && url.includes("searchTerm=workflow"))).toBe(true);

  await page.reload();
  await expect(page.getByText("Operations workflow")).toBeVisible();
  await expect(page.getByRole("button", { name: "Folders", exact: true })).toBeVisible();
});

test("Recycle bin clears browse scope and remains usable in the collapsed sidebar and mobile drawer", async ({ page }) => {
  await page.setViewportSize({ width: 1280, height: 800 });
  await page.goto(browseUrl);
  await expect(page.getByText("First page renewal", { exact: true })).toBeVisible();

  // It sits in a list of plain rows: no fill at rest, and the rows' own fill once selected.
  const bin = page.getByRole("button", { name: "Recycle bin" });
  await expect(bin).toHaveCSS("background-color", "rgba(0, 0, 0, 0)");
  await page.getByRole("button", { name: "Recycle bin" }).click();
  await expect(page.getByRole("heading", { name: "Recycle bin" })).toBeVisible();
  await page.mouse.move(0, 0);
  await expect(bin).not.toHaveCSS("background-color", "rgba(0, 0, 0, 0)");
  await expect(page.getByText("Deleted workflow", { exact: true })).toBeVisible();
  const binUrl = new URL(page.url());
  expect(binUrl.searchParams.get("state")).toBe("deleted");
  for (const key of ["folderId", "search", "tagFilters", "favoritesOnly", "includeDescendants", "publicationState", "view"]) {
    expect(binUrl.searchParams.has(key)).toBe(false);
  }
  const binRequest = (await recordedPageRequests(page)).at(-1);
  expect(binRequest).toMatchObject({ state: "deleted" });
  expect(binRequest).not.toHaveProperty("folderId");
  expect(binRequest).not.toHaveProperty("searchTerm");

  await page.getByRole("button", { name: "Collapse folders" }).click();
  const collapsedBin = page.getByRole("button", { name: "Recycle bin" });
  await expect(collapsedBin).toBeVisible();
  await collapsedBin.click();
  await expect(page.getByText("Deleted workflow", { exact: true })).toBeVisible();
  await page.getByRole("button", { name: "Expand folders" }).click();
  await page.getByRole("treeitem", { name: "All workflows" }).click();
  await expect(page.getByText("First page renewal", { exact: true })).toBeVisible();
  expect(new URL(page.url()).searchParams.has("state")).toBe(false);

  await page.setViewportSize({ width: 430, height: 760 });
  await page.getByRole("button", { name: "Folders", exact: true }).click();
  const drawer = page.getByRole("dialog", { name: "Workflow folders" });
  await expect(drawer.getByRole("button", { name: "Recycle bin" })).toBeVisible();
  await drawer.getByRole("button", { name: "Recycle bin" }).click();
  await expect(drawer).toHaveCount(0);
  await expect(page.getByText("Deleted workflow", { exact: true })).toBeVisible();

  await page.getByRole("button", { name: "Folders", exact: true }).click();
  await page.getByRole("dialog", { name: "Workflow folders" }).getByRole("treeitem", { name: "All workflows" }).click();
  await expect(page.getByText("First page renewal", { exact: true })).toBeVisible();
  expect(new URL(page.url()).searchParams.has("state")).toBe(false);
});

test("editor Back restores the later workflow page with its observed opaque cursor", async ({ page }) => {
  await openSecondPage(page);
  const requestCountBeforeOpen = (await recordedPageRequests(page)).length;
  await page.getByRole("link", { name: "Second page renewal" }).click();
  const definitionsLink = page.getByRole("navigation", { name: "Breadcrumb" }).getByRole("link", { name: "Definitions", exact: true });
  await expect(definitionsLink).toBeVisible();
  await definitionsLink.click();
  await expect(page.getByRole("button", { name: "Next page" })).toBeVisible();

  await expectRestoredPageRequest(page, requestCountBeforeOpen);
  await expect(page.getByText("Second page renewal", { exact: true })).toBeVisible();
  const historyEvents = await page.evaluate(() =>
    (window as Window & { workflowDefinitionHistoryEvents?: { definitionId: string | null; editorMounted: boolean }[] })
      .workflowDefinitionHistoryEvents ?? []);
  expect(historyEvents).toContainEqual({
    definitionId: "workflow-page-two",
    search: "renewal",
    folderId: "folder-operations",
    state: "all",
    editorMounted: false
  });
  expect(historyEvents).toContainEqual({
    definitionId: null,
    search: "renewal",
    folderId: "folder-operations",
    state: "all",
    editorMounted: true
  });
});

for (const width of [320, 390]) {
  test(`workflow definition identifiers and copy controls fit the Workbench viewport at ${width}px`, async ({ page }) => {
    await page.context().grantPermissions(["clipboard-read", "clipboard-write"]);
    await page.setViewportSize({ width, height: 844 });
    await page.goto(`${browseUrl}&long-identities=1&workbench-shell=1`);
    await page.getByRole("button", { name: "Next page" }).click();
    const row = page.getByRole("row", { name: /Second page renewal/ });
    await expect(row.getByRole("link", { name: "Second page renewal", exact: true })).toHaveText("Second page renewal");
    await expect(row.locator(".wf-definition-description")).toHaveText("Browser workflow fixture");
    await expect(page.getByRole("columnheader", { name: "Definition ID", exact: true })).toBeAttached();

    const tracks = await row.evaluate(element => {
      const table = element.closest<HTMLElement>(".wf-definition-grid")!;
      const box = (item: Element) => { const r = item.getBoundingClientRect(); return { left: r.left, width: r.width }; };
      return {
        header: [...table.querySelectorAll("[role=columnheader]")].map(box),
        cells: [...element.querySelectorAll("[role=cell]")].map(box)
      };
    });
    expect(tracks.header).toHaveLength(8);
    expect(tracks.cells).toHaveLength(8);
    for (let index = 0; index < tracks.header.length; index++) {
      expect(Math.abs(tracks.header[index].left - tracks.cells[index].left)).toBeLessThanOrEqual(1);
      expect(Math.abs(tracks.header[index].width - tracks.cells[index].width)).toBeLessThanOrEqual(1);
    }

    const primaryCopy = row.getByRole("button", { name: "Copy Definition ID" });
    await primaryCopy.focus();
    await page.keyboard.press("Enter");
    await expect.poll(() => page.evaluate(() => navigator.clipboard.readText())).toBe("workflow-page-two");
    await expect(row.getByRole("status")).toHaveText("Definition ID copied");
    expect(new URL(page.url()).searchParams.has("definition")).toBe(false);

    const trigger = row.getByRole("button", { name: "Identifiers for Second page renewal", exact: true });
    await trigger.focus();
    await page.keyboard.press("Enter");
    const details = page.getByRole("dialog", { name: "Workflow definition identifiers for Second page renewal", exact: true });
    await expect(details).toBeVisible();
    await expect(details.getByRole("button", { name: "Close identifiers", exact: true })).toBeFocused();
    const geometry = await details.evaluate(element => {
      const panel = element.closest(".wf-definition-identifiers-popover")!.getBoundingClientRect();
      return { left: panel.left, right: panel.right, fields: [...element.querySelectorAll(".studio-copyable-identifier")].map(field => {
        const label = field.querySelector(".studio-copyable-identifier__label")!.getBoundingClientRect();
        const value = field.querySelector(".studio-copyable-identifier__value")!.getBoundingClientRect();
        const copy = field.querySelector("button")!.getBoundingClientRect();
        return { left: label.left, right: copy.right, labelBottom: label.bottom, valueTop: value.top };
      }) };
    });
    expect(geometry.left).toBeGreaterThanOrEqual(7);
    expect(geometry.right).toBeLessThanOrEqual(width - 7);
    expect(geometry.fields).toHaveLength(4);
    for (const field of geometry.fields) {
      expect(field.left).toBeGreaterThanOrEqual(geometry.left);
      expect(field.right).toBeLessThanOrEqual(geometry.right);
      expect(field.labelBottom).toBeLessThan(field.valueTop);
    }
    await details.getByRole("button", { name: "Copy Draft ID", exact: true }).focus();
    await page.keyboard.press("Space");
    await expect.poll(() => page.evaluate(() => navigator.clipboard.readText())).toBe(`draft-${"immutable-identifier-".repeat(7)}`);
    await expect(details.getByRole("status").filter({ hasText: "Draft ID copied" })).toHaveText("Draft ID copied");
    expect(new URL(page.url()).searchParams.has("definition")).toBe(false);
    await page.keyboard.press("Escape");
    await expect(details).toHaveCount(0);
    await expect(trigger).toBeFocused();
    await trigger.click();
    await expect(details).toBeVisible();
    await page.getByRole("heading", { name: "Workflow definitions", exact: true }).click();
    await expect(details).toHaveCount(0);
  });
}

test("Workflow Definitions groups its create and refresh actions above the collection filters", async ({ page }) => {
  await page.goto(browseUrl);
  const heading = page.getByRole("heading", { name: "Workflow definitions", level: 1 });
  await expect(heading).toBeVisible();
  const header = page.locator("header").filter({ has: heading });
  const actions = header.getByRole("group", { name: "Workflow definition page actions" });
  await expect(header.getByText("Create and organize workflow definitions")).toBeVisible();
  await expect(actions.getByRole("button", { name: "New workflow" })).toBeVisible();
  await expect(actions.getByRole("button", { name: "Refresh workflow definitions", exact: true })).toBeVisible();
  const search = page.getByRole("searchbox", { name: "Search selected folder" });
  await expect(page.getByText("All workflow states", { exact: true })).toBeVisible();
  await expect(page.getByRole("button", { name: "All states" })).toHaveCount(0);
  const headingBounds = await heading.boundingBox();
  const searchBounds = await search.boundingBox();
  expect(headingBounds).not.toBeNull();
  expect(searchBounds).not.toBeNull();
  expect(headingBounds!.y).toBeLessThan(searchBounds!.y);

  await actions.getByRole("button", { name: "New workflow" }).click();
  await expect(page.getByRole("dialog", { name: "New workflow" })).toBeVisible();
});

for (const { width, expectedInset } of [{ width: 1280, expectedInset: 0 }, { width: 390, expectedInset: 0 }]) {
  test(`Activity and Workflow definition pages use the same content inset (${width}px)`, async ({ page }) => {
    await page.route("**/capabilities", route => route.fulfill({
      status: 200,
      contentType: "application/json",
      body: JSON.stringify(activityCapabilities())
    }));
    await page.route(/\/design\/activities\/definitions\?.*/, route => route.fulfill({
      status: 200,
      contentType: "application/json",
      body: JSON.stringify(emptyActivityCollection("inset-fixture"))
    }));

    await page.setViewportSize({ width, height: 900 });
    await page.goto("/?mode=activity-definitions&theme=light");
    const activityInset = await page.getByRole("heading", { name: "Activity definitions" }).evaluate(heading => {
      const page = heading.closest("main")!;
      return heading.getBoundingClientRect().left - page.getBoundingClientRect().left;
    });
    await expect(page.getByRole("heading", { name: "No designed activities yet" })).toBeVisible();

    await page.goto(`${browseUrl}&theme=light`);
    const workflowInset = await page.getByRole("heading", { name: "Workflow definitions", level: 1 }).evaluate(heading => {
      const page = heading.closest(".wf-page")!;
      return heading.getBoundingClientRect().left - page.getBoundingClientRect().left;
    });

    expect(activityInset).toBe(expectedInset);
    expect(workflowInset).toBe(expectedInset);
    expect(workflowInset).toBe(activityInset);
  });
}

test("definition header actions use the shared button recipe in the custom material fixture and remain actionable", async ({ page }) => {
  let activityReads = 0;
  let holdActivityRefresh = false;
  let releaseActivityRefresh: (() => void) | undefined;
  await page.route("**/capabilities", route => route.fulfill({
    status: 200,
    contentType: "application/json",
    body: JSON.stringify(activityCapabilities())
  }));
  await page.route(/\/design\/activities\/definitions\?.*/, async route => {
    activityReads += 1;
    if (holdActivityRefresh && activityReads > 1) {
      await new Promise<void>(resolve => { releaseActivityRefresh = resolve; });
    }
    return route.fulfill({
      status: 200,
      contentType: "application/json",
      body: JSON.stringify(emptyActivityCollection("actions-fixture"))
    });
  });

  await page.goto("/?mode=activity-definitions&theme=material");
  await expect(page.getByRole("heading", { name: "No designed activities yet" })).toBeVisible();
  const activityHeader = page.locator("header").filter({ has: page.getByRole("heading", { name: "Activity definitions" }) });
  const activityCreate = activityHeader.getByRole("button", { name: "New activity definition" });
  await expectMaterialPrimaryRecipe(activityCreate);
  await activityCreate.click();
  await expect(page.getByRole("dialog", { name: "New activity definition" })).toBeVisible();
  await page.getByRole("button", { name: "Close" }).click();
  const activityReadsBeforeRefresh = activityReads;
  holdActivityRefresh = true;
  const activityRefresh = activityHeader.getByRole("button", { name: "Refresh activity definitions", exact: true });
  // Activity definitions keeps the control focusable and guards repeated activation while busy.
  await activityRefresh.focus();
  const restingBounds = await activityRefresh.boundingBox();
  await activityRefresh.press("Enter");
  await expect.poll(() => activityReads).toBe(activityReadsBeforeRefresh + 1);
  await expect(activityRefresh).toHaveAttribute("aria-busy", "true");
  await expect(activityRefresh).toBeFocused();
  await expect(activityRefresh).toBeEnabled();
  await expect(activityRefresh).toHaveText("Refresh");
  expect(await activityRefresh.boundingBox()).toEqual(restingBounds);
  await activityRefresh.press("Enter");
  releaseActivityRefresh?.();
  await expect(activityRefresh).toHaveAttribute("aria-busy", "false");
  await expect(activityRefresh).toBeEnabled();
  expect(activityReads).toBe(activityReadsBeforeRefresh + 1);

  await page.goto(`${browseUrl}&theme=material`);
  const workflowCreate = page.getByRole("button", { name: "New workflow" });
  await expectMaterialPrimaryRecipe(workflowCreate);
  await workflowCreate.click();
  const workflowCreateDialog = page.getByRole("dialog", { name: "New workflow" });
  await expect(workflowCreateDialog).toBeVisible();
  await workflowCreateDialog.getByRole("button", { name: "Cancel" }).click();
  // Workflow definitions uses the shared button's disabled treatment until refresh finishes.
  const workflowRefresh = page.getByRole("button", { name: "Refresh workflow definitions", exact: true });
  const requestsBeforeRefresh = (await recordedPageRequests(page)).length;
  await page.evaluate(() => (window as BrowseWindow).workflowBrowseTestControl!.deferNext("renewal"));
  await workflowRefresh.click();
  await expect.poll(async () => (await recordedPageRequests(page)).length).toBe(requestsBeforeRefresh + 1);
  await expect(workflowRefresh).toHaveAttribute("aria-busy", "true");
  await expect(workflowRefresh).toBeDisabled();
  await expect(workflowRefresh).toHaveCSS("cursor", "not-allowed");
  await expect.poll(async () => Number(await workflowRefresh.evaluate(element => getComputedStyle(element).opacity))).toBeLessThanOrEqual(0.55);
  await page.evaluate(() => (window as BrowseWindow).workflowBrowseTestControl!.resolvePending("renewal"));
  await expect(workflowRefresh).toHaveAttribute("aria-busy", "false");
  await expect(workflowRefresh).toBeEnabled();
  await expect(page.getByText("First page renewal", { exact: true })).toBeVisible();
});

async function expectMaterialPrimaryRecipe(button: import("@playwright/test").Locator) {
  const colors = await button.evaluate(element => ({
    actual: getComputedStyle(element).backgroundColor,
    material: getComputedStyle(document.documentElement).getPropertyValue("--studio-material-send-bg").trim(),
    accent: getComputedStyle(document.documentElement).getPropertyValue("--studio-accent").trim()
  }));
  expect(colors.material).toBe("rgb(31, 87, 123)");
  expect(colors.actual).toBe(colors.material);
  expect(colors.actual).not.toBe(colors.accent);
}

function activityCapabilities() {
  return { capabilities: [{ id: "elsa.api.activity-design", contractVersion: "1", links: [
    { rel: "activity-definitions", href: "design/activities/definitions" },
    { rel: "activity-definition", href: "design/activities/definitions/{definitionId}", templated: true },
    { rel: "activity-definition-drafts", href: "design/activities/definitions/{definitionId}/drafts", templated: true },
    { rel: "activity-definition-draft", href: "design/activities/drafts/{draftId}", templated: true },
    { rel: "activity-definition-versions", href: "design/activities/definitions/{definitionId}/versions", templated: true }
  ] }] };
}

function emptyActivityCollection(snapshotId: string) {
  return { items: [], count: 0, totalCount: 0, hasMore: false, continuation: null, snapshot: { snapshotId, asOf: "2026-10-20T00:00:00Z" } };
}

test("browser Back restores the later workflow page with its observed opaque cursor", async ({ page }) => {
  await openSecondPage(page);
  const requestCountBeforeOpen = (await recordedPageRequests(page)).length;
  await page.getByRole("link", { name: "Second page renewal" }).click();
  await expect(page.getByRole("navigation", { name: "Breadcrumb" }).getByRole("link", { name: "Definitions", exact: true })).toBeVisible();
  await page.goBack();
  await expect(page).not.toHaveURL(/definition=/);

  await expectRestoredPageRequest(page, requestCountBeforeOpen);
  await expect(page.getByText("Second page renewal", { exact: true })).toBeVisible();
});

test("a full reload keeps URL filters and starts with the default page and page size", async ({ page }) => {
  await openSecondPage(page);
  await page.reload();

  await expect(page.getByText("First page renewal", { exact: true })).toBeVisible();
  await expect(page.getByRole("searchbox", { name: "Search selected folder" })).toHaveValue("renewal");
  await expect(page.getByText("All workflow states", { exact: true })).toBeVisible();
  await expect(page.getByRole("button", { name: "All states" })).toHaveCount(0);
  await expect(page).toHaveURL(/folderId=folder-operations/);
  await expect(page).toHaveURL(/state=all/);
  await expect(page).toHaveURL(/search=renewal/);
  await expect(page.getByLabel("Rows")).toHaveValue("10");

  const requests = await recordedPageRequests(page);
  expect(requests.some(request => request.pageSize === "10" && !request.continuationToken &&
    request.searchTerm === "renewal" && request.folderId === "folder-operations" && request.state === "all")).toBe(true);
});

const searchStatusVariants = [
  { name: "light laptop", width: 1280, height: 800, theme: "light" },
  { name: "dark narrow", width: 430, height: 760, theme: "dark" }
];

for (const variant of searchStatusVariants) {
  test(`search refresh keeps prior results truthful through failure, retry, and empty success (${variant.name})`, async ({ page }, testInfo) => {
    await page.setViewportSize({ width: variant.width, height: variant.height });
    const clockStart = new Date("2026-10-20T12:00:00Z");
    // Install before application timers and pause at a future target, independent of protocol latency.
    await page.clock.install({ time: new Date(clockStart.getTime() - 60_000) });
    await openSecondPage(page, browseUrl.replace("/?", `/?theme=${variant.theme}&`));
    await expect(page.locator(".studio-collection-footer")).toBeVisible();
    await page.clock.pauseAt(clockStart);
    await page.evaluate(() => {
      (window as BrowseWindow).workflowBrowseTestControl!.deferNext("latest");
    });

    const search = page.getByRole("searchbox", { name: "Search selected folder" });
    await search.fill("latest");
    const staleStatus = page.getByRole("status").filter({ hasText: "Showing previous results" });
    await expect(staleStatus).toContainText("Showing previous results for “renewal” on page 2");
    await expect(staleStatus).toContainText("“latest” waits to refresh");
    await expectPriorPageIsDisplayOnly(page);
    await page.screenshot({ path: testInfo.outputPath(`${variant.name.replaceAll(" ", "-")}-deferred.png`), fullPage: true });

    await page.getByRole("button", { name: "Refresh workflow definitions", exact: true }).focus();
    await page.keyboard.press("Enter");
    await expect.poll(async () => (await recordedSearchRequests(page, "latest")).length)
      .toBe(1);
    const deferredRequest = (await recordedSearchRequests(page, "latest"))[0];
    expect(deferredRequest).toMatchObject({
      pageSize: "25",
      searchTerm: "latest",
      folderId: "folder-operations",
      state: "all"
    });
    expect(deferredRequest.continuationToken).toBeUndefined();
    await expect(staleStatus).toContainText("“latest” refreshes");
    await expectPriorPageIsDisplayOnly(page);

    await page.evaluate(() => {
      (window as BrowseWindow).workflowBrowseTestControl!.rejectPending("latest", "The latest search could not reach the workflow service.");
    });
    const failure = page.getByRole("alert");
    await expect(failure).toContainText("Couldn't load workflow definitions for “latest”");
    await expect(failure).toContainText("The latest search could not reach the workflow service.");
    await expect(staleStatus).toContainText("The latest search “latest” failed");
    await expect(page.getByText("No workflows match “latest”", { exact: true })).toHaveCount(0);
    await expectPriorPageIsDisplayOnly(page);
    await page.screenshot({ path: testInfo.outputPath(`${variant.name.replaceAll(" ", "-")}-failure.png`), fullPage: true });

    await page.getByRole("button", { name: "Retry" }).click();
    await expect.poll(async () => (await recordedSearchRequests(page, "latest")).length)
      .toBe(2);
    await expect(page.getByText("Latest workflow result", { exact: true })).toBeVisible();
    await expect(page.getByText("Second page renewal", { exact: true })).toHaveCount(0);
    const retryRequest = (await recordedSearchRequests(page, "latest"))[1];
    expect(retryRequest).toMatchObject({
      pageSize: "25",
      searchTerm: "latest",
      folderId: "folder-operations",
      state: "all"
    });
    expect(retryRequest.continuationToken).toBeUndefined();

    await search.fill("empty");
    await page.clock.runFor(250);
    await expect.poll(async () => (await recordedSearchRequests(page, "empty")).length).toBe(1);
    await expect(page.getByRole("heading", { name: "No workflows match “empty”" })).toBeVisible();
    await expect(page.getByText("Latest workflow result", { exact: true })).toHaveCount(0);
    await expect(page.getByRole("alert")).toHaveCount(0);
    await search.fill("");
    await expect(page).not.toHaveURL(/(?:[?&])search=/);
    await expect(page.getByRole("status").filter({ hasText: "The previous search “empty” on page 1 returned no workflows" })).toBeVisible();
    await page.clock.runFor(250);
    await expect(page.getByText("First page renewal", { exact: true })).toBeVisible();
    const clearedRequest = (await recordedPageRequests(page)).at(-1);
    expect(clearedRequest?.searchTerm).toBeUndefined();
    expect(clearedRequest?.continuationToken).toBeUndefined();
  });
}

for (const theme of ["light", "dark"]) {
  for (const width of [1280, 1920]) {
    test(`minimal workspace fits the modified timestamp beside row actions (${theme}, ${width}px)`, async ({ page }, testInfo) => {
      await page.setViewportSize({ width, height: 900 });
      await page.goto(`${browseUrl}&theme=${theme}`);
      await page.evaluate(() => document.documentElement.setAttribute("data-workspace-style", "minimal"));
      const row = page.getByRole("row", { name: "Open workflow definition First page renewal", exact: true });
      await expect(row.locator(".wf-definition-description")).toBeVisible();
      const modified = row.locator(".wf-definition-modified");
      const time = modified.locator("time");
      await expect(time).toHaveAttribute("datetime", "2026-10-20T00:00:00Z");
      await expect(time).toHaveText(/\d+:\d{2}:\d{2}.* UTC[+-]\d{2}:\d{2}$/);
      const bounds = await time.evaluate(element => ({
        lines: element.getClientRects().length,
        right: element.getBoundingClientRect().right,
        cellRight: element.parentElement!.getBoundingClientRect().right
      }));
      expect(bounds.lines).toBe(1);
      expect(bounds.right).toBeLessThanOrEqual(bounds.cellRight);
      const actions = row.getByRole("button", { name: "Actions for First page renewal", exact: true });
      await expect(actions).toBeInViewport({ ratio: 1 });
      expect(bounds.right).toBeLessThanOrEqual(await actions.evaluate(element => element.getBoundingClientRect().left));
      await page.screenshot({ path: testInfo.outputPath(`minimal-definitions-${theme}-${width}.png`), fullPage: true });
      await actions.click();
      await expect(page.getByRole("menu")).toBeVisible();
    });

    for (const workspaceStyle of [false, true]) {
      test(`workflow definition timestamps stay on one line in compact rows (${theme}, ${width}px, workspace ${workspaceStyle})`, async ({ page }, testInfo) => {
        await page.setViewportSize({ width, height: 900 });
        await page.goto(`${browseUrl}&theme=${theme}`);
        const row = page.getByRole("row", { name: "Open workflow definition First page renewal", exact: true });
        await expect(row).toBeVisible();
        if (workspaceStyle) await page.evaluate(() => document.documentElement.setAttribute("data-workspace-style", "browser-fixture"));
        await expect(row.locator(".wf-definition-description")).toBeHidden();
        const timestamp = row.locator(".wf-definition-modified time");
        await expect(timestamp).toHaveAttribute("datetime", "2026-10-20T00:00:00Z");
        await expect(timestamp).toHaveText(/\d+:\d{2}:\d{2}.* UTC[+-]\d{2}:\d{2}$/);
        const geometry = await row.evaluate(element => {
          const modified = element.querySelector<HTMLElement>(".wf-definition-modified")!;
          const timestamp = modified.querySelector("time")!;
          const range = document.createRange();
          // Count text lines, excluding the extra rectangle for the <time> wrapper.
          range.selectNodeContents(timestamp);
          return {
            timestampLines: range.getClientRects().length,
            rowHeight: element.getBoundingClientRect().height,
            timestampWidth: range.getBoundingClientRect().width,
            columnWidth: modified.getBoundingClientRect().width
          };
        });
        expect(geometry.timestampLines).toBe(1);
        expect(geometry.timestampWidth).toBeLessThanOrEqual(geometry.columnWidth);
        expect(geometry.rowHeight).toBeLessThanOrEqual(48);
        await expect(row.getByRole("button", { name: "Actions for First page renewal" })).toBeVisible();
        if (width === 1920 && workspaceStyle) {
          await page.screenshot({ path: testInfo.outputPath(`compact-definitions-${theme}.png`), fullPage: true });
        }
      });
    }
  }
}
