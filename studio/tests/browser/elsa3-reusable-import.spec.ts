import { expect, test, type Route } from "@playwright/test";
import { mkdir } from "node:fs/promises";
import { resolve } from "node:path";

const importRoot = "/migration/elsa3/reusable-activities";

test("Elsa 3 import pages exact rows, preserves a valid subset, expands closure, and reconciles an ambiguous Apply", async ({ page }) => {
  const state = {
    selectionBody: null as Record<string, unknown> | null,
    applyBody: null as Record<string, unknown> | null,
    analysisRequests: 0
  };
  await page.route(`**${importRoot}/**`, async route => {
    const request = route.request();
    const url = new URL(request.url());
    if (url.pathname.endsWith("/analysis")) {
      state.analysisRequests++;
      const offset = Number(url.searchParams.get("offset"));
      return json(route, offset === 0 ? firstAnalysisPage() : secondAnalysisPage());
    }
    if (url.pathname.endsWith("/selection")) {
      state.selectionBody = request.postDataJSON();
      return json(route, {
        collectionHandle: "collection",
        planId: "plan",
        requestedSourceVersionIds: ["owner-v1"],
        expandedSourceVersionIds: ["dependency-v1", "owner-v1"],
        addedDependencySourceVersionIds: ["dependency-v1"],
        isReady: true,
        diagnostics: []
      });
    }
    if (url.pathname.endsWith("/apply-drafts")) {
      state.applyBody = request.postDataJSON();
      return json(route, {
        title: "Elsa 3 import failed",
        detail: "The response outcome is unknown.",
        errorCode: "elsa3.import.unexpected"
      }, 500);
    }
    if (url.pathname.includes("/imports/")) return json(route, importReceipt("Applied"));
    return route.abort();
  });

  await page.goto("/workflows/activity-definitions/import-elsa3");
  await expect(page.getByRole("heading", { name: "Import from Elsa 3" })).toBeVisible();
  await expect(page.getByLabel("Elsa 3 export files")).toBeVisible();
  await page.getByRole("button", { name: "Use an existing collection ID" }).click();
  const collectionId = page.getByLabel("Existing collection ID");
  await collectionId.fill("collection");
  await collectionId.press("Tab");
  const analyze = page.getByRole("button", { name: "Analyze collection" });
  await expect(analyze).toBeFocused();
  await analyze.press("Enter");

  const selection = page.getByRole("heading", { name: "Choose workflows", exact: true });
  await expect(selection).toBeFocused();
  await expect(page.getByRole("heading", { name: "Select an export", exact: true })).toBeHidden();
  await expect(page.getByText("100 / 102 versions")).toBeVisible();
  await page.setViewportSize({ width: 390, height: 900 });
  const table = page.getByRole("region", { name: "Workflow selection table" });
  await expect(table).toBeVisible();
  expect(await page.evaluate(() => document.documentElement.scrollWidth <= document.documentElement.clientWidth)).toBe(true);
  const workflowSearch = page.getByRole("searchbox", { name: "Search loaded workflows" });
  await workflowSearch.fill("dependency-v1");
  await expect(page.getByText("No exact source versions match these filters.")).toBeVisible();
  await workflowSearch.fill("");
  await page.getByRole("button", { name: "Analysis diagnostics (5)" }).click();
  await expect(page.getByText("ELS3-REUSABLE-MISSING-REFERENCE", { exact: true }).first()).toBeVisible();
  await expect(page.getByText("ELS3-REUSABLE-AMBIGUOUS-REFERENCE", { exact: true }).first()).toBeVisible();
  await expect(page.getByText("ELS3-REUSABLE-UNSUPPORTED-REFERENCE", { exact: true }).first()).toBeVisible();
  await expect(page.getByText("ELS3-REUSABLE-UNSUPPORTED-TRIGGER", { exact: true }).first()).toBeVisible();
  await expect(page.getByText("Cycle: owner-v1 → invalid-cycle-v1 → owner-v1", { exact: true }).first()).toBeVisible();
  await workflowSearch.fill("invalid-cycle-v1");
  await page.locator('summary[aria-label="Details for invalid-cycle v1"]').click();
  await expect(page.getByText(/Node.*reuse-node.*root\.activities\[0\]/).first()).toBeVisible();
  await expect(page.getByRole("checkbox", { name: "Select invalid-cycle exact source version 1" })).toBeDisabled();
  await workflowSearch.fill("");

  await page.getByRole("button", { name: "Load next analysis page from 100" }).click();
  await expect(page.getByText("All 102 exact source versions are loaded.")).toBeVisible();
  await workflowSearch.fill("ordinary-v1");
  const ordinaryRow = page.getByRole("row").filter({ hasText: "ordinary-v1" });
  await ordinaryRow.locator('summary[aria-label="Details for ordinary v1"]').click();
  await expect(ordinaryRow.getByText("Direct starts", { exact: true })).toBeVisible();
  await workflowSearch.fill("");

  await workflowSearch.fill("owner-v1");
  await page.getByRole("checkbox", { name: "Select owner exact source version 1" }).check();
  await workflowSearch.fill("");
  await expect(page.getByText("Required dependency")).toBeVisible();
  expect(state.selectionBody).toEqual({
    planId: "plan",
    selectedSourceVersionIds: ["owner-v1"]
  });

  const progress = page.getByRole("list", { name: "Import progress" }).locator('[aria-current="step"]');
  await expect(progress).toHaveText(/Choose workflows/);
  await page.getByRole("button", { name: "Back to export" }).click();
  await expect(page.getByRole("heading", { name: "Select an export", exact: true })).toBeFocused();
  await expect(selection).toBeHidden();
  await expect(collectionId).toHaveValue("collection");
  await page.getByRole("button", { name: "Continue to workflows" }).click();
  await expect(selection).toBeFocused();
  await workflowSearch.fill("owner-v1");
  await expect(page.getByRole("checkbox", { name: "Select owner exact source version 1" })).toBeChecked();
  expect(state.analysisRequests).toBe(2);
  await page.getByRole("button", { name: "Review exact import" }).click();
  await expect(progress).toHaveText(/Review/);
  await expect(selection).toBeHidden();
  const review = page.getByRole("region", { name: "Review import" });
  await expect(review).toContainText("Exact source versions2");
  await expect(review).toContainText("Reusable activities2");
  await expect(review.getByRole("heading")).toBeFocused();
  const planDetails = review.getByRole("button", { name: "Import plan details" });
  await expect(planDetails).toHaveAttribute("aria-expanded", "false");
  await planDetails.click();
  const requestId = review.getByText("Request ID", { exact: true }).locator("xpath=..").locator("code");
  const originalRequestId = await requestId.innerText();
  await review.getByRole("button", { name: "Back to workflow selection" }).click();
  await expect(selection).toBeFocused();
  await expect(page.getByRole("checkbox", { name: "Select owner exact source version 1" })).toBeChecked();
  await expect(review).toBeHidden();
  await page.getByRole("button", { name: "Review exact import" }).click();
  await expect(planDetails).toHaveAttribute("aria-expanded", "false");
  await planDetails.click();
  await expect(requestId).toHaveText(originalRequestId);
  await expect(review.getByText("Exact reusable rewrites", { exact: true })).toBeVisible();
  expect(await review.evaluate(element => element.scrollWidth <= element.clientWidth)).toBe(true);

  await page.getByRole("button", { name: "Apply reviewed import" }).click();
  await expect(page.getByRole("heading", { name: "Import results" })).toBeVisible();
  await expect(page.getByRole("heading", { name: "Import results" })).toBeFocused();
  await expect(progress).toHaveText(/Results/);
  await expect(review).toBeHidden();
  expect(state.applyBody).toMatchObject({
    publishImportedActivities: false,
    planId: "plan",
    selectedSourceVersionIds: ["dependency-v1", "owner-v1"]
  });
  expect(state.applyBody?.idempotencyKey).toBe(originalRequestId);

  await page.getByRole("button", { name: "Open Activity Definition version" }).first().click();
  await expect(page).toHaveURL(/\/workflows\/activity-definitions\?definition=activity-owner&section=versions&version=activity-owner-v1/);
});

