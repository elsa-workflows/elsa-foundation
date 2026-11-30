import React from "react";
import { flushSync } from "react-dom";
import { createRoot, type Root } from "react-dom/client";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { StudioHttpError, type StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import { Elsa3ReusableImportPage } from "../Elsa3ReusableImportPage";
import {
  analyzeElsa3ReusableCollection,
  applyElsa3ReusableImport,
  expandElsa3ReusableSelection,
  getElsa3ReusableImportReceipt,
  uploadElsa3ReusableCollection
} from "../api/elsa3ReusableImport";
import type {
  Elsa3MigrationDiagnostic,
  Elsa3ReusableImportAnalysisPage,
  Elsa3ReusableImportItem,
  Elsa3ReusableImportPublication,
  Elsa3ReusableImportReceipt
} from "../elsa3ReusableImportTypes";

vi.mock("../api/elsa3ReusableImport", () => ({
  uploadElsa3ReusableCollection: vi.fn(),
  analyzeElsa3ReusableCollection: vi.fn(),
  expandElsa3ReusableSelection: vi.fn(),
  applyElsa3ReusableImport: vi.fn(),
  getElsa3ReusableImportReceipt: vi.fn()
}));

const context = { baseUrl: "", http: {} } as StudioEndpointContext;
let active: { root: Root; container: HTMLDivElement } | null = null;

beforeEach(() => {
  vi.clearAllMocks();
});

afterEach(() => {
  if (!active) return;
  const current = active;
  active = null;
  flushSync(() => current.root.unmount());
  current.container.remove();
});

describe("Elsa 3 reusable import workbench", () => {
  it("reviews a valid subset, retains server-expanded closure, and reconciles a lost Apply response", async () => {
    const owner = item("owner", "owner-v1", {
      isReusable: true,
      activityDefinitionId: "activity-owner",
      activityDefinitionVersionId: "activity-owner-v1",
      activityTypeKey: "elsa3.workflow.owner",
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
    const dependency = item("dependency", "dependency-v1", {
      isReusable: true,
      activityDefinitionId: "activity-dependency",
      activityDefinitionVersionId: "activity-dependency-v1",
      activityTypeKey: "elsa3.workflow.dependency"
    });
    const cycle = diagnostic("ELS3-REUSABLE-DEPENDENCY-CYCLE", {
      cycle: ["invalid-cycle-v1", "invalid-cycle-v2"]
    });
    const invalid = item("invalid-cycle", "invalid-cycle-v1", {
      canApply: false,
      diagnostics: [cycle]
    });
    vi.mocked(analyzeElsa3ReusableCollection).mockResolvedValue(page([owner, dependency, invalid], [cycle]));
    vi.mocked(expandElsa3ReusableSelection).mockResolvedValue({
      collectionHandle: "collection",
      planId: "plan",
      requestedSourceVersionIds: ["owner-v1"],
      expandedSourceVersionIds: ["owner-v1", "dependency-v1"],
      addedDependencySourceVersionIds: ["dependency-v1"],
      isReady: true,
      diagnostics: []
    });
    vi.mocked(applyElsa3ReusableImport).mockRejectedValue(new Error("connection closed"));
    vi.mocked(getElsa3ReusableImportReceipt).mockResolvedValue(receipt("Applied"));
    const navigate = vi.fn();

    const container = render(<Elsa3ReusableImportPage context={context} navigate={navigate} />);
    input(container, "Collection ID", "collection");
    click(button(container, "Analyze collection"));
    await waitFor(() => expect(container.textContent).toContain("owner-v1"));
    expect(checkbox(container, "Select invalid-cycle exact source version 1").disabled).toBe(true);

    click(checkbox(container, "Select owner exact source version 1"));
    await waitFor(() => expect(container.textContent).toContain("Required dependency"));
    click(summary(container, "Details for owner v1"));
    click(button(container, "Review exact import"));
    expect(container.textContent).toContain("Reusable activities2");
    click(button(container, "Import plan details"));
    expect(container.textContent).toContain("Activity definition versions2");
    expect(container.textContent).toContain("Exact reusable rewrites1");
    const publish = container.querySelector<HTMLInputElement>("#elsa3-publish-imported")!;
    expect(publish.checked).toBe(false);
    click(publish);

    click(button(container, "Apply reviewed import"));
    await waitFor(() => expect(container.textContent).toContain("Import results"));
    expect(applyElsa3ReusableImport).toHaveBeenCalledTimes(1);
    expect(getElsa3ReusableImportReceipt).toHaveBeenCalledTimes(1);
    expect(vi.mocked(applyElsa3ReusableImport).mock.calls[0]?.[6]).toBe(true);
    expect(vi.mocked(applyElsa3ReusableImport).mock.calls[0]?.[3]).toEqual([
      "dependency-v1",
      "owner-v1"
    ]);

    click(button(container, "Open Activity Definition version"));
    expect(navigate).toHaveBeenCalledWith(
      "/workflows/activity-definitions?definition=activity-owner&section=versions&version=activity-owner-v1"
    );
  });

  it("shows an actionable link instead of reconciling an existing workflow draft conflict", async () => {
    const workflow = item("workflow", "workflow-v1", { workflowDefinitionId: "workflow-42" });
    vi.mocked(analyzeElsa3ReusableCollection).mockResolvedValue(page([workflow]));
    vi.mocked(expandElsa3ReusableSelection).mockResolvedValue({
      collectionHandle: "collection",
      planId: "plan",
      requestedSourceVersionIds: ["workflow-v1"],
      expandedSourceVersionIds: ["workflow-v1"],
      addedDependencySourceVersionIds: [],
      isReady: true,
      diagnostics: []
    });
    vi.mocked(applyElsa3ReusableImport).mockRejectedValue(new StudioHttpError(
      409,
      "An existing workflow draft blocks this import.",
      null,
      {
        errorCode: "elsa3.import.workflow-draft-conflict",
        detail: "Review the existing workflow draft before importing another version.",
        workflowDefinitionId: "workflow-42",
        workflowDraftId: "workflow-draft-42"
      }
    ));
    const navigate = vi.fn();

    const container = render(<Elsa3ReusableImportPage context={context} navigate={navigate} />);
    input(container, "Collection ID", "collection");
    click(button(container, "Analyze collection"));
    await waitFor(() => expect(container.textContent).toContain("workflow-v1"));
    click(checkbox(container, "Select workflow exact source version 1"));
    await waitFor(() => expect(container.textContent).toContain("1 exact version selected"));
    click(button(container, "Review exact import"));
    click(button(container, "Apply reviewed import"));

    await waitFor(() => expect(container.textContent).toContain("No changes were made"));
    expect(container.textContent).toContain("Review the existing workflow draft before importing another version.");
    const buttons = [...container.querySelectorAll("button")].map(button => button.textContent);
    expect(buttons.some(text => text?.includes("Check import status"))).toBe(false);
    expect(buttons.some(text => text?.includes("Apply reviewed import"))).toBe(false);
    expect(getElsa3ReusableImportReceipt).not.toHaveBeenCalled();
    click(button(container, "Review existing workflow draft"));
    expect(navigate).toHaveBeenCalledWith("/workflows/definitions?definition=workflow-42");
  });

  it("searches loaded versions across table pages and preserves selections when filtering", async () => {
    const items = Array.from({ length: 102 }, (_, index) => item(`workflow-${index + 1}`, `source-${index + 1}`, {
      sourceName: `Workflow ${index + 1}`
    }));
    vi.mocked(analyzeElsa3ReusableCollection).mockResolvedValue(page(items));
    vi.mocked(expandElsa3ReusableSelection).mockResolvedValue({
      collectionHandle: "collection",
      planId: "plan",
      requestedSourceVersionIds: ["source-51"],
      expandedSourceVersionIds: ["source-51"],
      addedDependencySourceVersionIds: [],
      isReady: true,
      diagnostics: []
    });

    const container = render(<Elsa3ReusableImportPage context={context} navigate={vi.fn()} />);
    input(container, "Collection ID", "collection");
    click(button(container, "Analyze collection"));
    await waitFor(() => expect(container.querySelectorAll("tbody tr")).toHaveLength(50));
    expect(container.textContent).toContain("Page 1 of 3");
    expect(container.textContent).toContain("Search covers 102 currently loaded exact source versions only.");

    input(container, "Workflow name or source ID", "Workflow 51");
    expect(container.querySelectorAll("tbody tr")).toHaveLength(1);
    click(checkbox(container, "Select Workflow 51 exact source version 1"));
    await waitFor(() => expect(expandElsa3ReusableSelection).toHaveBeenCalledTimes(1));

    input(container, "Workflow name or source ID", "Workflow 102");
    expect(container.querySelectorAll("tbody tr")).toHaveLength(1);
    expect(container.textContent).toContain("Workflow 102");
    expect(container.textContent).toContain("1 exact version selected");

    input(container, "Workflow name or source ID", "Workflow 51");
    expect(checkbox(container, "Select Workflow 51 exact source version 1").checked).toBe(true);
  });

  it("filters by type and eligibility and explains blocked rows in their details", async () => {
    const cycle = diagnostic("ELS3-REUSABLE-DEPENDENCY-CYCLE");
    const items = [
      item("workflow", "workflow-v1", { sourceName: "Workflow", canApply: true }),
      item("activity", "activity-v1", { sourceName: "Reusable activity", isReusable: true }),
      item("blocked", "blocked-v1", { sourceName: "Blocked workflow", canApply: false, diagnostics: [cycle] })
    ];
    vi.mocked(analyzeElsa3ReusableCollection).mockResolvedValue(page(items));

    const container = render(<Elsa3ReusableImportPage context={context} navigate={vi.fn()} />);
    input(container, "Collection ID", "collection");
    click(button(container, "Analyze collection"));
    await waitFor(() => expect(container.querySelectorAll("tbody tr")).toHaveLength(3));

    select(container, "Workflow type", "reusable");
    expect(container.querySelectorAll("tbody tr")).toHaveLength(1);
    expect(container.textContent).toContain("Reusable activity");
    select(container, "Workflow type", "all");
    select(container, "Eligibility", "blocked");
    expect(container.querySelectorAll("tbody tr")).toHaveLength(1);
    expect(checkbox(container, "Select Blocked workflow exact source version 1").disabled).toBe(true);
    click(summary(container, "Details for Blocked workflow v1"));
    expect(container.textContent).toContain("ELS3-REUSABLE-DEPENDENCY-CYCLE");

    input(container, "Workflow name or source ID", "no matching source");
    expect(container.querySelectorAll("tbody tr")).toHaveLength(0);
    expect(container.textContent).toContain("No exact source versions match these filters.");
  });

  it("bulk-selects eligible rows on the current page with one closure request and keeps dependencies distinct", async () => {
    const items = Array.from({ length: 51 }, (_, index) => item(`workflow-${index + 1}`, `source-${index + 1}`, {
      sourceName: `Workflow ${index + 1}`,
      canApply: index !== 2,
      diagnostics: index === 2 ? [diagnostic("ELS3-REUSABLE-DEPENDENCY-CYCLE")] : [],
      dependencies: index === 0 ? [{
        ownerSourceVersionId: "source-1",
        targetSourceDefinitionId: "workflow-2",
        targetSourceVersionId: "source-2",
        targetActivityDefinitionVersionId: "activity-source-2-v1",
        nodeId: "reuse-node"
      }] : []
    }));
    vi.mocked(analyzeElsa3ReusableCollection).mockResolvedValue(page(items));
    vi.mocked(expandElsa3ReusableSelection)
      .mockResolvedValueOnce({
        collectionHandle: "collection",
        planId: "plan",
        requestedSourceVersionIds: ["source-1"],
        expandedSourceVersionIds: ["source-1", "source-2"],
        addedDependencySourceVersionIds: ["source-2"],
        isReady: true,
        diagnostics: []
      })
      .mockImplementationOnce((_context, _collection, _plan, sourceVersionIds) => {
        const dependencies = sourceVersionIds.includes("source-1") ? ["source-2"] : [];
        return Promise.resolve({
          collectionHandle: "collection",
          planId: "plan",
          requestedSourceVersionIds: sourceVersionIds,
          expandedSourceVersionIds: [...new Set([...sourceVersionIds, ...dependencies])],
          addedDependencySourceVersionIds: dependencies,
          isReady: true,
          diagnostics: []
        });
      });

    const container = render(<Elsa3ReusableImportPage context={context} navigate={vi.fn()} />);
    input(container, "Collection ID", "collection");
    click(button(container, "Analyze collection"));
    await waitFor(() => expect(container.querySelectorAll("tbody tr")).toHaveLength(50));
    click(button(container, "Next workflow page"));
    const secondPageIds = [...container.querySelectorAll<HTMLTableRowElement>("tbody tr")].map(row => {
      const label = row.querySelector<HTMLInputElement>("input[type=checkbox]")?.getAttribute("aria-label") ?? "";
      return `source-${label.match(/Workflow (\d+)/)?.[1]}`;
    });
    click(button(container, "Previous workflow page"));
    click(checkbox(container, "Select Workflow 1 exact source version 1"));
    await waitFor(() => expect(container.textContent).toContain("Required dependency"));
    expect(checkbox(container, "Select Workflow 2 exact source version 1").checked).toBe(false);

    const expectedRequested = [...container.querySelectorAll<HTMLTableRowElement>("tbody tr")]
      .filter(row => row.dataset.selectionState !== "Required dependency")
      .filter(row => !row.querySelector<HTMLInputElement>("input[type=checkbox]")?.disabled)
      .map(row => {
        const label = row.querySelector<HTMLInputElement>("input[type=checkbox]")?.getAttribute("aria-label") ?? "";
        return `source-${label.match(/Workflow (\d+)/)?.[1]}`;
      });

    click(button(container, "Select eligible rows on this page"));
    await waitFor(() => expect(expandElsa3ReusableSelection).toHaveBeenCalledTimes(2));
    const bulkRequested = vi.mocked(expandElsa3ReusableSelection).mock.calls[1]?.[3] ?? [];
    expect(bulkRequested.sort()).toEqual(expectedRequested.sort());
    expect(bulkRequested).not.toContain("source-2");
    expect(bulkRequested).not.toContain("source-3");
    expect(bulkRequested.some(id => secondPageIds.includes(id))).toBe(false);
  });

  it("retries the identical idempotent Apply when receipt lookup is not found", async () => {
    const owner = item("owner", "owner-v1", { isReusable: true });
    vi.mocked(analyzeElsa3ReusableCollection).mockResolvedValue(page([owner]));
    vi.mocked(expandElsa3ReusableSelection).mockResolvedValue({
      collectionHandle: "collection",
      planId: "plan",
      requestedSourceVersionIds: ["owner-v1"],
      expandedSourceVersionIds: ["owner-v1"],
      addedDependencySourceVersionIds: [],
      isReady: true,
      diagnostics: []
    });
    vi.mocked(applyElsa3ReusableImport)
      .mockRejectedValueOnce(new Error("connection closed"))
      .mockResolvedValueOnce(receipt("AlreadyImported"));
    vi.mocked(getElsa3ReusableImportReceipt).mockRejectedValue(new StudioHttpError(
      404,
      "Not found",
      null,
      { errorCode: "elsa3.import.not-found" }
    ));

    const container = render(<Elsa3ReusableImportPage context={context} navigate={vi.fn()} />);
    input(container, "Collection ID", "collection");
    click(button(container, "Analyze collection"));
    await waitFor(() => expect(container.textContent).toContain("owner-v1"));
    click(checkbox(container, "Select owner exact source version 1"));
    await waitFor(() => expect(container.textContent).toContain("ready for final review"));
    click(button(container, "Review exact import"));
    click(button(container, "Apply reviewed import"));

    await waitFor(() => expect(container.textContent).toContain("Already imported"));
    expect(applyElsa3ReusableImport).toHaveBeenCalledTimes(2);
    expect(vi.mocked(applyElsa3ReusableImport).mock.calls[0]?.[4])
      .toBe(vi.mocked(applyElsa3ReusableImport).mock.calls[1]?.[4]);
    expect(vi.mocked(applyElsa3ReusableImport).mock.calls[1]?.[3]).toEqual(["owner-v1"]);
  });

  it("clears retained analysis when exact-closure access is lost", async () => {
    const owner = item("protected-owner", "protected-owner-v1");
    vi.mocked(analyzeElsa3ReusableCollection).mockResolvedValue(page([owner]));
    vi.mocked(expandElsa3ReusableSelection).mockRejectedValue(new StudioHttpError(
      403,
      "Forbidden",
      null,
      { detail: "secret protected-owner-v1 must never remain visible" }
    ));

    const container = render(<Elsa3ReusableImportPage context={context} navigate={vi.fn()} />);
    input(container, "Collection ID", "collection");
    click(button(container, "Analyze collection"));
    await waitFor(() => expect(container.textContent).toContain("protected-owner-v1"));
    click(checkbox(container, "Select protected-owner exact source version 1"));

    await waitFor(() => expect(container.textContent).toContain("Retained analysis and receipt details were cleared"));
    expect(container.textContent).not.toContain("protected-owner-v1");
    expect(container.textContent).not.toContain("secret");
    expect((container.querySelector("input[placeholder='Collection ID']") as HTMLInputElement).value).toBe("");
  });

  it("cancels preview and ignores a late response", async () => {
    let resolveAnalysis!: (value: Elsa3ReusableImportAnalysisPage) => void;
    vi.mocked(analyzeElsa3ReusableCollection).mockImplementation(() =>
      new Promise(resolve => {
        resolveAnalysis = resolve;
      })
    );

    const container = render(<Elsa3ReusableImportPage context={context} navigate={vi.fn()} />);
    input(container, "Collection ID", "collection");
    click(button(container, "Analyze collection"));
    click(button(container, "Cancel analysis"));
    resolveAnalysis(page([item("late-owner", "late-owner-v1")]));

    await waitFor(() => expect(container.textContent).toContain("Preview cancelled"));
    expect(container.textContent).not.toContain("late-owner-v1");
  });

  it("ignores a late upload response after explicit cancellation", async () => {
    let resolveUpload!: (value: ReturnType<typeof uploadResult>) => void;
    vi.mocked(uploadElsa3ReusableCollection).mockImplementation(() =>
      new Promise(resolve => {
        resolveUpload = resolve;
      })
    );
    const container = render(<Elsa3ReusableImportPage context={context} navigate={vi.fn()} />);
    selectFile(container, {
      name: "elsa3.json",
      size: 2,
      text: () => Promise.resolve("[]")
    } as File);
    click(button(container, "Upload"));
    await waitFor(() => expect(uploadElsa3ReusableCollection).toHaveBeenCalledTimes(1));
    click(button(container, "Cancel upload"));
    resolveUpload(uploadResult());

    await waitFor(() => expect(container.textContent).toContain("Upload cancelled"));
    expect(container.textContent).not.toContain("late-handle");
    expect(container.textContent).not.toContain("Upload complete");
  });

  it("freezes reviewed inputs and ignores an old Apply receipt after forced input invalidation", async () => {
    const owner = item("owner", "owner-v1", { isReusable: true });
    let resolveApply!: (value: Elsa3ReusableImportReceipt) => void;
    vi.mocked(analyzeElsa3ReusableCollection).mockResolvedValue(page([owner]));
    vi.mocked(expandElsa3ReusableSelection).mockResolvedValue({
      collectionHandle: "collection",
      planId: "plan",
      requestedSourceVersionIds: ["owner-v1"],
      expandedSourceVersionIds: ["owner-v1"],
      addedDependencySourceVersionIds: [],
      isReady: true,
      diagnostics: []
    });
    vi.mocked(applyElsa3ReusableImport).mockImplementation(() =>
      new Promise(resolve => {
        resolveApply = resolve;
      })
    );

    const container = render(<Elsa3ReusableImportPage context={context} navigate={vi.fn()} />);
    input(container, "Collection ID", "collection");
    click(button(container, "Analyze collection"));
    await waitFor(() => expect(container.textContent).toContain("owner-v1"));
    click(checkbox(container, "Select owner exact source version 1"));
    await waitFor(() => expect(container.textContent).toContain("ready for final review"));
    click(button(container, "Review exact import"));
    click(button(container, "Apply reviewed import"));

    const handleInput = container.querySelector("input[placeholder='Collection ID']") as HTMLInputElement;
    expect(handleInput.disabled).toBe(true);
    expect(container.querySelector("section[aria-labelledby='elsa3-analysis-title']")).toBeNull();
    expect(container.querySelector<HTMLButtonElement>("button[aria-label='Back to workflow selection']")?.disabled).toBe(true);
    expect((button(container, "Activity definitions") as HTMLButtonElement).disabled).toBe(true);

    // Simulate an external host invalidating the controlled field despite the UI freeze.
    handleInput.disabled = false;
    input(container, "Collection ID", "fresh-collection");
    resolveApply(receipt("Applied"));

    await waitFor(() => expect(handleInput.value).toBe("fresh-collection"));
    expect(container.textContent).toContain("Fresh analysis is required");
    expect(container.textContent).not.toContain("Import results");
  });

  it.each([
    [409, "elsa3.import.identity-collision", "An exact generated identity collided."],
    [422, "elsa3.import.validation-failed", "The reviewed plan is stale."]
  ])("reports an authoritative atomic %s rejection without claiming an ambiguous outcome", async (status, errorCode, detail) => {
    const owner = item("owner", "owner-v1", { isReusable: true });
    vi.mocked(analyzeElsa3ReusableCollection).mockResolvedValue(page([owner]));
    vi.mocked(expandElsa3ReusableSelection).mockResolvedValue({
      collectionHandle: "collection",
      planId: "plan",
      requestedSourceVersionIds: ["owner-v1"],
      expandedSourceVersionIds: ["owner-v1"],
      addedDependencySourceVersionIds: [],
      isReady: true,
      diagnostics: []
    });
    vi.mocked(applyElsa3ReusableImport).mockRejectedValue(new StudioHttpError(
      status,
      detail,
      null,
      { errorCode, detail, diagnostics: [] }
    ));

    const container = render(<Elsa3ReusableImportPage context={context} navigate={vi.fn()} />);
    input(container, "Collection ID", "collection");
    click(button(container, "Analyze collection"));
    await waitFor(() => expect(container.textContent).toContain("owner-v1"));
    click(checkbox(container, "Select owner exact source version 1"));
    await waitFor(() => expect(container.textContent).toContain("ready for final review"));
    click(button(container, "Review exact import"));
    click(button(container, "Apply reviewed import"));

    const rejectionMessage = "guarantees that no partial Design documents were written";
    await waitFor(() => expect(container.textContent).toContain(rejectionMessage));
    expect(getElsa3ReusableImportReceipt).not.toHaveBeenCalled();

    click(button(container, "Back"));
    expect(container.textContent).not.toContain(rejectionMessage);
    click(button(container, "Review exact import"));
    expect(container.textContent).toContain(rejectionMessage);
    expect(button(container, "Check import status")).toBeTruthy();
  });

  it("shows a partly published apply as partly published, with publication state and conversion warnings", async () => {
    const container = await applyReviewedImport(receipt("Applied", {
      sources: [sourceReceipt("owner"), sourceReceipt("dependency")],
      publications: [
        publishedPublication("dependency-v1", "activity-dependency-v1"),
        refusedPublication("owner-v1", "activity-owner-v1")
      ],
      warnings: [behaviourWarning()]
    }));

    await waitFor(() => expect(container.textContent).toContain("Partly published"));
    expect(receiptOutcome(container)).toBe("Partly published");
    expect(container.textContent).not.toContain("Import applied atomically. Every created or reused artifact is listed in the durable receipt.");
    expect(container.textContent).not.toContain("None of the imported reusable versions were published.");
    expect(container.textContent).toContain("1 of 2 imported reusable versions are published.");
    expect(occurrences(container.textContent ?? "", "The commit is atomic; publishing is per version.")).toBe(1);
    expect(occurrences(container.textContent ?? "", "To finish, re-upload the export and apply it under a new request ID.")).toBe(1);
    expect(stickyApplyStatus(container)).toBeUndefined();
    expect(container.querySelector('[data-status="Published"] strong')?.textContent).toBe("Published");
    expect(container.querySelector('[data-status="Refused"] strong')?.textContent).toBe("Publishing refused");
    expect(container.textContent).not.toContain("Publication Published");
    expect(container.textContent).not.toContain("Publication Refused");
    expect(container.querySelector('[data-status="Published"]')).not.toBeNull();
    expect(container.querySelector('[data-status="Refused"]')).not.toBeNull();
    expect(container.textContent).toContain("activity.version.bump-insufficient");
    expect(container.textContent).toContain("Version 'activity-owner-v1' is below the published minimum.");
    expect(container.textContent).toContain("Select the older version together with the newer versions in one apply, or leave it out.");
    expect(container.textContent).toContain("Conversion warnings");
    expect(container.textContent).toContain("ELS3-BEHAVIOUR-OUTCOME-UNREACHED");
    expect(container.textContent).toContain("The declared outcome Escalated is never reached.");
    expect(container.textContent).toContain("Review whether callers still need that Elsa 3 outcome.");
  });

  it("shows a receipt with no published versions as not published, not partly published", async () => {
    const container = await applyReviewedImport(receipt("Applied", {
      sources: [sourceReceipt("owner"), sourceReceipt("dependency")],
      publications: [
        refusedPublication("dependency-v1", "activity-dependency-v1"),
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
    }));

    await waitFor(() => expect(container.textContent).toContain("Not published"));
    expect(receiptOutcome(container)).toBe("Not published");
    expect(container.textContent).not.toContain("Partly published");
    expect(container.textContent).toContain("None of the imported reusable versions were published.");
    expect(container.textContent).not.toContain("are published");
    expect(occurrences(container.textContent ?? "", "The commit is atomic; publishing is per version.")).toBe(1);
    expect(occurrences(container.textContent ?? "", "To finish, re-upload the export and apply it under a new request ID.")).toBe(1);
    expect(stickyApplyStatus(container)).toBeUndefined();
    expect(container.querySelector('[data-status="Refused"] strong')?.textContent).toBe("Publishing refused");
    expect(container.querySelector('[data-status="NotPublishedDependency"] strong')?.textContent)
      .toBe("Not published: depends on an unpublished version");
    expect(container.textContent).not.toContain("Publication Refused");
    expect(container.textContent).not.toContain("Publication Not published");
    expect(container.textContent).not.toContain("NotPublishedDependency");
    expect(container.querySelector('[data-status="Refused"]')).not.toBeNull();
    expect(container.querySelector('[data-status="NotPublishedDependency"]')).not.toBeNull();
  });
});

function render(ui: React.ReactElement) {
  const container = document.createElement("div");
  document.body.appendChild(container);
  const root = createRoot(container);
  flushSync(() => root.render(ui));
  active = { root, container };
  return container;
}

function input(container: HTMLElement, placeholder: string, value: string) {
  const element = [...container.querySelectorAll("input")]
    .find(candidate => candidate.getAttribute("placeholder") === placeholder) as HTMLInputElement | undefined;
  if (!element) throw new Error(`Input '${placeholder}' not found.`);
  const setter = Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, "value")?.set;
  flushSync(() => {
    setter?.call(element, value);
    element.dispatchEvent(new Event("input", { bubbles: true }));
    element.dispatchEvent(new Event("change", { bubbles: true }));
  });
}

function select(container: HTMLElement, label: string, value: string) {
  const element = container.querySelector<HTMLSelectElement>(`select[aria-label="${label}"]`);
  if (!element) throw new Error(`Select '${label}' not found.`);
  flushSync(() => {
    element.value = value;
    element.dispatchEvent(new Event("change", { bubbles: true }));
  });
}

function selectFile(container: HTMLElement, file: File) {
  const element = container.querySelector<HTMLInputElement>("input[type=file]");
  if (!element) throw new Error("File input not found.");
  Object.defineProperty(element, "files", { configurable: true, value: [file] });
  flushSync(() => element.dispatchEvent(new Event("change", { bubbles: true })));
}

function button(container: HTMLElement, label: string) {
  const element = [...container.querySelectorAll("button")]
    .find(candidate => candidate.textContent?.includes(label));
  if (!element) throw new Error(`Button '${label}' not found.`);
  return element;
}

function checkbox(container: HTMLElement, label: string) {
  const element = container.querySelector<HTMLInputElement>(`input[type=checkbox][aria-label="${label}"]`);
  if (!element) throw new Error(`Checkbox '${label}' not found.`);
  return element;
}

function summary(container: HTMLElement, label: string) {
  const element = container.querySelector<HTMLElement>(`summary[aria-label="${label}"]`);
  if (!element) throw new Error(`Details '${label}' not found.`);
  return element;
}

function click(element: Element) {
  flushSync(() => element.dispatchEvent(new MouseEvent("click", { bubbles: true })));
}

async function waitFor(assertion: () => void) {
  let lastError: unknown;
  for (let attempt = 0; attempt < 100; attempt++) {
    try {
      assertion();
      return;
    } catch (error) {
      lastError = error;
      await new Promise(resolve => setTimeout(resolve, 0));
    }
  }
  throw lastError;
}

function item(
  sourceDefinitionId: string,
  sourceVersionId: string,
  overrides: Partial<Elsa3ReusableImportItem> = {}
): Elsa3ReusableImportItem {
  return {
    sourceDefinitionId,
    sourceVersionId,
    sourceVersion: 1,
    sourceFingerprint: `fingerprint-${sourceVersionId}`,
    isReusable: false,
    workflowDefinitionId: `workflow-${sourceVersionId}`,
    workflowVersionId: `workflow-version-${sourceVersionId}`,
    activityDefinitionId: null,
    activityDefinitionVersionId: null,
    activityTypeKey: null,
    dependencies: [],
    rewrites: [],
    directStarts: [],
    diagnostics: [],
    canApply: true,
    ...overrides
  };
}

function diagnostic(
  code: string,
  overrides: Partial<Elsa3MigrationDiagnostic> = {}
): Elsa3MigrationDiagnostic {
  return {
    severity: "Error",
    code,
    message: "Invalid cycle member.",
    metadata: {},
    pathSegments: [
      { kind: "SourceVersion", identity: "invalid-cycle-v1", location: "$[2]" },
      { kind: "Node", identity: "reuse-node", location: "$[2].root.activities[0]" }
    ],
    cycle: [],
    isError: true,
    ...overrides
  };
}

function page(
  items: Elsa3ReusableImportItem[],
  diagnostics: Elsa3MigrationDiagnostic[] = []
): Elsa3ReusableImportAnalysisPage {
  return {
    collectionHandle: "collection",
    planId: "plan",
    offset: 0,
    limit: 100,
    processed: items.length,
    total: items.length,
    processedDiagnostics: diagnostics.length,
    totalDiagnostics: diagnostics.length,
    isComplete: true,
    nextOffset: null,
    items,
    diagnostics
  };
}

function receipt(
  status: "Applied" | "AlreadyImported",
  extras: Partial<Elsa3ReusableImportReceipt> = {}
): Elsa3ReusableImportReceipt {
  return {
    receiptId: "receipt",
    collectionHandle: "collection",
    planId: "plan",
    idempotencyKey: "operation",
    selectionFingerprint: "sha256:selection",
    accessScope: {
      tenantId: "tenant",
      userId: "user",
      tenantScope: "tenant:tenant"
    },
    status,
    completedAt: "2026-07-19T00:00:00Z",
    sources: [{
      sourceDefinitionId: "owner",
      sourceVersionId: "owner-v1",
      workflowDefinitionId: "wrapper-owner",
      workflowVersionId: "wrapper-owner-v1",
      workflowDisposition: "Created",
      workflowNavigationIdentity: "/design/workflows/definitions/wrapper-owner/versions/wrapper-owner-v1",
      activityDefinitionId: "activity-owner",
      activityDefinitionVersionId: "activity-owner-v1",
      activityDefinitionDisposition: "Created",
      activityVersionDisposition: "Created",
      activityDefinitionNavigationIdentity: "/design/activities/definitions/activity-owner",
      activityVersionNavigationIdentity: "/design/activities/versions/activity-owner-v1"
    }],
    ...extras
  };
}

function uploadResult() {
  return {
    collectionHandle: "late-handle",
    createdAt: "2026-07-19T00:00:00Z",
    expiresAt: "2026-07-19T01:00:00Z",
    sourceVersionCount: 1,
    contentLength: 2
  };
}

async function applyReviewedImport(applied: Elsa3ReusableImportReceipt) {
  const owner = item("owner", "owner-v1", {
    isReusable: true,
    activityDefinitionId: "activity-owner",
    activityDefinitionVersionId: "activity-owner-v1"
  });
  const dependency = item("dependency", "dependency-v1", {
    isReusable: true,
    activityDefinitionId: "activity-dependency",
    activityDefinitionVersionId: "activity-dependency-v1"
  });
  vi.mocked(analyzeElsa3ReusableCollection).mockResolvedValue(page([owner, dependency]));
  vi.mocked(expandElsa3ReusableSelection).mockResolvedValue({
    collectionHandle: "collection",
    planId: "plan",
    requestedSourceVersionIds: ["owner-v1"],
    expandedSourceVersionIds: ["owner-v1", "dependency-v1"],
    addedDependencySourceVersionIds: ["dependency-v1"],
    isReady: true,
    diagnostics: []
  });
  vi.mocked(applyElsa3ReusableImport).mockResolvedValue(applied);
  const container = render(<Elsa3ReusableImportPage context={context} navigate={vi.fn()} />);
  input(container, "Collection ID", "collection");
  click(button(container, "Analyze collection"));
  await waitFor(() => expect(container.textContent).toContain("owner-v1"));
  click(checkbox(container, "Select owner exact source version 1"));
  await waitFor(() => expect(container.textContent).toContain("Required dependency"));
  click(button(container, "Review exact import"));
  click(button(container, "Apply reviewed import"));
  await waitFor(() => expect(container.textContent).toContain("Import results"));
  return container;
}

function sourceReceipt(sourceDefinitionId: string): Elsa3ReusableImportReceipt["sources"][number] {
  return {
    sourceDefinitionId,
    sourceVersionId: `${sourceDefinitionId}-v1`,
    workflowDefinitionId: `wrapper-${sourceDefinitionId}`,
    workflowVersionId: `wrapper-${sourceDefinitionId}-v1`,
    workflowDisposition: "Created",
    workflowNavigationIdentity: `/design/workflows/definitions/wrapper-${sourceDefinitionId}/versions/wrapper-${sourceDefinitionId}-v1`,
    activityDefinitionId: `activity-${sourceDefinitionId}`,
    activityDefinitionVersionId: `activity-${sourceDefinitionId}-v1`,
    activityDefinitionDisposition: "Created",
    activityVersionDisposition: "Created",
    activityDefinitionNavigationIdentity: `/design/activities/definitions/activity-${sourceDefinitionId}`,
    activityVersionNavigationIdentity: `/design/activities/versions/activity-${sourceDefinitionId}-v1`
  };
}

function publishedPublication(sourceVersionId: string, activityDefinitionVersionId: string): Elsa3ReusableImportPublication {
  return { activityDefinitionVersionId, sourceVersionId, status: "Published" };
}

function refusedPublication(sourceVersionId: string, activityDefinitionVersionId: string): Elsa3ReusableImportPublication {
  return {
    activityDefinitionVersionId,
    sourceVersionId,
    status: 2,
    errorCode: "activity.version.bump-insufficient",
    diagnostics: [{
      code: "activity.version.bump-insufficient",
      message: `Version '${activityDefinitionVersionId}' is below the published minimum.`,
      remediation: "Select the older version together with the newer versions in one apply, or leave it out."
    }]
  };
}

function behaviourWarning(): Elsa3MigrationDiagnostic {
  return {
    severity: "Warning",
    code: "ELS3-BEHAVIOUR-OUTCOME-UNREACHED",
    message: "The declared outcome Escalated is never reached.",
    guidance: "Review whether callers still need that Elsa 3 outcome.",
    metadata: {},
    pathSegments: [],
    cycle: []
  };
}

function receiptOutcome(container: HTMLElement) {
  return container.querySelector("[data-receipt-outcome]")?.getAttribute("data-receipt-outcome") ?? null;
}

function stickyApplyStatus(container: HTMLElement) {
  return [...container.querySelectorAll("div")].find(element =>
    element.style.position === "sticky" && element.textContent?.includes("The commit is atomic"));
}

function occurrences(text: string, snippet: string) {
  return text.split(snippet).length - 1;
}
