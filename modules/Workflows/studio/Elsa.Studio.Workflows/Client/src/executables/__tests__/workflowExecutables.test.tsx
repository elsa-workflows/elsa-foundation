import { useState, type ReactElement } from "react";
import { flushSync } from "react-dom";
import { createRoot, type Root } from "react-dom/client";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import type { StudioAssistantRegistry, StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import { formatStudioDate, setStudioTimeZonePreference } from "@elsa-workflows/studio-sdk";
import { StudioHttpError } from "@elsa-workflows/studio-sdk";
import { listExecutables } from "../../runs/runtimeApi";
import { listDefinitions } from "../../workflow-model/workflowDesignApi";
import { getPublicationSlotLifecycleSupport, listPublicationSlots, unpublishReviewedSlot } from "../../publishing/publishingApi";
import type { WorkflowDefinitionSummary, WorkflowExecutableReference, WorkflowExecutableSummary } from "../../workflow-model/workflowTypes";
import { WorkflowExecutables, type ExecutableBrowseLocation } from "../WorkflowExecutables";
import { updateWorkflowDefinitionIdInUrl } from "../../definitions/workflowDefinitionUrl";
import { publishedSlot } from "../../__tests__/fixtures/publicationSlots";

const auth = vi.hoisted(() => ({ permissions: undefined as string[] | undefined }));
vi.mock("@elsa-workflows/studio-sdk", async original => {
  const sdk = await original<typeof import("@elsa-workflows/studio-sdk")>();
  return { ...sdk, useMay: () => (permission: string) => sdk.sessionMay(auth.permissions && { ...sdk.anonymousAuthSession, status: "authenticated", permissions: auth.permissions }, permission) };
});
vi.mock("../../runs/runtimeApi", () => ({ listExecutables: vi.fn() }));
vi.mock("../../workflow-model/workflowDesignApi", () => ({ listDefinitions: vi.fn() }));
vi.mock("../../publishing/publishingApi", () => ({
  describeActivationSource: vi.fn(),
  getPublicationSlotLifecycleSupport: vi.fn(),
  listPublicationSlots: vi.fn(),
  restorePublicationSlot: vi.fn(),
  unpublishReviewedSlot: vi.fn(),
  unpublishSlot: vi.fn()
}));
vi.mock("../../run-workflow/useExecutableWorkflowRun", () => ({
  createExecutableWorkflowRunFeedback: () => ({}),
  createExecutableWorkflowRunTarget: () => null,
  useExecutableWorkflowRun: () => ({ pending: null, runningArtifactId: null, request: vi.fn(), confirm: vi.fn(), cancel: vi.fn() })
}));
vi.mock("../useExecutableArtifactExport", () => ({
  useExecutableArtifactDownload: () => ({ supported: auth.permissions !== undefined, exportingArtifactId: null, exportArtifact: vi.fn() })
}));

let root: Root;
let container: HTMLDivElement;
let queryClient: QueryClient;
const render = (page: ReactElement) => flushSync(() => root.render(<QueryClientProvider client={queryClient}>{page}</QueryClientProvider>));

beforeEach(() => {
  container = document.createElement("div");
  document.body.appendChild(container);
  root = createRoot(container);
  queryClient = new QueryClient();
  vi.mocked(getPublicationSlotLifecycleSupport).mockResolvedValue({ unpublish: false, unpublishReviewed: true, restore: false });
  vi.mocked(listPublicationSlots).mockResolvedValue({ available: true, slots: [] });
  vi.mocked(unpublishReviewedSlot).mockResolvedValue({});
});

afterEach(() => {
  auth.permissions = undefined;
  setStudioTimeZonePreference("browser");
  flushSync(() => root.unmount());
  container.remove();
  window.history.replaceState({}, "", "/");
  vi.clearAllMocks();
});

describe("WorkflowExecutables", () => {
  it("shows a long list in parts and keeps the part and the search on a refresh", async () => {
    vi.mocked(listExecutables).mockResolvedValue(Array.from({ length: 130 }, (_, index) => ({ ...executableSummary(), artifactId: `artifact-${index}` })));
    vi.mocked(listDefinitions).mockResolvedValue({ definitions: [definitionSummary("Nightly orders")], page: 1, pageSize: 100, totalCount: 1 });
    render(<WorkflowExecutables context={{ baseUrl: "https://server.example" } as StudioEndpointContext} ai={emptyAi()} runInputEditors={[]} browse={{ view: "published", search: "Nightly" }} onBrowseChange={() => {}} />);
    await vi.waitFor(() => expect(container.querySelector("footer")?.textContent).toContain("100 of 130 executables"));
    click("Load more");
    expect(container.querySelector("footer")?.textContent).toBe("130 executables");
    click("Refresh executables");
    await flushAsyncUpdates();
    expect(listExecutables).toHaveBeenCalledTimes(2);
    expect(container.querySelector("footer")?.textContent).toBe("130 executables");
  });

  it.each([
    { permissions: ["workflows/runtime:read", "workflows/publishing:read"], offered: ["Export"] },
    { permissions: ["workflows/runtime:read", "workflows/design:read"], offered: ["Open workflow"] },
    { permissions: ["*:read", "workflows/runtime:execute"], offered: ["Run", "Open workflow", "Export"] },
    { permissions: ["*:read", "workflows/publishing:manage"], offered: ["Open workflow", "Manage publication", "Export", "Unpublish…"] }
  ])("offers the actions that $permissions allow", async ({ permissions, offered }) => {
    auth.permissions = permissions;
    const menu = await openExecutableRowActions(executableSummary({ references: [executableReference()] }));
    expect([...menu.querySelectorAll("[role=menuitem]")].map(item => item.textContent)).toEqual(offered);
  });

  it("suggests publishing for an empty list only to a user who may publish", async () => {
    auth.permissions = ["*:read"];
    vi.mocked(listExecutables).mockResolvedValue([]);
    render(<WorkflowExecutables context={{ baseUrl: "https://server.example" } as StudioEndpointContext} ai={emptyAi()} runInputEditors={[]} browse={{ view: "published", search: "" }} onBrowseChange={() => {}} publishingAvailable />);
    await vi.waitFor(() => expect(container.textContent).toContain("This backend has no published workflows."));
  });

  it("reads retired executables only for the view of all", async () => {
    vi.mocked(listExecutables).mockResolvedValue([]);
    const List = () => {
      const [browse, setBrowse] = useState<ExecutableBrowseLocation>({ view: "published", search: "" });
      return <WorkflowExecutables context={{ baseUrl: "https://server.example" } as StudioEndpointContext} ai={emptyAi()} runInputEditors={[]} browse={browse} onBrowseChange={setBrowse} />;
    };
    render(<List />);
    await vi.waitFor(() => expect(container.textContent).toContain("No executables yet"));
    expect(listExecutables).toHaveBeenLastCalledWith(expect.anything(), { scope: "published", includeRetired: false });
    vi.mocked(listExecutables).mockResolvedValue([executableSummary({ deletedAt: "2026-10-19T00:00:00Z" })]);
    click("All");
    await vi.waitFor(() => expect(container.querySelector('[data-kind="status"] .studio-status-chip, td[data-kind="status"]')?.textContent).toBe("Retired"));
    expect(listExecutables).toHaveBeenLastCalledWith(expect.anything(), { scope: "all", includeRetired: true });
  });

  it("retains results on refresh failure but removes them when access is denied", async () => {
    vi.mocked(listExecutables).mockResolvedValue([executableSummary()]);
    vi.mocked(listDefinitions).mockResolvedValue({ definitions: [definitionSummary("Nightly orders")], page: 1, pageSize: 100, totalCount: 1 });
    render(<WorkflowExecutables context={{} as StudioEndpointContext} ai={emptyAi()} runInputEditors={[]} browse={{ view: "published", search: "" }} onBrowseChange={() => {}} />);
    await vi.waitFor(() => expect(container.textContent).toContain("Nightly orders"));
    vi.mocked(listExecutables).mockRejectedValueOnce(new Error("Temporarily offline"));
    click("Refresh executables");
    await vi.waitFor(() => expect(container.textContent).toContain("Temporarily offline"));
    expect(container.textContent).toContain("Nightly orders");
    vi.mocked(listExecutables).mockRejectedValueOnce(new StudioHttpError(403, "Access denied"));
    click("Refresh executables");
    await vi.waitFor(() => expect(container.textContent).toContain("You don't have permission"));
    expect(container.textContent).not.toContain("Nightly orders");
  });

  it("waits for the workflow names before it says that a search matches nothing", async () => {
    type DefinitionListResult = Awaited<ReturnType<typeof listDefinitions>>;
    let resolveDefinitions!: (response: DefinitionListResult) => void;
    vi.mocked(listExecutables).mockResolvedValue([executableSummary()]);
    vi.mocked(listDefinitions).mockReturnValue(new Promise<DefinitionListResult>(resolve => { resolveDefinitions = resolve; }));
    render(<WorkflowExecutables context={{} as StudioEndpointContext} ai={emptyAi()} runInputEditors={[]} browse={{ view: "published", search: "Nightly orders" }} onBrowseChange={() => {}} />);
    await vi.waitFor(() => expect(listDefinitions).toHaveBeenCalledTimes(1));
    expect(container.textContent).toContain("Loading executables");
    expect(container.textContent).not.toContain("No executables match");
    resolveDefinitions({ definitions: [definitionSummary("Nightly orders")], page: 1, pageSize: 100, totalCount: 1 });
    await vi.waitFor(() => expect(container.querySelector("tbody a")?.textContent).toBe("Nightly orders"));
  });

  it("offers publication management choices for distinct published workflow references", async () => {
    const firstDefinitionId = "workflow/opaque ?#";
    const secondDefinitionId = "workflow/shared";
    const executable = executableSummary({
      definitionId: "legacy-primary-source",
      references: [
        executableReference({ sourceReferenceId: "published-first", definitionId: firstDefinitionId }),
        executableReference({ sourceReferenceId: "published-first-again", definitionId: firstDefinitionId }),
        executableReference({ sourceReferenceId: "published-second", definitionId: secondDefinitionId }),
        executableReference({ sourceReferenceId: "test-run-only", scope: "TestRun", definitionId: "test-run-definition" })
      ]
    });
    vi.mocked(listExecutables).mockResolvedValue([executable]);
    vi.mocked(listDefinitions).mockResolvedValue({ definitions: [
      definitionSummary("Orders", firstDefinitionId),
      definitionSummary("Orders", secondDefinitionId),
      definitionSummary("Test-run source", "test-run-definition")
    ], page: 1, pageSize: 100, totalCount: 3 });
    window.history.replaceState({}, "", "/workflows/executables?backend=selected");

    render(<WorkflowExecutables
      context={{} as StudioEndpointContext}
      ai={emptyAi()}
      runInputEditors={[]}
      browse={{ view: "published", search: "" }} onBrowseChange={() => {}}
      publishingAvailable
    />);
    await flushAsyncUpdates();

    const trigger = container.querySelector<HTMLButtonElement>('button[aria-label^="Actions for"]')!;
    flushSync(() => trigger.click());
    await flushAsyncUpdates();

    const menu = document.body.querySelector<HTMLElement>('[role="menu"]')!;
    const manageChoices = Array.from(menu.querySelectorAll<HTMLButtonElement>("button"))
      .filter(button => button.textContent?.includes("Manage publication"));
    expect(manageChoices.map(button => button.textContent?.replace(/\s+/g, " ").trim())).toEqual([
      "Manage publication · Orders (workflow/opaque ?#)",
      "Manage publication · Orders (workflow/shared)"
    ]);

    flushSync(() => manageChoices[0].click());
    expect(window.location.pathname).toBe("/workflows/definitions");
    expect(new URLSearchParams(window.location.search)).toEqual(new URLSearchParams("?backend=selected&definition=workflow%2Fopaque+%3F%23&panel=artifacts"));
  });

  it("preserves backend selection and removes the panel request for ordinary definition navigation", () => {
    const source = new URL("https://studio.example/workflows/definitions?backend=selected&definition=old#canvas");
    const managed = updateWorkflowDefinitionIdInUrl(source, "workflow/opaque ?#", "artifacts");
    expect(`${managed.pathname}${managed.search}${managed.hash}`).toBe(
      "/workflows/definitions?backend=selected&definition=workflow%2Fopaque+%3F%23&panel=artifacts#canvas"
    );

    const ordinary = updateWorkflowDefinitionIdInUrl(managed, "another-definition");
    expect(ordinary.searchParams.get("definition")).toBe("another-definition");
    expect(ordinary.searchParams.has("panel")).toBe(false);
    expect(ordinary.searchParams.get("backend")).toBe("selected");

    const backToList = updateWorkflowDefinitionIdInUrl(ordinary, null);
    expect(backToList.searchParams.has("definition")).toBe(false);
    expect(backToList.searchParams.has("panel")).toBe(false);
    expect(backToList.searchParams.get("backend")).toBe("selected");
  });

  it.each([
    ["a test run", { scope: "TestRun", definitionId: "test-definition" }, true],
    ["a reference without a workflow", { definitionId: "   " }, true],
    ["a user who may not publish", {}, false]
  ])("does not offer publication management for %s", async (_case, reference, publishingAvailable) => {
    const menu = await openExecutableRowActions(executableSummary({ references: [executableReference(reference)] }), {}, publishingAvailable);
    expect(menu.textContent).not.toMatch(/publication|Unpublish/);
  });

  it("unpublishes the sole live slot serving the exact artifact and refreshes the list", async () => {
    const definitionId = "workflow/live";
    const executable = executableSummary({
      artifactId: "artifact-target",
      definitionId: "legacy-primary-source",
      references: [
        executableReference({ sourceReferenceId: "published-first", definitionId }),
        executableReference({ sourceReferenceId: "published-duplicate", definitionId }),
        executableReference({ sourceReferenceId: "test-run", scope: "TestRun", definitionId: "test-run-only" })
      ]
    });
    const liveMatch = publicationSlotFor("production", "artifact-target", definitionId, 17);
    const otherArtifact = publicationSlotFor("old-slot", "artifact-old", definitionId, 18);
    const foreignSlot = { ...publicationSlotFor("foreign-slot", "artifact-target", definitionId, 19), activeActivationId: "foreign-activation", sourceKind: "artifact-reconciliation", publication: null };
    vi.mocked(listPublicationSlots).mockResolvedValue({ available: true, slots: [liveMatch, otherArtifact, foreignSlot] });

    const menu = await openExecutableRowActions(executable, { [definitionId]: "Live workflow" });
    clickMenuAction(menu, "Unpublish…");
    await flushAsyncUpdates();

    const dialog = document.body.querySelector<HTMLElement>('[role="dialog"]')!;
    expect(dialog.textContent).toContain("Live workflow");
    expect(dialog.textContent).toContain("Slot production");
    expect(dialog.textContent).toContain("Existing runs and other publication slots are unaffected.");
    expect(dialog.querySelectorAll('input[type="radio"]')).toHaveLength(1);
    expect(dialog.textContent).not.toContain("old-slot");
    expect(dialog.textContent).not.toContain("foreign-slot");
    clickDialogConfirm();
    await flushAsyncUpdates();

    expect(unpublishReviewedSlot).toHaveBeenCalledWith(expect.anything(), definitionId, "production", 17);
    expect(listPublicationSlots).toHaveBeenCalledTimes(1);
    expect(listExecutables).toHaveBeenCalledTimes(2);
    expect(document.body.querySelector('[role="dialog"]')).toBeNull();
  });

  it("requires an explicit choice when multiple live slots serve one shared artifact", async () => {
    const firstDefinitionId = "workflow/one";
    const secondDefinitionId = "workflow/two";
    const executable = executableSummary({ artifactId: "shared-artifact", references: [
      executableReference({ sourceReferenceId: "published-one", definitionId: firstDefinitionId }),
      executableReference({ sourceReferenceId: "published-one-again", definitionId: firstDefinitionId }),
      executableReference({ sourceReferenceId: "published-two", definitionId: secondDefinitionId })
    ] });
    vi.mocked(listPublicationSlots).mockImplementation(async (_context, definitionId) => ({
      available: true,
      slots: [publicationSlotFor(definitionId === firstDefinitionId ? "blue" : "green", "shared-artifact", definitionId, definitionId === firstDefinitionId ? 5 : 8)]
    }));

    const menu = await openExecutableRowActions(executable, { [firstDefinitionId]: "First workflow", [secondDefinitionId]: "Second workflow" });
    clickMenuAction(menu, "Unpublish…");
    await flushAsyncUpdates();

    const dialog = document.body.querySelector<HTMLElement>('[role="dialog"]')!;
    const choices = Array.from(dialog.querySelectorAll<HTMLInputElement>('input[type="radio"]'));
    expect(choices).toHaveLength(2);
    expect(choices.every(choice => !choice.checked)).toBe(true);
    const confirm = dialog.querySelector<HTMLButtonElement>('button[type="submit"]')!;
    expect(confirm.disabled).toBe(true);
    choices[1].click();
    expect(confirm.disabled).toBe(false);
    clickDialogConfirm();
    await flushAsyncUpdates();

    expect(unpublishReviewedSlot).toHaveBeenCalledWith(expect.anything(), secondDefinitionId, "green", 8);
    expect(listPublicationSlots).toHaveBeenCalledTimes(2);
  });

  it("cancels a reviewed unpublish without sending a command or refreshing", async () => {
    const definitionId = "workflow/cancel";
    const executable = executableSummary({ artifactId: "artifact-cancel", references: [executableReference({ definitionId })] });
    vi.mocked(listPublicationSlots).mockResolvedValue({ available: true, slots: [publicationSlotFor("default", "artifact-cancel", definitionId, 2)] });

    const menu = await openExecutableRowActions(executable);
    clickMenuAction(menu, "Unpublish…");
    await flushAsyncUpdates();
    const dialog = document.body.querySelector<HTMLElement>('[role="dialog"]')!;
    flushSync(() => Array.from(dialog.querySelectorAll<HTMLButtonElement>("button")).find(button => button.textContent?.trim() === "Cancel")!.click());

    expect(unpublishReviewedSlot).not.toHaveBeenCalled();
    expect(listExecutables).toHaveBeenCalledTimes(1);
  });

  it("does not allow unpublishing when no live slot serves the artifact", async () => {
    const definitionId = "workflow/no-match";
    const executable = executableSummary({ artifactId: "artifact-unmatched", references: [executableReference({ definitionId })] });
    vi.mocked(listPublicationSlots).mockResolvedValue({ available: true, slots: [publicationSlotFor("default", "another-artifact", definitionId, 3)] });

    const menu = await openExecutableRowActions(executable);
    clickMenuAction(menu, "Unpublish…");
    await flushAsyncUpdates();

    const dialog = document.body.querySelector<HTMLElement>('[role="dialog"]')!;
    expect(dialog.textContent).toContain("No live publication slots currently serve this artifact.");
    expect(dialog.querySelector<HTMLButtonElement>('button[type="submit"]')!.disabled).toBe(true);
    expect(unpublishReviewedSlot).not.toHaveBeenCalled();
  });

  it("shows slot-read failures and offers a retry without enabling unpublish", async () => {
    const definitionId = "workflow/read-error";
    const executable = executableSummary({ artifactId: "artifact-read-error", references: [executableReference({ definitionId })] });
    vi.mocked(listPublicationSlots)
      .mockResolvedValueOnce({ available: false, reason: "Runtime activation slot reads are unavailable." })
      .mockResolvedValueOnce({ available: true, slots: [publicationSlotFor("default", "artifact-read-error", definitionId, 4)] });

    const menu = await openExecutableRowActions(executable);
    clickMenuAction(menu, "Unpublish…");
    await flushAsyncUpdates();

    let dialog = document.body.querySelector<HTMLElement>('[role="dialog"]')!;
    expect(dialog.textContent).toContain("Runtime activation slot reads are unavailable.");
    expect(dialog.querySelector<HTMLButtonElement>('button[type="submit"]')!.disabled).toBe(true);
    flushSync(() => Array.from(dialog.querySelectorAll<HTMLButtonElement>("button")).find(button => button.textContent?.includes("Reload slots"))!.click());
    await flushAsyncUpdates();

    dialog = document.body.querySelector<HTMLElement>('[role="dialog"]')!;
    expect(dialog.querySelectorAll('input[type="radio"]')).toHaveLength(1);
    expect(listPublicationSlots).toHaveBeenCalledTimes(2);
  });

  it("hides reviewed unpublish when the backend does not advertise that command", async () => {
    const definitionId = "workflow/legacy";
    vi.mocked(getPublicationSlotLifecycleSupport).mockResolvedValue({ unpublish: true, unpublishReviewed: false, restore: false });
    const executable = executableSummary({ references: [executableReference({ definitionId })] });

    const menu = await openExecutableRowActions(executable);

    expect(Array.from(menu.querySelectorAll<HTMLButtonElement>("button"), button => button.textContent?.trim())).toContain("Manage publication");
    expect(Array.from(menu.querySelectorAll<HTMLButtonElement>("button"), button => button.textContent?.trim())).not.toContain("Unpublish…");
  });

  it("reloads the reviewed slot after a stale response and requires a fresh confirmation", async () => {
    const definitionId = "workflow/stale";
    const executable = executableSummary({ artifactId: "artifact-stale", references: [executableReference({ definitionId })] });
    vi.mocked(listPublicationSlots)
      .mockResolvedValueOnce({ available: true, slots: [publicationSlotFor("default", "artifact-stale", definitionId, 6)] })
      .mockResolvedValueOnce({ available: true, slots: [publicationSlotFor("default", "artifact-stale", definitionId, 7)] });
    vi.mocked(unpublishReviewedSlot)
      .mockRejectedValueOnce(new StudioHttpError(409, "The publication slot changed."))
      .mockResolvedValue({});

    const menu = await openExecutableRowActions(executable);
    clickMenuAction(menu, "Unpublish…");
    await flushAsyncUpdates();
    clickDialogConfirm();
    await flushAsyncUpdates();

    const dialog = document.body.querySelector<HTMLElement>('[role="dialog"]')!;
    expect(dialog.textContent).toContain("changed after you reviewed it");
    const freshChoice = dialog.querySelector<HTMLInputElement>('input[type="radio"]')!;
    expect(freshChoice.checked).toBe(false);
    expect(dialog.querySelector<HTMLButtonElement>('button[type="submit"]')!.disabled).toBe(true);
    freshChoice.click();
    clickDialogConfirm();
    await flushAsyncUpdates();

    expect(unpublishReviewedSlot).toHaveBeenNthCalledWith(1, expect.anything(), definitionId, "default", 6);
    expect(unpublishReviewedSlot).toHaveBeenNthCalledWith(2, expect.anything(), definitionId, "default", 7);
    expect(listPublicationSlots).toHaveBeenCalledTimes(2);
    expect(listExecutables).toHaveBeenCalledTimes(2);
    expect(document.body.querySelector('[role="dialog"]')).toBeNull();
  });

  it("opens the inspector from the name and the source workflow from the menu, on the same backend", async () => {
    window.history.replaceState({}, "", "/workflows/executables?backend=runtime");
    const menu = await openExecutableRowActions(executableSummary(), { "definition-1": "Nightly orders" });
    clickMenuAction(menu, "Open workflow");
    expect(window.location.pathname).toBe("/workflows/definitions");
    expect(new URLSearchParams(window.location.search)).toEqual(new URLSearchParams("?definition=definition-1&backend=runtime"));
    window.history.replaceState({}, "", "/workflows/executables?backend=runtime");
    flushSync(() => container.querySelector<HTMLAnchorElement>("tbody a")!.click());
    expect(window.location.pathname + window.location.search).toBe("/workflows/executables/artifact-1?backend=runtime");
  });
});

function executableSummary(overrides: Partial<WorkflowExecutableSummary> = {}): WorkflowExecutableSummary {
  return {
    artifactId: "artifact-1",
    artifactVersion: "12.4",
    artifactHash: "sha256:artifact-hash",
    definitionId: "definition-1",
    definitionVersionId: "definition-version-1",
    sourceKind: "WorkflowDefinitionVersion",
    sourceId: "source-1",
    sourceVersion: "12.4",
    createdAt: "2026-10-18T00:00:00Z",
    rootActivityType: "Elsa.Workflows.WriteLine",
    rootActivityVersion: "1.0.0",
    nodeCount: 1,
    references: [],
    ...overrides
  };
}

function executableReference(overrides: Partial<WorkflowExecutableReference> = {}): WorkflowExecutableReference {
  return {
    sourceReferenceId: "reference-1",
    artifactId: "artifact-1",
    definitionId: "definition-1",
    definitionVersionId: "definition-version-1",
    artifactVersion: "12.4",
    createdAt: "2026-10-18T00:00:00Z",
    scope: "Published",
    ...overrides
  };
}

function definitionSummary(name: string, id = "definition-1"): WorkflowDefinitionSummary {
  return {
    id,
    name,
    createdAt: "2026-10-18T00:00:00Z",
    lastModifiedAt: "2026-10-18T00:00:00Z",
    versionCount: 1
  };
}

function emptyAi() {
  return {
    promptActions: { list: () => [] },
    dispatchPrompt: () => {}
  } as unknown as StudioAssistantRegistry;
}

async function openExecutableRowActions(executable: WorkflowExecutableSummary, names: Record<string, string> = {}, publishingAvailable = true) {
  const definitionIds = Array.from(new Set([executable.definitionId, ...(executable.references ?? []).map(reference => reference.definitionId)]))
    .filter((id): id is string => Boolean(id?.trim()));
  vi.mocked(listExecutables).mockResolvedValue([executable]);
  vi.mocked(listDefinitions).mockResolvedValue({
    definitions: definitionIds.map(id => definitionSummary(names[id] ?? id, id)),
    page: 1,
    pageSize: 100,
    totalCount: definitionIds.length
  });
  render(<WorkflowExecutables
    context={{ baseUrl: "https://server.example" } as StudioEndpointContext}
    ai={emptyAi()}
    runInputEditors={[]}
    browse={{ view: "published", search: "" }} onBrowseChange={() => {}}
    publishingAvailable={publishingAvailable}
  />);
  await flushAsyncUpdates();
  const trigger = container.querySelector<HTMLButtonElement>('button[aria-label^="Actions for"]')!;
  flushSync(() => trigger.click());
  await flushAsyncUpdates();
  return document.body.querySelector<HTMLElement>('[role="menu"]')!;
}

function publicationSlotFor(slotName: string, artifactId: string, definitionId: string, revision: number) {
  const slot = publishedSlot(slotName, { artifactId, definitionId });
  return { ...slot, definitionId, slotId: `${definitionId}:${slotName}`, revision };
}

function clickMenuAction(menu: HTMLElement, label: string) {
  const action = Array.from(menu.querySelectorAll<HTMLButtonElement>("button")).find(button => button.textContent?.includes(label));
  if (!action) throw new Error(`Menu action '${label}' was not rendered.`);
  flushSync(() => action.click());
}

function clickDialogConfirm() {
  const dialog = document.body.querySelector<HTMLElement>('[role="dialog"]');
  const confirm = dialog?.querySelector<HTMLButtonElement>('button[type="submit"]');
  if (!confirm) throw new Error("Dialog confirmation button was not rendered.");
  flushSync(() => confirm.click());
}

function click(name: string) {
  flushSync(() => [...container.querySelectorAll<HTMLButtonElement>("button")].find(button => (button.ariaLabel ?? button.textContent) === name)!.click());
}

async function flushAsyncUpdates() {
  for (let i = 0; i < 6; i += 1) await new Promise<void>(resolve => setTimeout(resolve, 0));
  flushSync(() => {});
}