test("Elsa 3 import reports an idempotent Already imported receipt without a second mutation claim", async ({ page }) => {
  await page.setViewportSize({ width: 360, height: 900 });
  const first = {
    ...importReceipt(1).sources[0],
    name: "Owner",
    workflowNavigationIdentity: `/design/workflows/definitions/${"d".repeat(40)}/versions/${"v".repeat(40)}`
  };
  const second = { ...first, sourceVersionId: "owner-v2", activityDefinitionVersionId: "activity-owner-v2" };
  const selected = ["owner-v1", "owner-v2"];
  await page.route(`**${importRoot}/**`, async route => {
    const request = route.request();
    const url = new URL(request.url());
    if (url.pathname.endsWith("/analysis")) {
      return json(route, {
        collectionHandle: "collection",
        planId: "plan",
        offset: 0,
        limit: 100,
        processed: 2,
        total: 2,
        processedDiagnostics: 0,
        totalDiagnostics: 0,
        isComplete: true,
        nextOffset: null,
        items: [
          sourceItem("owner", "owner-v1", true, { sourceName: "Owner", workflowDefinitionId: "wrapper-owner" }),
          sourceItem("owner", "owner-v2", true, {
            sourceName: "Owner",
            sourceVersion: 2,
            workflowDefinitionId: "wrapper-owner",
            activityDefinitionVersionId: "activity-owner-v2"
          })
        ],
        diagnostics: []
      });
    }
    if (url.pathname.endsWith("/selection")) {
      const requested = request.postDataJSON().selectedSourceVersionIds;
      return json(route, {
        collectionHandle: "collection",
        planId: "plan",
        requestedSourceVersionIds: requested,
        expandedSourceVersionIds: requested,
        addedDependencySourceVersionIds: [],
        isReady: true,
        diagnostics: []
      });
    }
    if (url.pathname.endsWith("/apply-drafts")) {
      expect(request.postDataJSON().selectedSourceVersionIds).toEqual(selected);
      return json(route, { ...importReceipt(1), sources: [first, second] });
    }
    return route.abort();
  });

  await page.goto("/workflows/activity-definitions/import-elsa3");
  await page.getByRole("button", { name: "Use an existing collection ID" }).click();
  await page.getByPlaceholder("Collection ID").fill("collection");
  await page.getByRole("button", { name: "Analyze collection" }).click();
  await page.getByRole("checkbox", { name: "Select owner exact source version 1" }).check();
  await page.getByRole("checkbox", { name: "Select owner exact source version 2" }).check();
  await page.getByRole("button", { name: "Review exact import" }).click();
  const review = page.getByRole("region", { name: "Review import" });
  await expect(review).toContainText("Workflows1");
  await page.getByRole("button", { name: "Apply reviewed import" }).click();

  await expect(page.getByText("Already imported. The durable receipt is identical and no second mutation was made.")).toBeVisible();
  await expect(review).toBeHidden();
  const results = page.getByRole("region", { name: "Import results" });
  const firstVersion = results.getByRole("article", { name: "Owner · v1" });
  const secondVersion = results.getByRole("article", { name: "Owner · v2" });
  await expect(firstVersion.getByText("Owner · v1", { exact: true })).toBeVisible();
  await expect(secondVersion.getByText("Owner · v2", { exact: true })).toBeVisible();
  await firstVersion.getByRole("button", { name: "Source result details" }).click();
  await expect(firstVersion.getByText(first.workflowNavigationIdentity, { exact: false })).toBeVisible();
  expect(await results.evaluate(element => element.scrollWidth <= element.clientWidth)).toBe(true);
  const overflowOffenders = await page.evaluate(() =>
    [...document.querySelectorAll("*")]
      .filter(element => element.getBoundingClientRect().right > document.documentElement.clientWidth)
      .slice(0, 8)
      .map(element => ({
        tag: element.tagName,
        className: element.className,
        text: element.textContent?.slice(0, 80),
        right: element.getBoundingClientRect().right
      }))
  );
  expect(overflowOffenders).toEqual([]);
  await secondVersion.getByRole("button", { name: "Open Activity Definition version" }).click();
  await expect(page).toHaveURL(/definition=activity-owner&section=versions&version=activity-owner-v2/);
});

test("Elsa 3 export upload sends the selected file and is cancellable without accepting a late handle", async ({ page }) => {
  let uploadBody = "";
  await page.route(`**${importRoot}/collections`, async route => {
    uploadBody = route.request().postData() ?? "";
    await new Promise(resolve => setTimeout(resolve, 500));
    await json(route, {
      collectionHandle: "late-handle",
      createdAt: "2026-07-19T00:00:00Z",
      expiresAt: "2026-07-19T01:00:00Z",
      sourceVersionCount: 1,
      contentLength: uploadBody.length
    }, 201).catch(() => undefined);
  });

  await page.goto("/workflows/activity-definitions/import-elsa3");
  const rawCollection = JSON.stringify([{ id: "source-v1", definitionId: "source" }]);
  await page.getByLabel("Elsa 3 export files").setInputFiles({
    name: "elsa3.json",
    mimeType: "application/json",
    buffer: Buffer.from(rawCollection)
  });
  await page.getByRole("button", { name: "Upload", exact: true }).click();
  await expect.poll(() => uploadBody).toContain('filename="elsa3.json"');
  await page.getByRole("button", { name: "Cancel upload" }).click();

  await expect(page.getByText("Upload cancelled. No collection handle was accepted by Studio.")).toBeVisible();
  expect(uploadBody).toContain(rawCollection);
  await page.waitForTimeout(600);
  await expect(page.getByText("Upload complete")).toHaveCount(0);
});

test("captures Classic light receipt screenshots when asked", async ({ page }) => {
  test.skip(!process.env.IMPORT_RECEIPT_SCREENSHOTS, "Screenshot capture is opt-in.");
  const screenshotDir = resolve(process.env.IMPORT_RECEIPT_SCREENSHOT_DIR ?? "/opt/cursor/artifacts/3303");
  const filename = process.env.IMPORT_RECEIPT_SCREENSHOT_NAME ?? "receipt-classic-light.png";
  await mkdir(screenshotDir, { recursive: true });
  await page.route(`**${importRoot}/**`, async route => {
    const url = new URL(route.request().url());
    if (url.pathname.endsWith("/analysis")) {
      return json(route, {
        collectionHandle: "collection",
        planId: "plan",
        offset: 0,
        limit: 100,
        processed: 2,
        total: 2,
        processedDiagnostics: 0,
        totalDiagnostics: 0,
        isComplete: true,
        nextOffset: null,
        items: [
          sourceItem("dependency", "dependency-v1", true),
          sourceItem("owner", "owner-v1", true, {
            dependencies: [{
              ownerSourceVersionId: "owner-v1",
              targetSourceDefinitionId: "dependency",
              targetSourceVersionId: "dependency-v1",
              targetActivityDefinitionVersionId: "activity-dependency-v1",
              nodeId: "reuse-node"
            }]
          })
        ],
        diagnostics: []
      });
    }
    if (url.pathname.endsWith("/selection")) {
      return json(route, {
        collectionHandle: "collection",
        planId: "plan",
        requestedSourceVersionIds: ["owner-v1"],
        expandedSourceVersionIds: ["dependency-v1", "owner-v1"],
        addedDependencySourceVersionIds: ["dependency-v1"],
        isReady: true,
        diagnostics: []
      });
    }
    if (url.pathname.endsWith("/apply-drafts")) {
      expect(route.request().postDataJSON().publishImportedActivities).toBe(true);
      return json(route, publicationReceipt());
    }
    return route.abort();
  });

  await page.setViewportSize({ width: 1280, height: 900 });
  await page.goto("/workflows/activity-definitions/import-elsa3?theme=classic");
  await expect(page.locator("html")).toHaveAttribute("data-theme", "classic");
  await expect(page.locator("html")).toHaveAttribute("data-theme-mode", "light");
  await page.getByRole("button", { name: "Use an existing collection ID" }).click();
  await page.getByPlaceholder("Collection ID").fill("collection");
  await page.getByRole("button", { name: "Analyze collection" }).click();
  await page.getByRole("checkbox", { name: "Select owner exact source version 1" }).check();
  await page.getByRole("button", { name: "Review exact import" }).click();
  await page.getByRole("checkbox", { name: /Publish imported activities now/ }).check();
  await page.getByRole("button", { name: "Apply reviewed import" }).click();
  const receipt = page.getByRole("region", { name: "Import results" })
    .or(page.locator("section").filter({ has: page.getByRole("heading", { name: "Import results" }) }));
  await expect(receipt).toBeVisible();
  await receipt.screenshot({ path: resolve(screenshotDir, filename) });
  await page.getByRole("button", { name: "Start another import" }).click();
  await expect(page.getByRole("heading", { name: "Select an export", exact: true })).toBeFocused();
  await expect(receipt).toBeHidden();
  await expect(page.getByRole("button", { name: "Analyze collection" })).toBeDisabled();
});

test("Elsa 3 expired handles require a fresh collection without retaining an analysis plan", async ({ page }) => {
  await page.route(`**${importRoot}/collections/expired/analysis?*`, route => json(route, {
    title: "Elsa 3 import collection expired",
    detail: "Elsa 3 import collection 'expired' has expired.",
    errorCode: "elsa3.import.collection-expired"
  }, 410));

  await page.goto("/workflows/activity-definitions/import-elsa3");
  await page.getByRole("button", { name: "Use an existing collection ID" }).click();
  await page.getByPlaceholder("Collection ID").fill("expired");
  await page.getByRole("button", { name: "Analyze collection" }).click();

  await expect(page.getByText("The immutable Elsa 3 collection expired. Upload the source again to create a fresh handle and run a new preview.")).toBeVisible();
  await expect(page.getByPlaceholder("Collection ID")).toHaveValue("");
  await expect(page.getByText("Plan ID")).toHaveCount(0);
});

function firstAnalysisPage() {
  const owner = sourceItem("owner", "owner-v1", true, {
    dependencies: [{
      ownerSourceVersionId: "owner-v1",
      targetSourceDefinitionId: "dependency",
      targetSourceVersionId: "dependency-v1",
      targetActivityDefinitionVersionId: "activity-dependency-v1",
      nodeId: "reuse-node"
    }],
    rewrites: [{
      ownerSourceVersionId: "owner-v1",
      nodeId: "reuse-node",
      targetSourceVersionId: "dependency-v1",
      targetActivityDefinitionVersionId: "activity-dependency-v1"
    }]
  });
  const cycle = diagnostic("ELS3-REUSABLE-DEPENDENCY-CYCLE", {
    cycle: ["owner-v1", "invalid-cycle-v1"],
    pathSegments: [
      { kind: 0, identity: "invalid-cycle-v1", location: "$[1]" },
      { kind: 1, identity: "reuse-node", location: "$[1].root.activities[0]" }
    ]
  });
  const invalid = sourceItem("invalid-cycle", "invalid-cycle-v1", false, {
    canApply: false,
    diagnostics: [cycle]
  });
  const fillers = Array.from({ length: 98 }, (_, index) =>
    sourceItem(`filler-${String(index).padStart(3, "0")}`, `filler-v${index}`, false));
  const diagnostics = [
    cycle,
    diagnostic("ELS3-REUSABLE-MISSING-REFERENCE"),
    diagnostic("ELS3-REUSABLE-AMBIGUOUS-REFERENCE"),
    diagnostic("ELS3-REUSABLE-UNSUPPORTED-REFERENCE"),
    diagnostic("ELS3-REUSABLE-UNSUPPORTED-TRIGGER")
  ];
  return {
    collectionHandle: "collection",
    planId: "plan",
    offset: 0,
    limit: 100,
    processed: 100,
    total: 102,
    processedDiagnostics: diagnostics.length,
    totalDiagnostics: diagnostics.length,
    isComplete: false,
    nextOffset: 100,
    items: [owner, invalid, ...fillers],
    diagnostics
  };
}

function secondAnalysisPage() {
  return {
    collectionHandle: "collection",
    planId: "plan",
    offset: 100,
    limit: 100,
    processed: 102,
    total: 102,
    processedDiagnostics: 5,
    totalDiagnostics: 5,
    isComplete: true,
    nextOffset: null,
    items: [
      sourceItem("dependency", "dependency-v1", true),
      sourceItem("ordinary", "ordinary-v1", false, {
        directStarts: [{ nodeId: "trigger-node", activityType: "HttpEndpoint" }]
      })
    ],
    diagnostics: []
  };
}

function sourceItem(
  sourceDefinitionId: string,
  sourceVersionId: string,
  isReusable: boolean,
  overrides: Record<string, unknown> = {}
) {
  return {
    sourceDefinitionId,
    sourceVersionId,
    sourceVersion: 1,
    sourceFingerprint: `fingerprint-${sourceVersionId}`,
    isReusable,
    workflowDefinitionId: `workflow-${sourceVersionId}`,
    workflowVersionId: `workflow-version-${sourceVersionId}`,
    activityDefinitionId: isReusable ? `activity-${sourceDefinitionId}` : null,
    activityDefinitionVersionId: isReusable ? `activity-${sourceDefinitionId}-v1` : null,
    activityTypeKey: isReusable ? `elsa3.workflow.${sourceDefinitionId}` : null,
    dependencies: [],
    rewrites: [],
    directStarts: [],
    diagnostics: [],
    canApply: true,
    ...overrides
  };
}

function diagnostic(code: string, overrides: Record<string, unknown> = {}) {
  return {
    severity: 2,
    code,
    message: `${code} blocks only its affected source closure.`,
    path: "$[1].root.activities[0]",
    guidance: "Resolve the exact source reference and analyze again.",
    metadata: {},
    pathSegments: [
      { kind: 0, identity: "owner-v1", location: "$[1]" },
      { kind: 1, identity: "reuse-node", location: "$[1].root.activities[0]" }
    ],
    cycle: [],
    isError: true,
    ...overrides
  };
}

function publicationReceipt() {
  return {
    ...importReceipt("Applied"),
    sources: [
      {
        sourceDefinitionId: "dependency",
        sourceVersionId: "dependency-v1",
        workflowDefinitionId: "wrapper-dependency",
        workflowVersionId: "wrapper-dependency-v1",
        workflowDisposition: 0,
        workflowNavigationIdentity: "/design/workflows/definitions/wrapper-dependency/versions/wrapper-dependency-v1",
        activityDefinitionId: "activity-dependency",
        activityDefinitionVersionId: "activity-dependency-v1",
        activityDefinitionDisposition: 0,
        activityVersionDisposition: 0,
        activityDefinitionNavigationIdentity: "/design/activities/definitions/activity-dependency",
        activityVersionNavigationIdentity: "/design/activities/versions/activity-dependency-v1"
      },
      {
        sourceDefinitionId: "owner",
        sourceVersionId: "owner-v1",
        workflowDefinitionId: "wrapper-owner",
        workflowVersionId: "wrapper-owner-v1",
        workflowDisposition: 0,
        workflowNavigationIdentity: "/design/workflows/definitions/wrapper-owner/versions/wrapper-owner-v1",
        activityDefinitionId: "activity-owner",
        activityDefinitionVersionId: "activity-owner-v1",
        activityDefinitionDisposition: 0,
        activityVersionDisposition: 0,
        activityDefinitionNavigationIdentity: "/design/activities/definitions/activity-owner",
        activityVersionNavigationIdentity: "/design/activities/versions/activity-owner-v1"
      }
    ],
    publications: [
      { activityDefinitionVersionId: "activity-dependency-v1", sourceVersionId: "dependency-v1", status: "AlreadyPublished" },
      {
        activityDefinitionVersionId: "activity-owner-v1",
        sourceVersionId: "owner-v1",
        status: "NotPublishedDependency",
        errorCode: "ELS3-REUSABLE-DEPENDENCY-NOT-PUBLISHED",
        blockedBy: "activity-dependency-v1",
        diagnostics: [{
          code: "ELS3-REUSABLE-DEPENDENCY-NOT-PUBLISHED",
          message: "Version 'activity-owner-v1' was not published because the version it uses was not published.",
          remediation: "Resolve the blocked dependency, then re-upload the export and apply it under a new request ID."
        }]
      }
    ]
  };
}

function importReceipt(status: "Applied" | number) {
  return {
    receiptId: "receipt",
    collectionHandle: "collection",
    planId: "plan",
    idempotencyKey: "operation",
    selectionFingerprint: "sha256:selection",
    accessScope: { tenantId: "tenant", userId: "user", tenantScope: "tenant:tenant" },
    status,
    completedAt: "2026-07-19T00:00:00Z",
    sources: [{
      sourceDefinitionId: "owner",
      sourceVersionId: "owner-v1",
      workflowDefinitionId: "wrapper-owner",
      workflowVersionId: "wrapper-owner-v1",
      workflowDisposition: 0,
      workflowNavigationIdentity: "/design/workflows/definitions/wrapper-owner/versions/wrapper-owner-v1",
      activityDefinitionId: "activity-owner",
      activityDefinitionVersionId: "activity-owner-v1",
      activityDefinitionDisposition: 0,
      activityVersionDisposition: 0,
      activityDefinitionNavigationIdentity: "/design/activities/definitions/activity-owner",
      activityVersionNavigationIdentity: "/design/activities/versions/activity-owner-v1"
    }]
  };
}

function json(route: Route, body: unknown, status = 200) {
  return route.fulfill({
    status,
    contentType: status >= 400 ? "application/problem+json" : "application/json",
    body: JSON.stringify(body)
  });
}
