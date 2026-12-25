import { getNotifications } from "../shared/notifications";
import React from "react";
import { Zap } from "lucide-react";
import { flushSync } from "react-dom";
import { createRoot } from "react-dom/client";
import { describe, expect, it, onTestFinished, vi } from "vitest";
import { flowchartActivity } from "./fixtures/workflowCatalog";
import { authSessionEndedEvent, requestStudioNavigation, StudioWorkspaceTabProvider, type StudioBackendSession, type StudioRuntimeIdentity } from "@elsa-workflows/studio-sdk";
import { register, type WorkflowDesignerPanelContext } from "../module";
import { activationSlotReadsUnavailableReason, type Publication } from "../publishing/publishingApi";
import type { WorkflowActivationSlot } from "../runs/runtimeApi";
import { activationSlot, deactivatedActivationSlot, importedActivationSlot, publicationRecord, versionDetails } from "./fixtures/publicationSlots";
import { createDraftSnapshotId } from "../editor/editorHelpers";
import { ValidationPanel } from "../editor/editorPanels";
import { WorkflowLazyBoundary } from "../shared/WorkflowLazyBoundary";
import { createActivityDefinitionRecoveryStore } from "../activity-definitions/activityDefinitionRecovery";
import { capabilityDocument, definition, renderRegisteredRoute, response, runJavaScriptTypeKey, testApi } from "./routeRenderingHelpers";
import { historyCoverage, historyEvent, historyPage } from "../runs/history/__tests__/runtimeHistoryFixtures";

// Per-test teardown lives in the shared afterEach in routeRenderingHelpers.tsx.

describe("workflows module", () => {
  it("retains spaces while typing a workflow activity display name", async () => {
    const draft = draftWithFlowchartRoot();
    vi.stubGlobal("ResizeObserver", class { observe() {} unobserve() {} disconnect() {} });
    vi.stubGlobal("fetch", vi.fn(async (input: RequestInfo | URL) => {
      const url = String(input);
      if (url.includes("/activities/availability/diagnostics")) return response({ items: [], sets: [] });
      if (url.includes("/activities")) return response({ activities: [flowchartActivity()] });
      if (url.includes("/definitions/definition-1")) return response({ definition: definition(), draft, versions: [] });
      return response({ items: [] });
    }));
    const { container, unmount } = await renderRegisteredRoute("/workflows/definitions?definition=definition-1", api => {
      api.runtime.workflows = { autosaveEnabledByDefault: false };
    });
    await waitForEditor(container);
    await waitForButtonByText(container, "Details");
    await click(buttonByText(container, "Details"));
    const input = [...container.querySelectorAll<HTMLLabelElement>("label")].find(label => label.textContent?.startsWith("Display name"))!.control as HTMLInputElement;
    await fill(input, "Approve ");
    expect(input.value).toBe("Approve ");
    await fill(input, input.value + "order");
    expect(input.value).toBe("Approve order");
    await unmount();
  });

  for (const authoring of [false, true]) it(`suggests publishing for an empty executables list only where a user can, with workflow design ${authoring ? "available" : "absent"}`, async () => {
    const capabilities = capabilityDocument();
    if (!authoring) capabilities.capabilities = capabilities.capabilities.filter(item => item.id !== "elsa.api.workflow-design");
    vi.stubGlobal("fetch", vi.fn(async () => response({ executables: [] })));
    const { container, unmount } = await renderRegisteredRoute("/workflows/executables?backend=selected", api => {
      Object.defineProperty(api, "backendSession", { value: {
        key: "selected-lifetime", profile: { id: "selected", name: "Selected", baseUrl: api.backend.baseUrl, environment: "Test", source: "configuration" },
        context: api.backend, identity: { status: "anonymous", roles: [], permissions: [] }, capabilities,
        pendingWrites: 0, disposed: false, refreshCapabilities: async () => capabilities
      } satisfies StudioBackendSession });
    }, false, capabilities);
    await waitForText(container, "No executables yet");
    expect(container.textContent).toContain(authoring ? "Publish a workflow to create its executable." : "This backend has no published workflows.");
    await unmount();
  });

  it("retries failed workflow metadata through the toolbar Save before releasing navigation", async () => {
    let metadataWrites = 0;
    vi.stubGlobal("fetch", vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      if (url.includes("/definitions/definition-1") && init?.method === "PATCH") {
        metadataWrites++;
        return metadataWrites === 1 ? response({ message: "Offline" }, 500)
          : response({ definition: definition({ name: "Renamed workflow" }), draft: workflowDraft(), versions: [] });
      }
      if (url.includes("/drafts/draft-1") && init?.method === "PUT") return response(workflowDraft());
      if (url.includes("/activities")) return response({ activities: [] });
      if (url.includes("/definitions/definition-1")) return response({ definition: definition(), draft: workflowDraft(), versions: [] });
      return response({ items: [] });
    }));
    const { container, unmount } = await renderRegisteredRoute("/workflows/definitions?definition=definition-1");
    await waitForEditor(container);
    await click(buttonByText(container, "Properties"));
    const name = inputByLabel(container, "Workflow name")!;
    await fill(name, "Renamed workflow");
    flushSync(() => name.dispatchEvent(new FocusEvent("focusout", { bubbles: true })));
    await waitForText(container, "Couldn't save name/description.");
    expect(metadataWrites).toBe(1);
    expect(requestStudioNavigation("/workflows/definitions", "/settings/backends")).toBe(false);
    await click(buttonByText(container, "Save"));
    await vi.waitFor(() => expect(metadataWrites).toBe(2));
    await vi.waitFor(() => expect(requestStudioNavigation("/workflows/definitions", "/settings/backends")).toBe(true));
    expect(inputByLabel(container, "Workflow name")?.value).toBe("Renamed workflow");
    await unmount();
  });

  it("renders a draft without validationErrors as valid", () => {
    const draft = workflowDraft();
    delete (draft as { validationErrors?: unknown }).validationErrors;
    const container = document.createElement("div");
    const root = createRoot(container);

    try {
      flushSync(() => root.render(<ValidationPanel draft={draft} onRepair={vi.fn()} />));
      expect(container.textContent).toContain("No validation issues found");
    } finally {
      flushSync(() => root.unmount());
    }
  });

  it("does not register the importer from Workflows even when the backend supports it", () => {
    const api = testApi();
    const capabilities = capabilityDocument();
    capabilities.capabilities.push({
      id: "elsa.api.elsa3-import",
      contractVersion: "1",
      links: [
        { rel: "import-collections", href: "migration/elsa3/reusable-activities/collections" },
        { rel: "apply-drafts", href: "migration/elsa3/reusable-activities/collections/{collectionHandle}/apply-drafts" }
      ]
    });
    const session = {
      key: "test", profile: { id: "test", name: "Test", baseUrl: api.backend.baseUrl, environment: "Test", source: "configuration" },
      context: api.backend, identity: { status: "anonymous", roles: [], permissions: [] }, capabilities,
      pendingWrites: 0, disposed: false, refreshCapabilities: async () => capabilities
    } satisfies StudioBackendSession;
    Object.defineProperty(api, "backendSession", { value: session });
    register(api);

    const importPath = "/workflows/activity-definitions/import-elsa3";
    expect(api.navigation.list().some(item => item.path === importPath)).toBe(false);
    expect(api.routes.list().some(route => route.path === importPath)).toBe(false);
  });

  it("registers Runs navigation while preserving instance routes", () => {
    const api = testApi();

    register(api);

    expect(api.featureAreas.list()).toEqual([
      expect.objectContaining({ id: "workflows", title: "Workflows", ownedPaths: ["/workflows"] })
    ]);
    expect(api.navigation.list()).toEqual([
      expect.objectContaining({ id: "workflows", path: "/workflows/definitions", activePathPrefix: "/workflows", placement: "build", childDisplay: "links" }),
      expect.objectContaining({ id: "workflows-definitions", label: "Definitions", parentId: "workflows", placement: "build" }),
      expect.objectContaining({ id: "workflows-runs", label: "Runs", path: "/workflows/instances", placement: "operate", parentId: undefined }),
      expect.objectContaining({ id: "workflows-executables", path: "/workflows/executables", placement: "build", parentId: "workflows" }),
      expect.objectContaining({ id: "workflows-activity-definitions", label: "Activity definitions", path: "/workflows/activity-definitions", placement: "library" }),
      expect.objectContaining({ id: "workflows-activity-upgrades", label: "Activity upgrades", placement: "library" }),
      expect.objectContaining({ id: "workflows-templates", label: "Templates", path: "/workflows/templates", placement: "library" }),
      expect.objectContaining({ id: "workflows-activity-availability", label: "Activity availability", path: "/workflows/activity-availability", placement: "authoring", parentId: undefined }),
      expect.objectContaining({ id: "workflows-triggers", label: "Triggers", path: "/workflows/triggers", icon: Zap, parentId: undefined, placement: "operate" })
    ]);
    expect(api.routes.list()).toEqual([
      expect.objectContaining({ id: "workflows-triggers-list", path: "/workflows/triggers" }),
      expect.objectContaining({ id: "workflows-triggers-create", path: "/workflows/triggers/new" }),
      expect.objectContaining({ id: "workflows-triggers-delivery", path: "/workflows/triggers/deliveries/:deliveryId" }),
      expect.objectContaining({ id: "workflows-triggers-details", path: "/workflows/triggers/:triggerId" }),
      expect.objectContaining({ id: "workflows-tags-list", path: "/workflows/tags" }),
      expect.objectContaining({ id: "workflows-tags-create", path: "/workflows/tags/new" }),
      expect.objectContaining({ id: "workflows-tags-edit", path: "/workflows/tags/:tagId" }),
      expect.objectContaining({ id: "workflows-views", label: "Saved views", path: "/workflows/views", requiresBackend: [{ id: "elsa.api.workflow-design", contractVersion: "1", relations: ["workflow-views", "workflow-view"] }] }),
      expect.objectContaining({ id: "workflows-templates", path: "/workflows/templates" }),
      expect.objectContaining({ id: "workflows-activity-upgrades", path: "/workflows/activity-definitions/upgrades" }),
      expect.objectContaining({ id: "workflows-activity-definitions", path: "/workflows/activity-definitions" }),
      expect.objectContaining({ id: "agent-activity-definition", path: "/agents/definitions" }),
      expect.objectContaining({ id: "workflows-definitions", path: "/workflows/definitions" }),
      expect.objectContaining({ id: "workflows-executables", path: "/workflows/executables" }),
      expect.objectContaining({ id: "workflows-executable-inspector", label: "Executable Inspector", path: "/workflows/executables/:artifactId" }),
      expect.objectContaining({ id: "workflows-instances", label: "Workflow runs", path: "/workflows/instances" }),
      expect.objectContaining({ id: "workflows-instance-detail", label: "Workflow run", path: "/workflows/instances/:workflowExecutionId" }),
      expect.objectContaining({ id: "workflows-activity-availability", label: "Activity availability", path: "/workflows/activity-availability" })
    ]);
    expect(api.expressionEditors.list()).toEqual([
      expect.objectContaining({ id: "studio.workflows.variable-reference", createDefaultValue: expect.any(Function) }),
      expect.objectContaining({ id: "elsa.object-expression-editor", createDefaultValue: expect.any(Function) }),
      expect.objectContaining({ id: "studio.workflows.input-reference", createDefaultValue: expect.any(Function) }),
      expect.objectContaining({ id: "studio.workflows.activity-result-reference", createDefaultValue: expect.any(Function) }),
      expect.objectContaining({ id: "studio.workflows.activity-data-member-reference", createDefaultValue: expect.any(Function) })
    ]);
  });

  it("clears Activity Definition recovery on logout without mounting the editor route", () => {
    const { api } = apiWithRecoveryDraft({ tenantId: "tenant-1", subject: "author-1" });

    register(api);
    expect(window.localStorage.length).toBe(1);
    window.dispatchEvent(new Event(authSessionEndedEvent));

    expect(window.localStorage.length).toBe(0);
  });

  it("reacts on behalf of only the latest registration when register() runs more than once, instead of stacking a listener per call", () => {
    const { api: firstApi, store: firstStore } = apiWithRecoveryDraft({ tenantId: "tenant-1", subject: "author-1" });
    const { api: secondApi, store: secondStore } = apiWithRecoveryDraft({ tenantId: "tenant-2", subject: "author-2" });

    register(firstApi);
    register(secondApi);
    expect(window.localStorage.length).toBe(2);
    window.dispatchEvent(new Event(authSessionEndedEvent));

    // A listener stacked per register() call would also react on firstApi's now-stale closure and
    // clear its recovery entry too. Only one listener should be live, bound to the latest registration.
    expect(secondStore.read(activityDefinitionRecoveryDraft())).toBeNull();
    expect(firstStore.read(activityDefinitionRecoveryDraft())).not.toBeNull();
  });

  it("tears down a route host its test never unmounted before the next test starts", async () => {
    vi.stubGlobal("fetch", vi.fn(async () => response({ items: [] })));
    const { container } = await renderRegisteredRoute();

    // Stands in for a test that fails before its own `await unmount()`.
    // Relies on vitest 2.1.9 running `onTestFinished` callbacks after `afterEach` hooks
    // (@vitest/runner's `runTest`); if a future vitest reorders that, this canary would
    // pass vacuously or fail without explanation.
    onTestFinished(() => expect(container.isConnected).toBe(false));
  });

  it("returns to the template catalog without reloading when a deferred designer fails", () => {
    const container = document.createElement("div");
    const root = createRoot(container);
    const consoleError = vi.spyOn(console, "error").mockImplementation(() => undefined);
    const BrokenSurface = () => { throw new Error("chunk unavailable"); };
    const TemplateRoute = () => {
      const [showCatalog, setShowCatalog] = React.useState(false);
      return showCatalog ? <h1>Your templates</h1> : (
        <WorkflowLazyBoundary label="template designer" recoveryAction={{ label: "Back to templates", onClick: () => setShowCatalog(true) }}>
          <BrokenSurface />
        </WorkflowLazyBoundary>
      );
    };

    try {
      flushSync(() => root.render(<TemplateRoute />));

      const alert = container.querySelector("[role='alert']");
      expect(alert?.textContent).toContain("Unable to load template designer");
      expect(alert?.textContent).toContain("unexpected error");
      expect(alert?.textContent).not.toContain("updated while this page was open");
      expect(buttonByText(container, "Reload page")).toBeTruthy();
      flushSync(() => buttonByText(container, "Back to templates")?.click());
      expect(container.textContent).toContain("Your templates");
      expect(buttonByText(container, "Back to templates")).toBeNull();
    } finally {
      flushSync(() => root.unmount());
      consoleError.mockRestore();
    }
  });

  it.each([
    "Unable to preload CSS for /assets/WorkflowEditor.css",
    "The requested module '/assets/WorkflowEditor.js' does not provide an export named 'WorkflowEditor'"
  ])("recognizes a deferred module asset failure: %s", message => {
    const container = document.createElement("div");
    const root = createRoot(container);
    const consoleError = vi.spyOn(console, "error").mockImplementation(() => undefined);
    const BrokenSurface = () => { throw new Error(message); };

    try {
      flushSync(() => root.render(
        <WorkflowLazyBoundary label="template designer">
          <BrokenSurface />
        </WorkflowLazyBoundary>
      ));

      const alert = container.querySelector("[role='alert']");
      expect(alert?.textContent).toContain("Unable to load template designer");
      expect(alert?.textContent).toContain("updated while this page was open");
      expect(alert?.textContent).not.toContain("unexpected error");
    } finally {
      flushSync(() => root.unmount());
      consoleError.mockRestore();
    }
  });

  it.each([
    {
      label: "legacy start",
      dispatch: { workflowExecutionId: "wfexec-published-run" },
      feedback: { level: "success", title: "Run started", message: "Started Hello World." }
    },
    {
      label: "write-free completion",
      dispatch: { workflowExecutionId: null, persistenceOutcome: "Volatile", actorStatus: "Finished" },
      feedback: { level: "success", title: "Run completed in memory", message: "Hello World completed in memory." }
    },
    {
      label: "committed fault",
      dispatch: { workflowExecutionId: "wfexec-faulted", persistenceOutcome: "Committed", actorStatus: "Faulted" },
      feedback: { level: "error", title: "Run faulted", message: "Hello World faulted." }
    },
    {
      label: "in-memory fault",
      dispatch: { workflowExecutionId: null, persistenceOutcome: "Volatile", actorStatus: "Faulted" },
      feedback: { level: "error", title: "Run faulted", message: "Hello World faulted." }
    },
    {
      label: "unconfirmed execution",
      dispatch: { workflowExecutionId: null, persistenceOutcome: "Unknown", reason: "InlineStartOutcomeUnknown" },
      httpStatus: 504,
      feedback: { level: "info", title: "Run outcome unavailable", message: "The workflow may still run. Check Runs before starting it again." }
    }
  ])("loads the published definition run action on demand and reports $label", async ({ dispatch, feedback, httpStatus }) => {
    const fetchMock = vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      if (url.endsWith("/runtime/workflows/executables/artifact-current/execute") && init?.method === "POST") {
        return response(dispatch, httpStatus);
      }
      if (url.includes("/runtime/workflows/executables")) return response([
        executable({
          artifactId: "artifact-current",
          definitionVersionId: "version-1",
          references: [executableReference({
            artifactId: "artifact-current",
            sourceReferenceId: "published-reference",
            definitionVersionId: "version-1"
          })]
        })
      ]);
      if (url.endsWith("/design/workflows/versions/version-1")) {
        return response({ id: "version-1", version: "1.0.0", state: { inputs: [] } });
      }
      return response({ items: [definition({ publishedVersionId: "version-1" })] });
    });
    vi.stubGlobal("fetch", fetchMock);
    const { api, container, unmount } = await renderRegisteredRoute();

    try {
      await waitForText(container, "Hello World");
      const menu = await openDefinitionActions(container, "Hello World");
      expect(menu.textContent).toContain("Run");
      await click(buttonByText(menu, "Run"));

      await vi.waitFor(() => expect(fetchMock).toHaveBeenCalledWith(
        "https://server.example/runtime/workflows/executables/artifact-current/execute",
        expect.objectContaining({ method: "POST" })
      ));
      await vi.waitFor(() => expect(api.notifications!.notify).toHaveBeenCalledWith(dispatch.workflowExecutionId
        ? expect.objectContaining({
          ...feedback,
          link: { label: "Open run", path: expect.stringContaining(`/workflows/instances/${dispatch.workflowExecutionId}`) }
        })
        : feedback));
    } finally {
      await unmount();
    }
  });

  it("preserves definition browse context while opening a workflow", async () => {
    vi.stubGlobal("fetch", vi.fn(async (input: RequestInfo | URL) => {
      const url = String(input);
      const slotResponse = publicationSlotResponse(url, [publishedSlot("artifact-current")]);
      if (slotResponse) return slotResponse;
      if (url.includes("/activities")) return response({ activities: [] });
      if (url.includes("/definitions/definition-1")) return response({ definition: definition(), draft: null, versions: [] });
      return response({ items: [definition()] });
    }));
    const { container, unmount } = await renderRegisteredRoute(
      "/workflows/definitions?folderId=folder%2Fopaque&state=all&search=hello", undefined, false, folderBrowseCapabilities()
    );

    await waitForText(container, "Hello World");
    await click(container.querySelector("tbody .studio-row-link"));

    const parameters = new URLSearchParams(window.location.search);
    expect(Object.fromEntries(parameters)).toEqual({
      folderId: "folder/opaque",
      state: "all",
      search: "hello",
      definition: "definition-1"
    });

    await unmount();
  });

  it.each(["Cancel", "Escape"])("restores the editor Run control after contract loading and %s", async dismiss => {
    stubWorkflowEditorFetch();
    const originalFetch = globalThis.fetch;
    let releaseContract!: (value: Response) => void;
    const contract = new Promise<Response>(resolve => { releaseContract = resolve; });
    let requestedContract = false;
    const requests: { url: string; method: string }[] = [];
    vi.stubGlobal("fetch", vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      requests.push({ url, method: init?.method ?? (input instanceof Request ? input.method : "GET") });
      if (url.includes("/runtime/workflows/executables")) return response([
        executable({ references: [executableReference({ definitionVersionId: "version-1" })] })
      ]);
      if (url.includes("/design/workflows/versions/version-1")) { requestedContract = true; return contract; }
      return originalFetch(input, init);
    }));
    const { container, unmount } = await renderRegisteredRoute("/workflows/definitions?definition=definition-1");
    try {
      const run = await vi.waitFor(() => {
        const candidate = container.querySelector<HTMLButtonElement>(".wf-run-published-button");
        expect(candidate?.disabled).toBe(false);
        return candidate!;
      }, { timeout: 5_000 });
      run.focus();
      await click(run);
      await vi.waitFor(() => { expect(requestedContract).toBe(true); expect(run.disabled).toBe(true); });
      // Native browsers blur a control when it is disabled; reproduce that observable state in jsdom.
      const previousTabIndex = document.body.getAttribute("tabindex");
      document.body.tabIndex = -1;
      document.body.focus();
      if (previousTabIndex === null) document.body.removeAttribute("tabindex");
      else document.body.setAttribute("tabindex", previousTabIndex);
      expect(document.activeElement).toBe(document.body);
      const version = workflowDefinitionVersionDetails();
      releaseContract(response({ ...version, state: { ...version.state, inputs: [workflowInput()] } }));
      const dialog = await vi.waitFor(() => {
        const candidate = document.body.querySelector<HTMLElement>('[role="dialog"]');
        expect(candidate?.textContent).toContain("Provide the workflow inputs");
        return candidate!;
      });
      await vi.waitFor(() => expect(dialog.contains(document.activeElement)).toBe(true));
      if (dismiss === "Cancel") await click(buttonByText(dialog, "Cancel"));
      else (document.activeElement as HTMLElement).dispatchEvent(new KeyboardEvent("keydown", { key: "Escape", bubbles: true }));
      await vi.waitFor(() => expect(document.body.contains(dialog)).toBe(false));
      await vi.waitFor(() => expect(document.activeElement).toBe(run));
      expect(run.isConnected).toBe(true);
      expect(run.disabled).toBe(false);
      expect(requests.filter(request => request.method === "POST" && request.url.includes("/runtime/"))).toEqual([]);
    } finally { releaseContract(response(null, 499)); await unmount(); }
  }, 15_000);

  it("enables workflow editor autosave by default when not configured", async () => {
    stubWorkflowEditorFetch();

    const { container, unmount } = await renderRegisteredRoute("/workflows/definitions?definition=definition-1");

    await waitForText(container, "Review & publish");
    await click(container.querySelector<HTMLButtonElement>('[aria-label="More workflow actions"]')!);
    expect(document.querySelector('[role="menuitemcheckbox"]')?.getAttribute("aria-checked")).toBe("true");

    await unmount();
  }, 15_000);

  it("uses the configured workflow editor autosave default", async () => {
    stubWorkflowEditorFetch();

    const { container, unmount } = await renderRegisteredRoute("/workflows/definitions?definition=definition-1", api => {
      api.runtime.workflows = { autosaveEnabledByDefault: false };
    });

    await waitForText(container, "Review & publish");
    await click(container.querySelector<HTMLButtonElement>('[aria-label="More workflow actions"]')!);
    expect(document.querySelector('[role="menuitemcheckbox"]')?.getAttribute("aria-checked")).toBe("false");

    await unmount();
  });

  it("renders the activity palette as a category tree with activity descriptions", async () => {
    vi.stubGlobal("ResizeObserver", class {
      observe() {}
      unobserve() {}
      disconnect() {}
    });
    vi.stubGlobal("fetch", vi.fn(async (input: RequestInfo | URL) => {
      const url = String(input);
      if (url.includes("/activities")) return response({ activities: [
        activity({
          activityVersionId: "write-line-v1",
          activityTypeKey: "Elsa.WriteLine",
          category: "Primitives",
          displayName: "Write Line",
          description: "Writes a line to the console."
        }),
        activity({
          activityVersionId: "flowchart-v1",
          activityTypeKey: "Elsa.Flowchart",
          category: "Composition",
          displayName: "Flowchart",
          description: "Runs activities as a graph."
        })
      ] });
      if (url.includes("/definitions/definition-1")) return response({ definition: definition(), draft: workflowDraft(), versions: [] });
      return response({ items: [definition()] });
    }));
    const { container, unmount } = await renderRegisteredRoute("/workflows/definitions?definition=definition-1");

    await waitForText(container, "Write Line");

    const tree = container.querySelector("[role='tree'][aria-label='Available activities']");
    expect(tree).toBeTruthy();
    expect(tree?.textContent).toContain("Composition");
    expect(tree?.textContent).toContain("Primitives");
    expect(tree?.textContent).toContain("Write Line");
    expect(tree?.textContent).not.toContain("Elsa.WriteLine");

    const writeLine = Array.from(container.querySelectorAll<HTMLButtonElement>(".wf-palette-activity"))
      .find(button => button.textContent?.includes("Write Line"));
    expect(writeLine?.getAttribute("role")).toBe("treeitem");
    expect(writeLine?.getAttribute("title")).toBe(
      "Writes a line to the console. — Version 1.0.0");
    expect(writeLine?.textContent).toContain("Writes a line to the console.");
    expect(writeLine?.querySelector(".wf-activity-icon")).toBeTruthy();
    expect(writeLine?.querySelector(".wf-palette-activity-grip")).toBeTruthy();

    const primitives = Array.from(container.querySelectorAll<HTMLButtonElement>(".wf-palette-category-toggle"))
      .find(button => button.textContent?.includes("Primitives"));
    expect(primitives?.getAttribute("aria-expanded")).toBe("true");
    await click(primitives ?? null);

    expect(primitives?.getAttribute("aria-expanded")).toBe("false");
    expect(tree?.textContent).not.toContain("Write Line");

    await unmount();
  });

  it("exposes canvas nodes as named controls, synchronizes keyboard selection, and focuses palette insertions", async () => {
    vi.stubGlobal("ResizeObserver", class {
      observe() {}
      unobserve() {}
      disconnect() {}
    });
    vi.stubGlobal("fetch", vi.fn(async (input: RequestInfo | URL) => {
      const url = String(input);
      if (url.includes("/activities")) return response({ activities: [
        activity({
          activityVersionId: "write-line-v1",
          activityTypeKey: "Elsa.WriteLine",
          category: "Primitives",
          displayName: "Write Line",
          executionType: "Action"
        })
      ] });
      if (url.includes("/definitions/definition-1")) return response({
        definition: definition(),
        draft: draftWithFlowchartRoot([
          { nodeId: "write-line-1", activityVersionId: "write-line-v1", inputs: [], outputs: [], structure: null },
          { nodeId: "write-line-2", activityVersionId: "write-line-v1", inputs: [], outputs: [], structure: null }
        ]),
        versions: []
      });
      return response({ items: [definition()] });
    }));
    const { container, unmount } = await renderRegisteredRoute("/workflows/definitions?definition=definition-1");

    await waitForCanvasNode(container, "Write Line");
    const first = container.querySelector<HTMLElement>(".wf-canvas .react-flow__node[data-id='write-line-1']")!;
    expect(first.getAttribute("role")).toBe("button");
    expect(first.getAttribute("aria-label")).toContain("Activity type: Elsa.WriteLine");
    expect(first.getAttribute("aria-label")).toContain("State: authoring");
    expect(first.getAttribute("aria-pressed")).toBe("false");
    const descriptionId = first.getAttribute("aria-describedby")!;
    expect(document.getElementById(descriptionId)?.textContent).toContain("Press Tab to move between canvas items");

    first.focus();
    flushSync(() => first.dispatchEvent(new KeyboardEvent("keydown", { key: "Enter", bubbles: true })));
    await flushPromises();
    expect(first.getAttribute("aria-pressed")).toBe("true");
    expect(container.querySelector(".wf-inspector")?.textContent).toContain("write-line-1");

    const second = container.querySelector<HTMLElement>(".wf-canvas .react-flow__node[data-id='write-line-2']")!;
    second.focus();
    flushSync(() => second.dispatchEvent(new KeyboardEvent("keydown", { key: " ", bubbles: true })));
    await flushPromises();
    expect(second.getAttribute("aria-pressed")).toBe("true");
    expect(container.querySelector(".wf-inspector")?.textContent).toContain("write-line-2");

    const paletteActivity = container.querySelector<HTMLButtonElement>(".wf-palette-activity")!;
    await click(paletteActivity);
    for (let attempt = 0; attempt < 20 && container.querySelectorAll(".wf-canvas .react-flow__node").length < 3; attempt += 1) {
      await flushPromises();
    }
    await new Promise<void>(resolve => requestAnimationFrame(() => resolve()));
    const focused = document.activeElement as HTMLElement;
    expect(focused.classList.contains("react-flow__node")).toBe(true);
    expect(focused.getAttribute("aria-pressed")).toBe("true");

    await unmount();
  });

  it("supports resizing, collapsing, and maximizing workflow side panels", async () => {
    vi.stubGlobal("ResizeObserver", class {
      observe() {}
      unobserve() {}
      disconnect() {}
    });
    vi.stubGlobal("fetch", vi.fn(async (input: RequestInfo | URL) => {
      const url = String(input);
      if (url.includes("/activities")) return response({ activities: [
        activity({
          activityVersionId: "write-line-v1",
          activityTypeKey: "Elsa.WriteLine",
          category: "Primitives",
          displayName: "Write Line"
        })
      ] });
      if (url.includes("/definitions/definition-1")) return response({ definition: definition(), draft: workflowDraft(), versions: [] });
      return response({ items: [definition()] });
    }));
    const { container, unmount } = await renderRegisteredRoute("/workflows/definitions?definition=definition-1");

    await waitForText(container, "Write Line");

    const editor = container.querySelector(".wf-editor-body");
    expect(editor).toBeTruthy();
    expect(container.querySelectorAll(".wf-side-resize-handle")).toHaveLength(2);
    expect(buttonByLabel(container, "Collapse activities panel")).toBeTruthy();
    expect(buttonByLabel(container, "Maximize inspector panel")).toBeTruthy();

    await click(buttonByLabel(container, "Collapse activities panel"));
    expect(editor?.className).toContain("palette-collapsed");
    expect(buttonByLabel(container, "Expand activities panel")).toBeTruthy();

    await click(buttonByLabel(container, "Expand activities panel"));
    expect(editor?.className).not.toContain("palette-collapsed");

    await click(buttonByLabel(container, "Maximize inspector panel"));
    expect(editor?.className).toContain("inspector-maximized");
    expect(buttonByLabel(container, "Restore inspector panel")).toBeTruthy();

    await click(buttonByLabel(container, "Restore inspector panel"));
    expect(editor?.className).not.toContain("inspector-maximized");

    const inspectorSeparator = container.querySelector<HTMLElement>("[aria-label='Resize inspector panel']");
    inspectorSeparator?.dispatchEvent(new KeyboardEvent("keydown", { key: "ArrowLeft", bubbles: true }));
    await flushPromises();
    flushSync(() => {});
    expect(inspectorSeparator?.getAttribute("aria-valuenow")).toBe("336");

    await unmount();
  });

  it("hosts module-contributed workflow side panel tabs", async () => {
    vi.stubGlobal("ResizeObserver", class {
      observe() {}
      unobserve() {}
      disconnect() {}
    });
    vi.stubGlobal("fetch", vi.fn(async (input: RequestInfo | URL) => {
      const url = String(input);
      if (url.includes("/activities")) return response({ activities: [
        activity({
          activityVersionId: "write-line-v1",
          activityTypeKey: "Elsa.WriteLine",
          category: "Primitives",
          displayName: "Write Line"
        })
      ] });
      if (url.includes("/definitions/definition-1")) return response({
        definition: definition(),
        draft: draftWithFlowchartRoot(),
        versions: []
      });
      return response({ items: [definition()] });
    }));
    const captured = capturingPanel();
    const { container, unmount } = await renderRegisteredRoute("/workflows/definitions?definition=definition-1", api => {
      api.workflowDesigner.panels.add({
        id: "custom.left",
        title: "Library",
        side: "left",
        order: 50,
        component: () => <div className="custom-left-panel">Module left panel</div>
      });
      api.workflowDesigner.panels.add({
        id: "custom.right",
        title: "Audit",
        side: "right",
        order: 50,
        component: captured.component
      });
    });

    await waitForText(container, "Write Line");
    expect(container.querySelector("[role='tablist'][aria-label='Activities panel tabs']")?.textContent).toContain("Library");
    expect(container.querySelector("[role='tablist'][aria-label='Inspector panel tabs']")?.textContent).toContain("Audit");

    await click(buttonByText(container, "Library"));
    expect(container.textContent).toContain("Module left panel");

    // With nothing selected the panel context mirrors the inspector's owner fallback: the inspected
    // activity is the root scope owner while selectedActivity stays null.
    await click(buttonByText(container, "Audit"));
    expect(container.textContent).toContain("Module right panel");
    expect(captured.context?.inspectedIsScopeOwner).toBe(true);
    expect(captured.context?.inspectedActivity?.nodeId).toBe("root");
    expect(captured.context?.inspectedActivitySlots).toHaveLength(1);
    expect(captured.context?.selectedActivity).toBeNull();
    expect(captured.context?.currentScopeOwner?.nodeId).toBe("root");

    await unmount();
  });

  it("provides a null inspected context to contributed panels when the draft has no root", async () => {
    vi.stubGlobal("ResizeObserver", class {
      observe() {}
      unobserve() {}
      disconnect() {}
    });
    vi.stubGlobal("fetch", vi.fn(async (input: RequestInfo | URL) => {
      const url = String(input);
      if (url.includes("/activities")) return response({ activities: [] });
      if (url.includes("/definitions/definition-1")) return response({ definition: definition(), draft: workflowDraft(), versions: [] });
      return response({ items: [definition()] });
    }));
    const captured = capturingPanel();
    const { container, unmount } = await renderRegisteredRoute("/workflows/definitions?definition=definition-1", api => {
      api.workflowDesigner.panels.add({ id: "custom.right", title: "Audit", side: "right", order: 50, component: captured.component });
    });

    await waitForText(container, "Audit");
    await click(buttonByText(container, "Audit"));

    // No root activity: there is no scope owner to fall back to, so the panel still mounts and the
    // inspected view is empty rather than crashing.
    expect(container.textContent).toContain("Module right panel");
    expect(captured.context?.inspectedActivity).toBeNull();
    expect(captured.context?.inspectedIsScopeOwner).toBe(false);
    expect(captured.context?.inspectedActivitySlots).toHaveLength(0);
    expect(captured.context?.selectedActivity).toBeNull();

    await unmount();
  });

  it("shows current workflow artifacts in the designer right panel", async () => {
    vi.stubGlobal("ResizeObserver", class {
      observe() {}
      unobserve() {}
      disconnect() {}
    });
    const writeText = vi.fn(async () => undefined);
    const clipboardDescriptor = Object.getOwnPropertyDescriptor(navigator, "clipboard");
    Object.defineProperty(navigator, "clipboard", { configurable: true, value: { writeText } });
    const fetchMock = vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      if (init?.method === "POST" && url.endsWith("/executables/artifact-current/execute")) {
        return response({ workflowExecutionId: "wfexec-artifacts-1" });
      }
      if (url.includes("/design/workflows/versions/version-1")) {
        const version = workflowDefinitionVersionDetails();
        return response({ ...version, state: { ...version.state, inputs: [workflowInput()] } });
      }
      const slotResponse = publicationSlotResponse(url, [
        publishedSlot("artifact-current"),
        publishedSlot("artifact-no-live", "canary")
      ]);
      if (slotResponse) return slotResponse;
      if (url.includes("/runtime/workflows/executables")) return response([
        executable({
          artifactId: "artifact-current",
          definitionId: "definition-1",
          artifactVersion: "2.0.0",
          references: [executableReference({
            sourceReferenceId: "reference-current",
            artifactId: "artifact-current",
            definitionVersionId: "version-1"
          })]
        }),
        executable({ artifactId: "artifact-no-live", definitionId: "definition-1", references: [] }),
        executable({ artifactId: "artifact-other", definitionId: "definition-2", sourceId: "definition-2" })
      ]);
      if (url.includes("/activities")) return response({ activities: [
        activity({
          activityVersionId: "write-line-v1",
          activityTypeKey: "Elsa.WriteLine",
          category: "Primitives",
          displayName: "Write Line"
        })
      ] });
      if (url.includes("/definitions/definition-1")) return response({ definition: definition(), draft: workflowDraft(), versions: [] });
      return response({ items: [definition()] });
    });
    vi.stubGlobal("fetch", fetchMock);
    const { container, unmount } = await renderRegisteredRoute("/workflows/definitions?definition=definition-1");

    try {
      await waitForText(container, "Write Line");
      await click(buttonByText(container, "Artifacts"));
      await waitForText(container, "artifact-current");

      expect(container.textContent).toContain("Version 2.0.0");
      expect(container.textContent).not.toContain("artifact-other");
      const unavailableRun = buttonByLabel(container, "Run executable artifact-no-live") as HTMLButtonElement;
      expect(unavailableRun.disabled).toBe(true);
      expect(unavailableRun.title).toContain("No live published reference");

      await click(buttonByLabel(container, "Copy executable ID artifact-current"));
      expect(writeText).toHaveBeenCalledWith("artifact-current");
      expect(getNotifications().notify).toHaveBeenCalledWith(expect.objectContaining({ level: "success", title: "Copied executable ID" }));
      expect(container.textContent).not.toContain("Copied executable ID");

      await click(buttonByLabel(container, "Run executable artifact-current"));
      await waitForText(document.body, "Provide the workflow inputs for this run.");
      await fill(inputByLabel(document.body, "Greeting"), "Hello from artifacts");
      await click(buttonByText(document.body, "Run workflow"));
      await vi.waitFor(() => expect(container.querySelector('.studio-alert a[href$="/workflows/instances/wfexec-artifacts-1"]')).not.toBeNull());
      expect(fetchMock.mock.calls.map(([url]) => String(url))).toContain(
        "https://server.example/design/workflows/versions/version-1"
      );
      const executeCall = fetchMock.mock.calls.find(([url, init]) => String(url).endsWith("/executables/artifact-current/execute") && init?.method === "POST");
      expect(JSON.parse(String(executeCall?.[1]?.body))).toEqual({
        inputs: { Greeting: "Hello from artifacts" },
        sourceReferenceId: "reference-current"
      });

      await click(buttonByText(container, "Open list"));
      expect(window.location.pathname).toBe("/workflows/executables");
      expect(window.location.search).toBe("?definition=definition-1");
    } finally {
      await unmount();
      if (clipboardDescriptor) Object.defineProperty(navigator, "clipboard", clipboardDescriptor);
      else Reflect.deleteProperty(navigator, "clipboard");
    }
  });

  it("opens the canvas activity picker and inserts an activity into an empty flowchart", async () => {
    vi.stubGlobal("ResizeObserver", class {
      observe() {}
      unobserve() {}
      disconnect() {}
    });
    vi.stubGlobal("fetch", vi.fn(async (input: RequestInfo | URL) => {
      const url = String(input);
      if (url.includes("/activities")) return response({ activities: [
        activity({
          activityVersionId: "write-line-v1",
          activityTypeKey: "Elsa.WriteLine",
          category: "Primitives",
          displayName: "Write Line",
          description: "Writes a line to the console."
        })
      ] });
      if (url.includes("/definitions/definition-1")) return response({
        definition: definition(),
        draft: draftWithFlowchartRoot(),
        versions: []
      });
      return response({ items: [definition()] });
    }));
    const { container, unmount } = await renderRegisteredRoute("/workflows/definitions?definition=definition-1");

    await waitForText(container, "Add activity");
    await click(buttonByText(container, "Add activity"));
    expect(inputByLabel(container, "Search activities")).toBeTruthy();
    await click(optionByText(container, "Write Line"));
    await flushPromises();

    expect(container.querySelector(".wf-node")?.textContent).toContain("Write Line");

    await unmount();
  });

  it("renders Sequence insertion boundaries instead of manual connection handles", async () => {
    vi.stubGlobal("ResizeObserver", class {
      observe() {}
      unobserve() {}
      disconnect() {}
    });
    vi.stubGlobal("fetch", vi.fn(async (input: RequestInfo | URL) => {
      const url = String(input);
      if (url.includes("/activities")) return response({ activities: [
        activity({
          activityVersionId: "sequence-v1",
          activityTypeKey: "Elsa.Sequence",
          category: "Composition",
          displayName: "Sequence",
          designFacets: [{
            kind: "elsa.sequence.structure",
            schemaVersion: "1.0.0",
            payload: {
              mode: "sequence",
              supportsScopedVariables: true,
              slots: [{ name: "Sequence.Activities", property: "activities", displayName: "Activities", cardinality: "many" }],
              initialPayload: { activities: [] }
            }
          }]
        }),
        activity({
          activityVersionId: "write-line-v1",
          activityTypeKey: "Elsa.WriteLine",
          category: "Primitives",
          displayName: "Write Line"
        })
      ] });
      if (url.includes("/definitions/definition-1")) return response({
        definition: definition(),
        draft: workflowDraft({
          state: {
            variables: [],
            rootActivity: sequenceRoot([{
              nodeId: "write-line-1",
              activityVersionId: "write-line-v1",
              inputs: [],
              outputs: []
            }]),
            inputs: [],
            outputs: []
          }
        }),
        versions: []
      });
      return response({ items: [definition()] });
    }));
    const { container, unmount } = await renderRegisteredRoute("/workflows/definitions?definition=definition-1");

    await waitForButtonByLabel(container, "Insert step after Write Line");
    expect(container.querySelector(".react-flow__handle.source")).toBeNull();
    await click(buttonByLabel(container, "Insert step after Write Line"));
    await click(optionByText(container, "Write Line"));
    await flushPromises();
    expect(container.querySelectorAll(".wf-sequence-step")).toHaveLength(2);

    await unmount();
  });

  it("adds one activity for one palette drag onto the canvas", async () => {
    vi.stubGlobal("ResizeObserver", class {
      observe() {}
      unobserve() {}
      disconnect() {}
    });
    vi.stubGlobal("fetch", vi.fn(async (input: RequestInfo | URL) => {
      const url = String(input);
      if (url.includes("/activities")) return response({ activities: [
        activity({
          activityVersionId: "write-line-v1",
          activityTypeKey: "Elsa.WriteLine",
          category: "Primitives",
          displayName: "Write Line",
          description: "Writes a line to the console."
        })
      ] });
      if (url.includes("/definitions/definition-1")) return response({
        definition: definition(),
        draft: draftWithFlowchartRoot(),
        versions: []
      });
      return response({ items: [definition()] });
    }));
    const { container, unmount } = await renderRegisteredRoute("/workflows/definitions?definition=definition-1");

    await waitForText(container, "Write Line");
    const paletteActivity = container.querySelector(".wf-palette-activity");
    const canvas = container.querySelector<HTMLElement>(".wf-canvas");
    const reactFlow = container.querySelector<HTMLElement>(".react-flow");
    if (!canvas || !reactFlow) throw new Error("Canvas not found");
    stubRect(canvas, { left: 100, top: 100, right: 900, bottom: 700, width: 800, height: 600 });
    stubRect(reactFlow, { left: 100, top: 100, right: 900, bottom: 700, width: 800, height: 600 });
    const restoreElementFromPoint = stubElementFromPoint(reactFlow);

    try {
      const dataTransfer = dragDataTransfer();
      dispatchDragEvent(paletteActivity, "dragstart", { dataTransfer, clientX: 220, clientY: 220 });
      dispatchDragEvent(reactFlow, "drop", { dataTransfer, clientX: 360, clientY: 300 });
      dispatchDragEvent(paletteActivity, "dragend", { dataTransfer, clientX: 360, clientY: 300 });
      await flushPromises();
      flushSync(() => {});

      expect(container.querySelectorAll(".wf-canvas .wf-node")).toHaveLength(1);
    } finally {
      restoreElementFromPoint();
      await unmount();
    }
  });

  it("renders an unsupported root activity as a fixed selectable node without flow ports", async () => {
    vi.stubGlobal("ResizeObserver", class {
      observe() {}
      unobserve() {}
      disconnect() {}
    });
    vi.stubGlobal("fetch", vi.fn(async (input: RequestInfo | URL) => {
      const url = String(input);
      if (url.includes("/activities")) return response({ activities: [
        activity({
          activityVersionId: "write-line-v1",
          activityTypeKey: "Elsa.Activities.Primitives.Activities.NativeWriteLine",
          category: "Primitives",
          displayName: "Write Line",
          description: "Writes a line to the console."
        })
      ] });
      if (url.includes("/definitions/definition-1")) return response({
        definition: definition(),
        draft: workflowDraft({
          state: {
            variables: [],
            rootActivity: {
              nodeId: "write-line-root",
              activityVersionId: "write-line-v1",
              inputs: [],
              outputs: [],
              structure: null
            },
            inputs: [],
            outputs: []
          }
        }),
        versions: []
      });
      return response({ items: [definition()] });
    }));
    const { container, unmount } = await renderRegisteredRoute("/workflows/definitions?definition=definition-1");

    await waitForCanvasNode(container, "Write Line");

    const activityNodes = container.querySelectorAll(".wf-canvas .wf-node");
    expect(activityNodes).toHaveLength(1);
    expect(activityNodes[0].textContent).toContain("Write Line");
    // With no authored input to summarize, the subtitle falls back to the bare kind and keeps
    // `category · kind` in its tooltip (#468).
    const subtitle = activityNodes[0].querySelector(".wf-node-copy small");
    expect(subtitle?.textContent).toBe("Action");
    expect(subtitle?.getAttribute("title")).toBe("Primitives · Action");
    expect(activityNodes[0].textContent).not.toContain("Elsa.WriteLine");
    expect(activityNodes[0].getAttribute("data-icon")).toBe("terminal");
    expect(container.querySelectorAll(".wf-canvas .react-flow__handle")).toHaveLength(0);
    expect(buttonByText(container, "Add activity")).toBeNull();

    await click(container.querySelector(".wf-canvas .react-flow__node"));

    expect(container.querySelector(".wf-inspector")?.textContent).toContain("write-line-root");
    expect(container.querySelector(".wf-inspector")?.textContent).toContain("write-line-v1");
    expect(container.querySelector(".wf-inspector")?.textContent).toContain("Elsa.Activities.Primitives.Activities.NativeWriteLine");

    await unmount();
  });

  it("keeps a sensitive input's stored value out of the canvas node subtitle and its tooltip", async () => {
    vi.stubGlobal("ResizeObserver", class {
      observe() {}
      unobserve() {}
      disconnect() {}
    });
    const storedValue = "stored-value-words";
    vi.stubGlobal("fetch", vi.fn(async (input: RequestInfo | URL) => {
      const url = String(input);
      if (url.includes("/activities")) return response({ activities: [
        activity({
          activityVersionId: "send-v1",
          activityTypeKey: "Elsa.Activities.Send",
          category: "Primitives",
          displayName: "Send",
          inputs: [{ name: "Token", referenceKey: "token", typeName: "System.String", isWrapped: true, isSensitive: true }]
        })
      ] });
      if (url.includes("/definitions/definition-1")) return response({
        definition: definition(),
        draft: draftWithFlowchartRoot([{
          nodeId: "send-1",
          activityVersionId: "send-v1",
          inputs: [{ referenceKey: "token", value: { value: storedValue, expressionType: "Literal" } }],
          outputs: [],
          structure: null
        }]),
        versions: []
      });
      return response({ items: [definition()] });
    }));
    const { container, unmount } = await renderRegisteredRoute("/workflows/definitions?definition=definition-1");

    await waitForCanvasNode(container, "Send");
    const subtitle = container.querySelector(".wf-canvas .react-flow__node[data-id='send-1'] .wf-node-copy small");
    expect(subtitle?.textContent).toBe("Protected value");
    expect(subtitle?.getAttribute("title")).toBe("Protected value — Primitives · Action");
    expect(container.querySelector(".wf-canvas")?.innerHTML).not.toContain(storedValue);

    await unmount();
  });

  it("renders descriptor-driven properties and saves wrapped input edits", async () => {
    vi.stubGlobal("ResizeObserver", class {
      observe() {}
      unobserve() {}
      disconnect() {}
    });
    const fetchMock = vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      if (init?.method === "PUT") return response({ ...workflowDraft(JSON.parse(String(init.body))), validationErrors: [] });
      if (url.includes("/design/activities/catalog")) return response({ activities: [catalogActivity(writeLineDescriptor())] });
      if (url.includes("/expressions/descriptors")) return response({ items: [
        { type: "Literal", displayName: "Literal", editingMode: "literal" },
        { type: "JavaScript", displayName: "JavaScript", editingMode: "text" }
      ] });
      if (url.includes("/activities")) return response({ activities: [
        activity({
          activityVersionId: "write-line-v1",
          activityTypeKey: "Elsa.WriteLine",
          category: "Primitives",
          displayName: "Write Line",
          description: "Writes a line to the console."
        })
      ] });
      if (url.includes("/definitions/definition-1")) return response({
        definition: definition(),
        draft: workflowDraft({
          state: {
            variables: [],
            rootActivity: {
              nodeId: "write-line-root",
              activityVersionId: "write-line-v1",
              inputs: [],
              outputs: [],
              structure: null
            },
            inputs: [],
            outputs: []
          }
        }),
        versions: []
      });
      return response({ items: [definition()] });
    });
    vi.stubGlobal("fetch", fetchMock);
    const { container, unmount } = await renderRegisteredRoute("/workflows/definitions?definition=definition-1");

    await waitForCanvasNode(container, "Write Line");
    await click(container.querySelector(".wf-canvas .react-flow__node"));
    const writeLineNode = Array.from(container.querySelectorAll(".react-flow__node"))
      .find(node => node.textContent?.includes("Write Line")) ?? null;
    await click(writeLineNode);
    await waitForText(container, "Text");
    expect(container.querySelector("select.wf-property-syntax")).toBeNull();
    expect(container.querySelector(".wf-expression-field .wf-syntax-picker.inline")).toBeTruthy();
    expect(container.querySelector(".wf-property-row > .wf-syntax-picker:not(.inline)")).toBeNull();

    await click(container.querySelector(".wf-syntax-picker-trigger"));
    expect(document.body.querySelector(".wf-syntax-picker-menu")?.textContent).toContain("Literal");
    expect(document.body.querySelector(".wf-syntax-picker-menu")?.textContent).toContain("JavaScript");

    await fill(container.querySelector<HTMLInputElement>(".wf-property-row input[type='text']"), "Hello from properties");
    await click(buttonByLabel(container, "Open expanded Text editor"));
    const expandedDialog = document.body.querySelector<HTMLElement>(".wf-property-editor-dialog");
    expect(expandedDialog).not.toBeNull();
    expect(expandedDialog?.textContent).toContain("Property editor");
    await fill(textareaByLabel(expandedDialog!, "Text expanded value"), "Hello from expanded editor\nwith more room");
    await click(buttonByText(expandedDialog!, "Close"));

    await click(buttonByText(container, "Save"));

    const putCall = fetchMock.mock.calls.find(([url, init]) => String(url).includes("/drafts/draft-1") && init?.method === "PUT");
    expect(putCall).toBeTruthy();
    const savedRoot = JSON.parse(String(putCall?.[1]?.body)).state.rootActivity;
    // The wire payload carries the authored value in the canonical `inputs` array (ArgumentState),
    // not as a top-level `text` property — that mismatch is what made WriteLine print blank lines.
    expect(savedRoot.text).toBeUndefined();
    expect(savedRoot.inputs).toEqual([
      {
        referenceKey: "text",
        value: { value: "Hello from expanded editor\nwith more room", expressionType: "Literal" }
      }
    ]);

    await unmount();
  });

  it("renders a collection input as a repeater and saves the authored list", async () => {
    vi.stubGlobal("ResizeObserver", class {
      observe() {}
      unobserve() {}
      disconnect() {}
    });
    const fetchMock = vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      if (init?.method === "PUT") return response({ ...workflowDraft(JSON.parse(String(init.body))), validationErrors: [] });
      if (url.includes("/design/activities/catalog")) return response({ activities: [catalogActivity(writeLinesDescriptor())] });
      if (url.includes("/expressions/descriptors")) return response({ items: [
        { type: "Literal", displayName: "Literal", editingMode: "literal" },
        { type: "JavaScript", displayName: "JavaScript", editingMode: "text" }
      ] });
      if (url.includes("/activities")) return response({ activities: [
        activity({
          activityVersionId: "write-lines-v1",
          activityTypeKey: "Elsa.WriteLines",
          category: "Primitives",
          displayName: "Write Lines"
        })
      ] });
      if (url.includes("/definitions/definition-1")) return response({
        definition: definition(),
        draft: workflowDraft({
          state: {
            variables: [],
            rootActivity: {
              nodeId: "write-lines-root",
              activityVersionId: "write-lines-v1",
              inputs: [],
              outputs: [],
              structure: null
            },
            inputs: [],
            outputs: []
          }
        }),
        versions: []
      });
      return response({ items: [definition()] });
    });
    vi.stubGlobal("fetch", fetchMock);
    const { container, unmount } = await renderRegisteredRoute("/workflows/definitions?definition=definition-1");

    await waitForCanvasNode(container, "Write Lines");
    await click(Array.from(container.querySelectorAll(".react-flow__node"))
      .find(node => node.textContent?.includes("Write Lines")) ?? null);
    await waitForText(container, "Lines");

    // The collection input renders the repeater (not a single text box) and starts empty.
    const repeater = container.querySelector(".wf-collection-editor");
    expect(repeater).toBeTruthy();
    expect(repeater?.querySelector(".wf-collection-empty")).toBeTruthy();

    // Despite the "singleline" hint, the collection does NOT get wrapped in the inline expression-field
    // chrome (whose overlaid picker would stretch over the list and hide the reorder controls). It gets a
    // block syntax picker above the list instead.
    expect(container.querySelector(".wf-expression-field")).toBeNull();
    const syntaxPicker = container.querySelector(".wf-syntax-picker");
    expect(syntaxPicker).toBeTruthy();
    expect(syntaxPicker?.classList.contains("inline")).toBe(false);

    // The conversion disclosure shows a friendly label for the assembly-qualified collection type.
    await click(container.querySelector('[aria-label="Lines property"] .wf-conversion-toggle'));
    expect(container.querySelector(".wf-conversion-expected-type")?.textContent).toBe("Expected type: ICollection<String>");

    const addButton = buttonByText(container, "Add item");
    await click(addButton);
    await click(buttonByText(container, "Add item"));
    const rows = container.querySelectorAll<HTMLInputElement>(".wf-collection-item input[type='text']");
    expect(rows.length).toBe(2);
    await fill(rows[0], "First line");
    await fill(container.querySelectorAll<HTMLInputElement>(".wf-collection-item input[type='text']")[1], "Second line");

    await click(buttonByText(container, "Save"));

    const putCall = fetchMock.mock.calls.find(([url, init]) => String(url).includes("/drafts/draft-1") && init?.method === "PUT");
    expect(putCall).toBeTruthy();
    const savedRoot = JSON.parse(String(putCall?.[1]?.body)).state.rootActivity;
    // The authored list reaches the wire as a typed JSON array under Literal; the backend reads a literal as
    // strict JSON into ICollection<T> (ADR 0091).
    expect(savedRoot.inputs).toEqual([
      {
        referenceKey: "Lines",
        value: { value: ["First line", "Second line"], expressionType: "Literal" }
      }
    ]);
    expect(savedRoot.lines).toBeUndefined();

    await unmount();
  });

  it("reorders collection items via drag and drop", async () => {
    vi.stubGlobal("ResizeObserver", class {
      observe() {}
      unobserve() {}
      disconnect() {}
    });
    vi.stubGlobal("fetch", vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      if (init?.method === "PUT") return response({ ...workflowDraft(JSON.parse(String(init.body))), validationErrors: [] });
      if (url.includes("/design/activities/catalog")) return response({ activities: [catalogActivity(writeLinesDescriptor())] });
      if (url.includes("/expressions/descriptors")) return response({ items: [{ type: "Literal", displayName: "Literal", editingMode: "literal" }] });
      if (url.includes("/activities")) return response({ activities: [
        activity({ activityVersionId: "write-lines-v1", activityTypeKey: "Elsa.WriteLines", category: "Primitives", displayName: "Write Lines" })
      ] });
      if (url.includes("/definitions/definition-1")) return response({
        definition: definition(),
        draft: workflowDraft({
          state: {
            variables: [],
            rootActivity: { nodeId: "write-lines-root", activityVersionId: "write-lines-v1", inputs: [], outputs: [], structure: null },
            inputs: [],
            outputs: []
          }
        }),
        versions: []
      });
      return response({ items: [definition()] });
    }));
    const { container, unmount } = await renderRegisteredRoute("/workflows/definitions?definition=definition-1");

    await waitForCanvasNode(container, "Write Lines");
    await click(Array.from(container.querySelectorAll(".react-flow__node")).find(node => node.textContent?.includes("Write Lines")) ?? null);
    await waitForText(container, "Lines");

    const rowInputs = () => Array.from(container.querySelectorAll<HTMLInputElement>(".wf-collection-item input[type='text']"));
    await click(buttonByText(container, "Add item"));
    await click(buttonByText(container, "Add item"));
    await click(buttonByText(container, "Add item"));
    await fill(rowInputs()[0], "A");
    await fill(rowInputs()[1], "B");
    await fill(rowInputs()[2], "C");

    // Drag the first row's handle onto the third row; the list reorders A,B,C -> B,C,A.
    const handles = container.querySelectorAll(".wf-collection-item-handle");
    const rows = container.querySelectorAll(".wf-collection-item");
    const transfer = makeDataTransfer();
    await fireDrag(handles[0], "dragstart", transfer);
    await fireDrag(rows[2], "dragover", transfer);
    await fireDrag(rows[2], "drop", transfer);

    expect(rowInputs().map(row => row.value)).toEqual(["B", "C", "A"]);

    await unmount();
  });

  it("filters the canvas activity picker with keyboard search", async () => {
    vi.stubGlobal("ResizeObserver", class {
      observe() {}
      unobserve() {}
      disconnect() {}
    });
    vi.stubGlobal("fetch", vi.fn(async (input: RequestInfo | URL) => {
      const url = String(input);
      if (url.includes("/activities")) return response({ activities: [
        activity({ activityVersionId: "write-line-v1", activityTypeKey: "Elsa.Activities.WriteLine", category: "Primitives", displayName: "Write Line" }),
        activity({ activityVersionId: "send-email-v1", activityTypeKey: "Elsa.Activities.SendEmail", category: "Email", displayName: "Send Email" })
      ] });
      if (url.includes("/definitions/definition-1")) return response({
        definition: definition(),
        draft: draftWithFlowchartRoot(),
        versions: []
      });
      return response({ items: [definition()] });
    }));
    const { container, unmount } = await renderRegisteredRoute("/workflows/definitions?definition=definition-1");

    await waitForText(container, "Add activity");
    await click(buttonByText(container, "Add activity"));
    await fill(inputByLabel(container, "Search activities"), "email");

    expect(container.querySelector(".wf-connect-menu")?.textContent).toContain("Send Email");
    expect(container.querySelector(".wf-connect-menu")?.textContent).not.toContain("Write Line");

    await unmount();
  });

  it("scopes an artifact delete to the definition when deleting from the editor's artifacts panel", async () => {
    const { api, container, fetchMock, unmount } = await renderArtifactsPanel(
      [publishedSlot("artifact-current")],
      publicationSlotLifecycleCapabilities());

    await waitForText(container, "artifact-current");
    await click(buttonByLabel(container, "Unpublish publication slot default"));
    await flushPromises();

    expect(api.dialogs.confirm).toHaveBeenCalledWith(expect.objectContaining({ message: expect.stringContaining("Existing workflow runs keep their pinned executable") }));
    expect(fetchMock).toHaveBeenCalledWith(
      "https://server.example/publishing/workflows/definition-1/slots/default",
      expect.objectContaining({ method: "DELETE" })
    );

    await unmount();
  });

  it("restores an inactive publication slot through the advertised restore relation", async () => {
    const { container, fetchMock, unmount } = await renderArtifactsPanel(
      [{ view: deactivatedActivationSlot("default") }],
      publicationSlotLifecycleCapabilities());

    await waitForText(container, "No active publication");
    expect(container.textContent).toContain("inactive");
    await click(buttonByLabel(container, "Restore publication slot default"));
    await flushPromises();

    expect(fetchMock).toHaveBeenCalledWith(
      "https://server.example/publishing/workflows/definition-1/slots/default/restore",
      expect.objectContaining({ method: "POST" })
    );

    await unmount();
  });

  it("updates toolbar publication status when a slot is unpublished and restored in the editor", async () => {
    const active = publishedSlot("artifact-current");
    const slots = [active];
    const { container, unmount } = await renderArtifactsPanel(slots, publicationSlotLifecycleCapabilities(), method => {
      slots[0] = method === "DELETE" ? { view: deactivatedActivationSlot("default") } : active;
    });

    await waitForText(container, "Version 1.0.0 active in default");
    await click(buttonByLabel(container, "Unpublish publication slot default"));
    await waitForText(container, "No active published version");
    await waitForText(container, "Restore");
    await click(buttonByLabel(container, "Restore publication slot default"));
    await waitForText(container, "Version 1.0.0 active in default");

    await unmount();
  });

  it("surfaces the backend's 404 when a deactivated slot has no retired publication to restore", async () => {
    const { container, fetchMock, unmount } = await renderArtifactsPanel(
      [{ view: deactivatedActivationSlot("default") }],
      publicationSlotLifecycleCapabilities());

    await waitForText(container, "No active publication");
    fetchMock.mockImplementationOnce(async () => response(
      { title: "No retired publication", detail: "Slot 'default' has no retired publication to restore.", status: 404 },
      404
    ));
    await click(buttonByLabel(container, "Restore publication slot default"));
    await flushPromises();

    await waitForText(container, "Slot 'default' has no retired publication to restore.");
    expect(container.textContent).not.toContain("Restored default");

    await unmount();
  });

  it("shows slot lifecycle commands as unavailable when the backend does not advertise them", async () => {
    const { container, fetchMock, unmount } = await renderArtifactsPanel([
      publishedSlot("artifact-current"),
      { view: activationSlot("canary") }
    ]);

    await waitForText(container, "does not advertise the publication slot unpublish and restore commands");
    const unpublish = buttonByLabel(container, "Unpublish publication slot default") as HTMLButtonElement;
    const restore = buttonByLabel(container, "Restore publication slot canary") as HTMLButtonElement;
    expect(unpublish.disabled).toBe(true);
    expect(restore.disabled).toBe(true);

    await click(unpublish);
    await click(restore);

    expect(fetchMock.mock.calls.some(([url, init]) =>
      String(url).includes("/slots/") && (init?.method === "DELETE" || init?.method === "POST"))).toBe(false);

    await unmount();
  });

  it("labels a slot occupied by another activation source without inventing a publication", async () => {
    const { container, fetchMock, unmount } = await renderArtifactsPanel(
      [{ view: importedActivationSlot() }],
      publicationSlotLifecycleCapabilities());

    await waitForText(container, "Occupied by artifact-reconciliation (orders-bundle), not by a Studio publication");
    expect(buttonByLabel(container, "Unpublish publication slot imported")).toBeNull();
    expect(buttonByLabel(container, "Restore publication slot imported")).toBeNull();
    expect(fetchMock.mock.calls.some(([url]) => String(url).includes("/publishing/publications/"))).toBe(false);

    await unmount();
  });

  it("explains that publication slots are unavailable instead of claiming nothing was published", async () => {
    const capabilities = capabilityDocument();
    const runtime = capabilities.capabilities.find(capability => capability.id === "elsa.api.runtime")!;
    runtime.links = runtime.links.filter(link => !link.rel.startsWith("workflow-activation-slot"));
    const { container, fetchMock, unmount } = await renderArtifactsPanel([publishedSlot("artifact-current")], capabilities);

    await waitForText(container, activationSlotReadsUnavailableReason);
    expect(container.textContent).not.toContain("No published artifacts for this workflow yet.");
    expect(fetchMock.mock.calls.some(([url]) => String(url).includes("/activation-slots/"))).toBe(false);

    await unmount();
  });

  it("creates a workflow definition from catalog-authored initial state without rootKind", async () => {
    let createBody: unknown;
    const fetchMock = vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      if (init?.method === "POST" && url.endsWith("/design/workflows/definitions")) {
        createBody = JSON.parse(String(init.body));
        return response({ definition: definition({ id: "created-definition", name: "Customer onboarding" }), draft: null, versions: [] });
      }
      if (url.includes("/activities")) return response({ activities: [
        activity({ activityVersionId: "flowchart-v1", activityTypeKey: "Elsa.Activities.Flowchart", category: "Composition", displayName: "Flowchart", authoringTemplate: { nodeId: "activity", activityVersionId: "flowchart-v1", inputs: {}, outputs: {}, structure: { kind: "elsa.flowchart.structure", schemaVersion: "1.0.0", payload: { activities: [], connections: [] } } } }),
        activity({ activityVersionId: "sequence-v1", activityTypeKey: "Elsa.Activities.Sequence", category: "Composition", displayName: "Sequence", authoringTemplate: { nodeId: "activity", activityVersionId: "sequence-v1", inputs: {}, outputs: {}, structure: { kind: "elsa.sequence.structure", schemaVersion: "1.0.0", payload: { activities: [] } } } })
      ] });
      if (url.includes("/definitions/created-definition")) return response({ definition: definition({ id: "created-definition", name: "Customer onboarding" }), draft: null, versions: [] });
      return response({ items: [definition()] });
    });
    vi.stubGlobal("fetch", fetchMock);
    const { container, unmount } = await renderRegisteredRoute();

    await waitForText(container, "Hello World");
    await click(buttonByText(container, "New workflow"));
    await vi.waitFor(() => expect(dialog(container).querySelector("h2")?.textContent).toBe("New workflow"));
    const rootCards = dialog(container).querySelectorAll(".wf-root-card");
    expect(rootCards).toHaveLength(3);
    expect(Array.from(rootCards).map(card => card.querySelector(".wf-root-card-title")?.textContent)).toEqual(["Flowchart", "Sequence", "BPMN"]);

    await fill(inputByLabel(dialog(container), "Display name"), "Customer onboarding");
    await fill(textareaByLabel(dialog(container), "Description"), "Creates the first customer workflow.");
    await click(inputByLabel(dialog(container), "Sequence"));
    await click(buttonByText(dialog(container), "Create"));

    await vi.waitFor(() => expect(fetchMock).toHaveBeenCalledWith(
      "https://server.example/design/workflows/definitions",
      expect.objectContaining({ method: "POST" })
    ));
    await waitForUrlParam("definition", "created-definition");
    expect(createBody).toEqual({
      name: "Customer onboarding",
      description: "Creates the first customer workflow.",
      initialState: {
        rootActivity: {
          nodeId: expect.stringMatching(/^sequence-/),
          activityVersionId: "sequence-v1",
          inputs: [],
          outputs: [],
          structure: { kind: "elsa.sequence.structure", schemaVersion: "1.0.0", payload: { activities: [] } }
        }
      }
    });

    await unmount();
  });

  it("opens a newly created workflow when the draft omits validationErrors", async () => {
    const createdDefinition = definition({ id: "created-definition", name: "Customer onboarding" });
    const createdDraft = { ...draftWithFlowchartRoot(), definitionId: "created-definition" };
    delete (createdDraft as { validationErrors?: unknown }).validationErrors;
    vi.stubGlobal("ResizeObserver", class {
      observe() {}
      unobserve() {}
      disconnect() {}
    });
    vi.stubGlobal("fetch", vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      if (init?.method === "POST" && url.endsWith("/design/workflows/definitions")) {
        return response({ definition: createdDefinition, draft: createdDraft, versions: [] });
      }
      if (url.includes("/activities")) return response({ activities: [
        activity({
          activityVersionId: "flowchart-v1",
          activityTypeKey: "Elsa.Activities.Flowchart",
          category: "Composition",
          displayName: "Flowchart",
          authoringTemplate: {
            nodeId: "activity",
            activityVersionId: "flowchart-v1",
            inputs: {},
            outputs: {},
            structure: { kind: "elsa.flowchart.structure", schemaVersion: "1.0.0", payload: { activities: [], connections: [] } }
          }
        })
      ] });
      if (url.includes("/definitions/created-definition")) {
        return response({ definition: createdDefinition, draft: createdDraft, versions: [] });
      }
      return response({ items: [definition()] });
    }));
    const { container, unmount } = await renderRegisteredRoute();

    await waitForText(container, "Hello World");
    await click(buttonByText(container, "New workflow"));
    await vi.waitFor(() => expect(dialog(container).querySelector("h2")?.textContent).toBe("New workflow"));
    await fill(inputByLabel(dialog(container), "Display name"), "Customer onboarding");
    await click(buttonByText(dialog(container), "Create"));

    await waitForText(container, "Review & publish");
    expect(container.textContent).toContain("Checking validation");

    await unmount();
  });

  it("reveals an intent box, requests a metadata suggestion, and applies it to the form", async () => {
    const { container, unmount, publishSuggestion } = await openCreateDialogWithSuggest();
    await fill(textareaByLabel(dialog(container), "Workflow intent"), "Approve large orders");
    await click(buttonByText(dialog(container), "Generate"));

    await publishSuggestion({ text: "Sure!\n```json\n{\"name\": \"Order Approval\", \"description\": \"Routes large orders to approvers.\"}\n```" });

    // Non-autopilot result surfaces an Apply button rather than auto-filling.
    await click(buttonByText(dialog(container), "Apply"));

    expect(inputByLabel(dialog(container), "Display name")?.value).toBe("Order Approval");
    expect(textareaByLabel(dialog(container), "Description")?.value).toBe("Routes large orders to approvers.");

    await unmount();
  });

  it("auto-fills the create form from an Autopilot suggestion without an Apply step", async () => {
    const { container, unmount, publishSuggestion } = await openCreateDialogWithSuggest();
    await click(buttonByText(dialog(container), "Generate"));

    await publishSuggestion({ autoApply: true, text: "{\"name\": \"Auto Workflow\", \"description\": \"Created by Autopilot.\"}" });

    expect(inputByLabel(dialog(container), "Display name")?.value).toBe("Auto Workflow");
    expect(buttonByText(dialog(container), "Apply")).toBeNull();

    await unmount();
  });

  it("runs a published executable and opens its exact pinned multi-node canvas", async () => {
    vi.stubGlobal("ResizeObserver", class {
      observe() {}
      unobserve() {}
      disconnect() {}
    });
    const fetchMock = vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      if (url.endsWith("/expressions/variable-types")) return response({ items: [{ alias: "String" }] });
      if (init?.method === "POST") return response({
        workflowExecutionId: "wfexec-published-1", persistenceOutcome: "Committed", actorStatus: "Faulted"
      });
      if (url.startsWith("https://server.example/runtime/workflows/instances/wfexec-published-1")) {
        return response(workflowInstanceDetails({
          instance: workflowInstance({ workflowExecutionId: "wfexec-published-1", sourceReferenceId: "ref-new", status: "Faulted", activityCount: 3 }),
          activities: [
            activityExecution({
              activityExecutionId: "root-execution",
              executableNodeId: "exec-root",
              authoredActivityId: "root",
              activityType: "Elsa.Flowchart"
            }),
            activityExecution(),
            activityExecution({
              activityExecutionId: "write-line-2-execution",
              executableNodeId: "exec-write-line-2",
              authoredActivityId: "write-line-2"
            })
          ]
        }));
      }
      if (url.startsWith("https://server.example/runtime/workflows/executables/artifact-1?ref=ref-new")) {
        return response(executableDetail({
          rootActivityType: "Elsa.Flowchart",
          rootActivity: executableWireNode({
            executableNodeId: "exec-root",
            authoredActivityId: "root",
            activityType: "Elsa.Flowchart",
            structureKind: "elsa.flowchart.structure",
            childSlots: [{ name: "Flowchart.Activities", activities: [
              executableWireNode(),
              executableWireNode({ executableNodeId: "exec-write-line-2", authoredActivityId: "write-line-2" })
            ] }],
            connections: [{ source: { nodeId: "write-line-1", port: "Done" }, target: { nodeId: "write-line-2" } }]
          }),
          chosenReference: {
            sourceReferenceId: "ref-new",
            selection: "requested",
            layout: [{ nodeId: "write-line-1", x: 120, y: 100 }, { nodeId: "write-line-2", x: 480, y: 100 }]
          }
        }));
      }
      if (url.startsWith("https://server.example/design/workflows/versions/version-1")) {
        const version = workflowDefinitionVersionDetails();
        return response({
          ...version,
          state: { ...version.state, inputs: [workflowInput()] }
        });
      }
      if (url.startsWith("https://server.example/design/activities/catalog")) {
        return response({ activities: [activity({
          activityVersionId: "write-line-v1",
          activityTypeKey: "Elsa.WriteLine",
          category: "Primitives",
          displayName: "Write Line"
        })] });
      }
      expect(url).toBe("https://server.example/runtime/workflows/executables?scope=Published");
      return response({ executables: [executable({
        rootActivityType: "Elsa.Flowchart",
        sourceKind: "WorkflowDefinitionVersion",
        sourceId: "version-1",
        references: [
          executableReference({ sourceReferenceId: "ref-old", definitionVersionId: "version-0", publishedAt: "2026-06-17T01:00:00Z" }),
          executableReference({ sourceReferenceId: "ref-new", definitionVersionId: "version-1", publishedAt: "2026-06-18T01:00:00Z" })
        ]
      })] });
    });
    vi.stubGlobal("fetch", fetchMock);
    const { container, unmount } = await renderRegisteredRoute("/workflows/executables", undefined, true);

    await waitForExecutableRow(container);
    expect(container.textContent).toContain("Executables");
    expect(container.querySelector("nav[aria-label='Workflow views']")).toBeNull();
    expect(container.textContent).toContain("Flowchart");
    expect(container.textContent).not.toContain("WorkflowDefinitionVersion / version-1 / 1.0.0");
    expect(container.textContent).not.toContain("Elsa.Flowchart");

    await click(await openExecutableAction(container, "Run"));
    await waitForText(document.body, "Provide the workflow inputs for this run.");
    await click(buttonByText(document.body, "Cancel"));
    expect(fetchMock.mock.calls.some(([, init]) => init?.method === "POST")).toBe(false);
    await click(await openExecutableAction(container, "Run"));
    await waitForText(document.body, "Provide the workflow inputs for this run.");
    await fill(inputByLabel(document.body, "Greeting"), "Hello from published run");
    await click(buttonByText(document.body, "Run workflow"));
    await vi.waitFor(() => expect(container.querySelector('.studio-alert a[href$="/workflows/instances/wfexec-published-1"]')).not.toBeNull());
    expect(container.querySelector('.studio-alert[data-tone="danger"]')?.textContent).toContain(" faulted");
    await click(container.querySelector('.studio-alert a'));
    await waitForRunWorkbench(container);

    expect(fetchMock).toHaveBeenCalledWith(
      "https://server.example/runtime/workflows/executables/artifact-1/execute",
      expect.objectContaining({ method: "POST" })
    );
    expect(fetchMock.mock.calls.map(([url]) => String(url))).toContain(
      "https://server.example/design/workflows/versions/version-1"
    );
    const executeCall = fetchMock.mock.calls.find(([url, init]) => String(url).endsWith("/executables/artifact-1/execute") && init?.method === "POST");
    expect(JSON.parse(String(executeCall?.[1]?.body))).toEqual({
      inputs: { Greeting: "Hello from published run" },
      sourceReferenceId: "ref-new"
    });
    expect(window.location.pathname).toBe("/workflows/instances/wfexec-published-1");
    expect(container.querySelectorAll(".wf-instance-canvas .react-flow__node")).toHaveLength(2);
    expect(fetchMock.mock.calls.map(([url]) => String(url))).toContain(
      "https://server.example/runtime/workflows/executables/artifact-1?ref=ref-new"
    );

    await unmount();
  });

  it("names every workflow an executable comes from, and finds it by workflow name or reference ID", async () => {
    const fetchMock = vi.fn(async (input: RequestInfo | URL) => {
      if (String(input).includes("/runtime/workflows/executables")) return response({ executables: [
        executable({ references: [executableReference({ definitionId: "definition-2", sourceReferenceId: "invoice-reference" })] }),
        executable({ artifactId: "artifact-2", definitionId: "definition-3", sourceId: "definition-3" })
      ] });
      return response({ items: [
        definition({ name: "Order processing" }),
        definition({ id: "definition-2", name: "Invoice archive" }),
        definition({ id: "definition-3", name: "Order processing" })
      ] });
    });
    vi.stubGlobal("fetch", fetchMock);
    const { container, unmount } = await renderRegisteredRoute("/workflows/executables");
    await waitForText(container, "Invoice archive");

    const search = inputByLabel(container, "Search executables");
    const names = () => Array.from(container.querySelectorAll("tbody .studio-row-link"), link => link.textContent);
    expect(names()).toEqual(["Order processing, Invoice archive", "Order processing"]);
    for (const term of ["INVOICE", "invoice-reference"]) {
      await fill(search, term);
      expect(names()).toEqual(["Order processing, Invoice archive"]);
    }
    expect(fetchMock).toHaveBeenCalledTimes(2);
    await unmount();
  });

  it("keeps runtime artifacts usable when workflow names cannot be read", async () => {
    vi.stubGlobal("fetch", vi.fn(async (input: RequestInfo | URL) => String(input).includes("/runtime/workflows/executables")
      ? response({ executables: [executable({ sourceId: null })] })
      : response(null, 403)));
    const { container, unmount } = await renderRegisteredRoute("/workflows/executables");
    await waitForText(container, "definition-1");
    expect(container.textContent).not.toContain("could not be loaded");
    await fill(inputByLabel(container, "Search executables"), "version-1");
    expect(container.textContent).toContain("definition-1");
    await unmount();
  });

  it("disables executable-list runs without a live Published reference", async () => {
    vi.stubGlobal("fetch", vi.fn(async () => response({ executables: [executable({ references: [] })] })));
    const { container, unmount } = await renderRegisteredRoute("/workflows/executables");

    await waitForExecutableRow(container);

    const run = await openExecutableAction(container, "Run");
    expect(run.disabled).toBe(true);
    expect(run.title).toContain("Only a published executable can run.");

    await unmount();
  });

  it("reports that executables could not be loaded when the endpoint is unavailable", async () => {
    const fetchMock = vi.fn(async (_input: RequestInfo | URL) => response(null, 404));
    vi.stubGlobal("fetch", fetchMock);
    const { container, unmount } = await renderRegisteredRoute("/workflows/executables");

    await waitForText(container, "Request failed with 404");

    expect(container.textContent).toContain("Executables could not be loaded");
    expect(fetchMock.mock.calls.map(([url]) => String(url))).toEqual([
      "https://server.example/runtime/workflows/executables?scope=Published"
    ]);

    await unmount();
  });

  it("surfaces the structured 409 reference-gate reason when a run is rejected", async () => {
    vi.stubGlobal("fetch", vi.fn(async (_input: RequestInfo | URL, init?: RequestInit) => {
      if (init?.method === "POST") {
        return response({ error: "Workflow executable artifact 'artifact-1' has no live Published reference: the matching reference has expired." }, 409);
      }
      return response({ executables: [executable({ references: [executableReference()] })] });
    }));
    const { container, unmount } = await renderRegisteredRoute("/workflows/executables");

    await waitForExecutableRow(container);
    await click(await openExecutableAction(container, "Run"));
    await waitForText(container, "has no live Published reference");

    expect(container.textContent).toContain("the matching reference has expired");
    expect(container.textContent).toContain("Start a new test run from the definition editor");

    await unmount();
  });

  it("renders the Executable Inspector with the shared Sequence designer, ghost nodes and reference selection", async () => {
    vi.stubGlobal("ResizeObserver", class {
      observe() {}
      unobserve() {}
      disconnect() {}
    });
    const fetchMock = vi.fn(async (input: RequestInfo | URL) => {
      const url = String(input);
      if (url.includes("/executables/artifact-1")) {
        return url.includes("ref=ref-0")
          ? response(executableDetail({ chosenReference: { sourceReferenceId: "ref-0", selection: "requested", layout: [] } }))
          : response(executableDetail({
              chosenReference: {
                sourceReferenceId: "ref-1",
                selection: "newest-live",
                layout: [{ nodeId: "write-line-1", x: 40, y: 20 }, { nodeId: "send-email-1", x: 320, y: 20 }],
                activityPresentation: [{
                  executableNodeId: "exec-write-line-1",
                  displayName: "Log greeting",
                  description: "Writes the user-facing greeting to the console."
                }]
              }
            }));
      }
      if (url.includes("/activities")) return response({ activities: [
        activity({ activityVersionId: "sequence-v1", activityTypeKey: "Elsa.Sequence", displayName: "Sequence" }),
        activity({ activityVersionId: "write-line-v1", activityTypeKey: "Elsa.WriteLine", displayName: "Write Line" })
      ] });
      if (url.includes("/definitions/definition-1")) return response({ definition: definition({ latestVersionId: "version-2", latestVersion: "2.0.0" }), draft: null, versions: [] });
      return response(null, 404);
    });
    vi.stubGlobal("fetch", fetchMock);
    const { container, unmount } = await renderRegisteredRoute("/workflows/executables/artifact-1");

    await waitForText(container, "Showing newest live reference ref-1");

    // Identity panel: workflow name as title, hash as a secondary address, node count.
    expect(container.textContent).toContain("sha256:abc");
    expect(container.textContent).toContain("Executable hash");
    await vi.waitFor(() => expect(container.querySelector("h2")?.textContent).toBe("Hello World · 2.0.0"));
    expect(container.querySelector('[aria-label="Copy Executable ID"]')).toBeTruthy();
    expect(container.querySelector(".wf-executable-toolbar h2")?.textContent).toBe("Hello World · 2.0.0");
    expect(container.querySelector(".wf-executable-canvas > header")).toBeNull();
    await waitForText(container, "Hello World");
    const inspector = container.querySelector(".wf-instance-inspector");
    expect(inspector?.querySelector("h3")).toBeNull();
    expect(inspector?.textContent).not.toContain("Executable Artifact");
    expect(inspector?.textContent).not.toContain("Elsa.Sequence");
    const identityTerms = [...inspector?.querySelectorAll(".wf-instance-meta dt") ?? []].map(dt => dt.textContent);
    expect(identityTerms).toEqual(expect.arrayContaining([
      "Executable ID", "Executable hash", "Root activity", "Nodes", "Created", "Kind", "Scope",
      "Layout source", "Definition ID", "Definition version ID"
    ]));
    for (const label of ["Executable ID", "Executable hash", "Definition ID", "Definition version ID"]) {
      const term = [...inspector?.querySelectorAll(".wf-instance-meta dt") ?? []].find(dt => dt.textContent === label);
      const value = term?.nextElementSibling as HTMLElement | null;
      const identifier = value?.querySelector(".studio-copyable-identifier");
      expect(value?.tagName).toBe("DD");
      expect(identifier?.getAttribute("data-label-placement")).toBe("external");
      expect(identifier?.querySelector(".studio-copyable-identifier__label")).toBeNull();
      expect(identifier?.querySelector("button")?.getAttribute("aria-label")).toBe(`Copy ${label}`);
    }
    expect(container.querySelector(".wf-instance-inspector [role='tab'][aria-selected='true']")?.textContent).toContain("Identity");

    // Canvas: catalog hit renders its display name; the catalog miss is an honest ghost.
    await waitForText(container, "Log greeting");
    const ghost = container.querySelector('[aria-label="Activity unavailable in this environment"]');
    expect(ghost?.closest(".wf-sequence-item")?.textContent).toContain("SendEmail");
    const namedNode = [...container.querySelectorAll<HTMLElement>(".wf-sequence-step")]
      .find(node => node.textContent?.includes("Log greeting"));
    expect(namedNode).toBeTruthy();
    await click(namedNode!);
    expect(container.querySelector(".wf-instance-inspector [role='tab'][aria-selected='true']")?.textContent).toContain("Activity");
    expect(container.textContent).toContain("Writes the user-facing greeting to the console.");

    // The reference is current with the definition's latest version: no drift caption, source link enabled.
    expect(container.textContent).not.toContain("the definition's latest is");
    await vi.waitFor(() => expect(buttonByText(container, "Open source definition")?.disabled).toBe(false));

    // Selecting another reference updates the routed selection. Runtime remains the executable source.
    await click(buttonByText(container, "References (2)"));
    const referenceList = container.querySelector(".wf-reference-list");
    expect(referenceList?.querySelector(".wf-reference-origin")?.textContent).toBe("Hello World");
    expect(referenceList?.textContent).toContain("Version");
    expect(referenceList?.textContent).toContain("2.0.0");
    expect(referenceList?.textContent).toContain("Published");
    await click(buttonByLabel(container, "Show Hello World version 1.0.0"));
    await click(buttonByText(container, "Identity"));
    await waitForText(container, "Showing requested reference ref-0");

    expect(new URLSearchParams(window.location.search).get("ref")).toBe("ref-0");
    expect(fetchMock.mock.calls.map(([url]) => String(url))).toContain("https://server.example/runtime/workflows/executables/artifact-1");

    await unmount();
  });

  it("does not keep the previous workflow name while a different executable loads", async () => {
    vi.stubGlobal("ResizeObserver", class {
      observe() {}
      unobserve() {}
      disconnect() {}
    });
    let releaseNextExecutable: ((value: Response) => void) | undefined;
    let releaseNextDefinition: ((value: Response) => void) | undefined;
    const nextExecutable = new Promise<Response>(resolve => {
      releaseNextExecutable = resolve;
    });
    const nextDefinition = new Promise<Response>(resolve => {
      releaseNextDefinition = resolve;
    });
    vi.stubGlobal("fetch", vi.fn(async (input: RequestInfo | URL) => {
      const url = String(input);
      if (url.includes("/executables/artifact-1")) return response(executableDetail());
      if (url.includes("/executables/artifact-2")) return nextExecutable;
      if (url.includes("/activities")) return response({ activities: [] });
      if (url.includes("/definitions/definition-1")) {
        return response({ definition: definition({ latestVersionId: "version-2", latestVersion: "2.0.0" }), draft: null, versions: [] });
      }
      if (url.includes("/definitions/definition-2")) return nextDefinition;
      return response(null, 404);
    }));
    const { container, unmount } = await renderRegisteredRoute("/workflows/executables/artifact-1");

    await vi.waitFor(() => expect(container.querySelector("h2")?.textContent).toBe("Hello World · 2.0.0"));

    window.history.pushState({}, "", "/workflows/executables/artifact-2");
    window.dispatchEvent(new PopStateEvent("popstate"));

    await vi.waitFor(() => expect(container.querySelector("h2")?.textContent).toBe("Executable artifact-2"));
    expect(container.querySelector("h2")?.textContent).not.toContain("Hello World");

    releaseNextExecutable?.(response(executableDetail({
      artifactId: "artifact-2",
      chosenReference: { sourceReferenceId: "ref-2", selection: "newest-live", layout: [] },
      references: [executableReference({
        sourceReferenceId: "ref-2",
        artifactId: "artifact-2",
        definitionId: "definition-2",
        artifactVersion: "1.0.0",
        sourceVersion: "1.0.0"
      })]
    })));

    await vi.waitFor(() => {
      const sourceAction = [...container.querySelectorAll<HTMLButtonElement>(".wf-executable-toolbar button")]
        .find(button => button.getAttribute("aria-label")?.startsWith("Open source definition unavailable:"));
      expect(sourceAction?.disabled).toBe(true);
      expect(sourceAction?.getAttribute("aria-label")).toContain("Checking the source definition");
    });

    releaseNextDefinition?.(response({ definition: definition({ id: "definition-2", name: "Invoice settlement" }), draft: null, versions: [] }));
    await vi.waitFor(() => expect(container.querySelector("h2")?.textContent).toBe("Invoice settlement · 1.0.0"));
    await unmount();
  });

  it("shows executable identity in designer-inspector language", async () => {
    vi.stubGlobal("ResizeObserver", class {
      observe() {}
      unobserve() {}
      disconnect() {}
    });
    vi.stubGlobal("fetch", vi.fn(async (input: RequestInfo | URL) => {
      const url = String(input);
      if (url.includes("/executables/artifact-1")) {
        return response(executableDetail({
          rootActivityType: "Elsa.WriteLine",
          rootActivity: executableWireNode({
            executableNodeId: "exec-root",
            authoredActivityId: "root",
            activityType: "Elsa.WriteLine",
            structureKind: null,
            childSlots: []
          })
        }));
      }
      if (url.includes("/activities")) {
        return response({ activities: [
          activity({
            activityVersionId: "write-line-v1",
            activityTypeKey: "Elsa.WriteLine",
            displayName: "Write Line"
          })
        ] });
      }
      if (url.includes("/definitions/definition-1")) {
        return response({ definition: definition({ name: "Invoice settlement" }), draft: null, versions: [] });
      }
      return response(null, 404);
    }));
    const { container, unmount } = await renderRegisteredRoute("/workflows/executables/artifact-1");

    await waitForText(container, "Invoice settlement");
    const inspector = container.querySelector(".wf-instance-inspector")!;
    expect(container.querySelectorAll(".wf-executable-toolbar h2")).toHaveLength(1);
    expect(container.querySelector(".wf-executable-toolbar h2")?.textContent).toBe("Invoice settlement · 2.0.0");
    expect(inspector.querySelector(".wf-executable-identity h3")).toBeNull();
    expect(inspector.textContent).not.toContain("Executable Artifact");
    expect(inspector.textContent).not.toContain("Elsa.WriteLine");
    expect(inspector.querySelector(".wf-identity-cell")?.textContent).toContain("Write Line");

    const copyableValues = [...inspector.querySelectorAll(".studio-copyable-identifier")];
    expect(copyableValues.map(row => row.getAttribute("data-label-placement"))).toEqual(["external", "external", "external", "external"]);
    expect(copyableValues.map(row => row.querySelector(".studio-copyable-identifier__value")?.getAttribute("title"))).toEqual([
      "artifact-1", "sha256:abc", "definition-1", "version-2"
    ]);
    expect(copyableValues.map(row => row.querySelector("button")?.getAttribute("aria-label"))).toEqual([
      "Copy Executable ID", "Copy Executable hash", "Copy Definition ID", "Copy Definition version ID"
    ]);
    expect(copyableValues.every(row => row.querySelector(".studio-copyable-identifier__label") === null)).toBe(true);
    expect([...inspector.querySelectorAll(".wf-instance-meta dt")].map(dt => dt.textContent)).toEqual(expect.arrayContaining([
      "Executable ID", "Executable hash", "Definition ID", "Definition version ID"
    ]));

    await click(buttonByText(container, "References (2)"));
    const items = [...container.querySelectorAll(".wf-reference-list .wf-reference-item")];
    expect(items).toHaveLength(2);
    expect(items[0]?.querySelector(".wf-reference-origin")?.textContent).toBe("Invoice settlement");
    expect([...items[0]?.querySelectorAll(".wf-reference-collection-label") ?? []].map(label => label.textContent)).toEqual(["Version", "Scope", "Published"]);
    expect(items[0]?.querySelector("dl")).toBeNull();
    expect(items[0]?.querySelector(".wf-reference-scope-published")?.textContent).toBe("Published");
    expect(items[0]?.textContent).toContain("2.0.0");
    expect(items[0]?.textContent).toContain("Shown");
    expect(buttonByLabel(container, "Show Invoice settlement version 2.0.0")).toBeTruthy();

    await unmount();
  });

  it("falls back to Executable when the source definition is missing or unnamed", async () => {
    vi.stubGlobal("ResizeObserver", class {
      observe() {}
      unobserve() {}
      disconnect() {}
    });
    for (const definitionResponse of [
      { status: 404, body: null },
      { status: 200, body: { definition: definition({ name: "   " }), draft: null, versions: [] } }
    ]) {
      vi.stubGlobal("fetch", vi.fn(async (input: RequestInfo | URL) => {
        const url = String(input);
        if (url.includes("/executables/artifact-1")) return response(executableDetail());
        if (url.includes("/activities")) return response({ activities: [] });
        if (url.includes("/definitions/definition-1")) return response(definitionResponse.body, definitionResponse.status);
        return response(null, 404);
      }));
      const { container, unmount } = await renderRegisteredRoute("/workflows/executables/artifact-1");
      await waitForText(container, "Executable hash");
      await vi.waitFor(() => expect(container.querySelector(".wf-executable-toolbar h2")?.textContent).toBe("Executable artifact-1"));
      await unmount();
    }
  });

  it.each([false, true])("collects workflow inputs from the Executable Inspector (unknown outcome: %s)", async (outcomeUnknown) => {
    vi.stubGlobal("ResizeObserver", class {
      observe() {}
      unobserve() {}
      disconnect() {}
    });
    const fetchMock = vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      if (url.endsWith("/expressions/variable-types")) return response({ items: [{ alias: "String" }] });
      if (init?.method === "POST" && url.endsWith("/executables/artifact-1/execute")) {
        return outcomeUnknown
          ? response({ persistenceOutcome: "Unknown", reason: "InlineStartOutcomeUnknown" }, 504)
          : response({ workflowExecutionId: "wfexec-inspector-1" });
      }
      if (url.includes("/design/workflows/versions/version-2")) {
        const version = workflowDefinitionVersionDetails({ id: "version-2", version: "2.0.0" });
        return response({ ...version, state: { ...version.state, inputs: [workflowInput()] } });
      }
      if (url.includes("/executables/artifact-1")) return response(executableDetail({
        chosenReference: { sourceReferenceId: "ref-test", selection: "requested", layout: [] },
        references: [
          executableReference(),
          executableReference({
            sourceReferenceId: "ref-test",
            scope: "TestRun",
            definitionVersionId: "draft:snapshot-1",
            artifactVersion: "draft",
            publishedAt: null
          })
        ]
      }));
      if (url.includes("/activities")) return response({ activities: [] });
      if (url.includes("/definitions/definition-1")) return response({ definition: definition(), draft: null, versions: [] });
      return response(null, 404);
    });
    vi.stubGlobal("fetch", fetchMock);
    const { container, unmount } = await renderRegisteredRoute("/workflows/executables/artifact-1");

    await click(await waitForButtonByText(container, "Run"));
    await waitForText(document.body, "Provide the workflow inputs for this run.");
    await fill(inputByLabel(document.body, "Greeting"), "Hello from inspector");
    await click(buttonByText(document.body, "Run workflow"));
    if (outcomeUnknown) {
      await waitForText(container, "Run outcome unavailable. The workflow may still run. Check Runs before starting it again.");
      expect(container.querySelector(".studio-alert[role='status']")?.getAttribute("data-tone")).toBe("info");
      expect(container.textContent).not.toContain("The executable could not be run");
    } else {
      await vi.waitFor(() => expect(container.querySelector('.studio-alert a[href$="/workflows/instances/wfexec-inspector-1"]')).not.toBeNull());
    }

    const executeCall = fetchMock.mock.calls.find(([url, init]) => String(url).endsWith("/executables/artifact-1/execute") && init?.method === "POST");
    expect(JSON.parse(String(executeCall?.[1]?.body))).toEqual({
      inputs: { Greeting: "Hello from inspector" },
      sourceReferenceId: "ref-1"
    });
    expect(fetchMock.mock.calls.map(([url]) => String(url))).toContain(
      "https://server.example/design/workflows/versions/version-2"
    );
    expect(fetchMock.mock.calls.map(([url]) => String(url))).not.toContain(
      "https://server.example/design/workflows/versions/draft%3Asnapshot-1"
    );

    await unmount();
  });

  it("disables inspector execution when no live Published reference exists", async () => {
    vi.stubGlobal("fetch", vi.fn(async (input: RequestInfo | URL) => {
      const url = String(input);
      if (url.includes("/executables/artifact-1")) return response(executableDetail({
        chosenReference: { sourceReferenceId: "ref-test", selection: "requested", layout: [] },
        references: [
          executableReference({ sourceReferenceId: "ref-retired", deletedAt: "2026-06-19T01:00:00Z" }),
          executableReference({ sourceReferenceId: "ref-test", scope: "TestRun", publishedAt: null })
        ]
      }));
      if (url.includes("/activities")) return response({ activities: [] });
      if (url.includes("/definitions/definition-1")) return response({ definition: definition(), draft: null, versions: [] });
      return response(null, 404);
    }));
    const { container, unmount } = await renderRegisteredRoute("/workflows/executables/artifact-1?ref=ref-test");

    const run = await waitForButtonByText(container, "Run");
    expect(run.disabled).toBe(true);
    expect(run.title).toContain("No live published reference");

    await unmount();
  });

  it("never dispatches a published run when its selected source version inputs cannot be loaded", async () => {
    vi.stubGlobal("ResizeObserver", class {
      observe() {}
      unobserve() {}
      disconnect() {}
    });
    const scenarios = [
      { surface: "list", route: "/workflows/executables", artifactId: "artifact-1", versionId: "version-1" },
      { surface: "artifacts", route: "/workflows/definitions?definition=definition-1", artifactId: "artifact-current", versionId: "version-1" },
      { surface: "inspector", route: "/workflows/executables/artifact-1", artifactId: "artifact-1", versionId: "version-2" }
    ] as const;

    for (const scenario of scenarios) {
      const fetchMock = vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
        const url = String(input);
        if (url.includes(`/design/workflows/versions/${scenario.versionId}`)) {
          return response({ error: "Workflow input definitions unavailable." }, 503);
        }
        if (scenario.surface === "inspector" && url.includes("/runtime/workflows/executables/artifact-1")) {
          return response(executableDetail());
        }
        const slotResponse = publicationSlotResponse(url, [publishedSlot("artifact-current")]);
        if (slotResponse) return slotResponse;
        if (url.includes("/runtime/workflows/executables")) {
          return response([executable({
            artifactId: scenario.artifactId,
            references: [executableReference({
              artifactId: scenario.artifactId,
              definitionVersionId: scenario.versionId
            })]
          })]);
        }
        if (url.includes("/activities")) return response({ activities: [] });
        if (url.includes("/definitions/definition-1")) {
          return response({ definition: definition(), draft: workflowDraft(), versions: [] });
        }
        if (init?.method === "POST") return response({ workflowExecutionId: "must-not-dispatch" });
        return response({ items: [definition()] });
      });
      vi.stubGlobal("fetch", fetchMock);
      const { container, unmount } = await renderRegisteredRoute(scenario.route);

      try {
        if (scenario.surface === "artifacts") {
          await waitForText(container, "Review & publish");
          await click(buttonByText(container, "Artifacts"));
        }
        if (scenario.surface === "list") {
          await waitForExecutableRow(container);
          await click(await openExecutableAction(container, "Run"));
        } else {
          await waitForText(container, scenario.surface === "inspector" ? "Hello World · 2.0.0" : scenario.artifactId);
          await click(scenario.surface === "artifacts"
            ? await waitForButtonByLabel(container, `Run executable ${scenario.artifactId}`)
            : await waitForButtonByText(container, "Run"));
        }
        await waitForText(container, "Workflow input definitions unavailable.");

        expect(fetchMock.mock.calls.map(([url]) => String(url))).toContain(
          `https://server.example/design/workflows/versions/${scenario.versionId}`
        );
        expect(fetchMock.mock.calls.some(([url, init]) =>
          init?.method === "POST" && String(url).endsWith(`/executables/${scenario.artifactId}/execute`)
        )).toBe(false);
      } finally {
        await unmount();
      }
    }
  });

  it("captions source drift when the inspected reference is behind the definition's latest version", async () => {
    vi.stubGlobal("ResizeObserver", class {
      observe() {}
      unobserve() {}
      disconnect() {}
    });
    vi.stubGlobal("fetch", vi.fn(async (input: RequestInfo | URL) => {
      const url = String(input);
      if (url.includes("/executables/artifact-1")) return response(executableDetail({
        references: [
          executableReference(),
          executableReference({
            sourceReferenceId: "stale-test-run-ref",
            definitionVersionId: "draft:draft-1-stalehash",
            publishedAt: null,
            scope: "TestRun"
          })
        ]
      }));
      if (url.includes("/activities")) return response({ activities: [] });
      if (url.includes("/definitions/definition-1")) return response({
        definition: definition({ latestVersionId: "version-9", latestVersion: "9.0.0" }),
        draft: workflowDraft(),
        versions: []
      });
      return response(null, 404);
    }));
    const { container, unmount } = await renderRegisteredRoute("/workflows/executables/artifact-1");

    await waitForText(container, "the definition's latest is 9.0.0");

    expect(container.textContent).toContain("published from version 2.0.0");
    expect((buttonByText(container, "Open source definition") as HTMLButtonElement).disabled).toBe(false);

    await unmount();
  });

  it("replaces source drift with draft equivalence when the current draft test run produced the inspected artifact", async () => {
    vi.stubGlobal("ResizeObserver", class {
      observe() {}
      unobserve() {}
      disconnect() {}
    });
    const draft = workflowDraft();
    const currentDraftVersionId = `draft:${createDraftSnapshotId(draft)}`;
    vi.stubGlobal("fetch", vi.fn(async (input: RequestInfo | URL) => {
      const url = String(input);
      if (url.includes("/executables/artifact-1")) return response(executableDetail({
        references: [
          executableReference(),
          executableReference({
            sourceReferenceId: "test-run-ref",
            definitionVersionId: currentDraftVersionId,
            publishedAt: null,
            scope: "TestRun"
          })
        ]
      }));
      if (url.includes("/activities")) return response({ activities: [] });
      if (url.includes("/definitions/definition-1")) return response({
        definition: definition({ latestVersionId: "version-9", latestVersion: "9.0.0" }),
        draft,
        versions: []
      });
      return response(null, 404);
    }));
    const { container, unmount } = await renderRegisteredRoute("/workflows/executables/artifact-1");

    await waitForText(container, "Current draft is behaviorally identical to this artifact");

    expect(container.querySelector(".wf-executable-equivalent")?.textContent)
      .toContain("Current draft is behaviorally identical to this artifact");
    expect(container.textContent).not.toContain("the definition's latest is 9.0.0");

    await unmount();
  });

  it("disables the source link with a reason when the definition is absent in this environment", async () => {
    vi.stubGlobal("ResizeObserver", class {
      observe() {}
      unobserve() {}
      disconnect() {}
    });
    vi.stubGlobal("fetch", vi.fn(async (input: RequestInfo | URL) => {
      const url = String(input);
      if (url.includes("/executables/artifact-1")) return response(executableDetail());
      if (url.includes("/activities")) return response({ activities: [] });
      return response(null, 404);
    }));
    const { container, unmount } = await renderRegisteredRoute("/workflows/executables/artifact-1");

    await waitForText(container, "This workflow definition is not available in this environment.");

    const openSource = buttonByText(container, "Open source definition") as HTMLButtonElement;
    expect(openSource.disabled).toBe(true);
    expect(openSource.title).toContain("not available in this environment");

    await unmount();
  });

  it("renders activity availability grouped by category, with what blocks them", async () => {
    stubActivityAvailabilityFetch({
      items: [
        availabilityDiagnosticEntry({ displayName: "Activity" }),
        availabilityDiagnosticEntry({
          activityDefinitionId: "send-email-v1",
          activityTypeKey: "Elsa.Activities.Email.SendEmail",
          displayName: "Send Email",
          category: "Messaging",
          state: "BlockedByHostBaseline",
          layer: "HostBaseline",
          referenceName: "Elsa.Activities.Email.SendEmail",
          reason: "Disabled by the host baseline."
        })
      ],
      activities: [runJavaScriptActivity]
    });

    const { container, unmount } = await renderRegisteredRoute("/workflows/activity-availability");

    await waitForText(container, "Runs JavaScript code inside a workflow.");
    await waitForText(container, "Disabled by the host baseline.");

    expect(container.textContent).not.toContain("Catalog activity is available.");
    expect(container.textContent).toContain("1 of 2 available");
    const groups = [...container.querySelectorAll(".activity-availability-group > header")];
    expect(groups.map(header => header.textContent)).toEqual(["Messaging (1)", "Scripting (1)"]);

    expect(availabilityCheckbox(container, "Run JavaScript").checked).toBe(true);
    expect(availabilityCheckbox(container, "Send Email").checked).toBe(false);
    expect(availabilityCheckbox(container, "Send Email").disabled).toBe(true);

    await click(availabilityCheckbox(container, "Show only unavailable"));
    expect(container.textContent).toContain("Send Email");
    expect(container.textContent).not.toContain("Run JavaScript");

    await unmount();
  });

  it("renders activity availability rows from live camel-case enum values", async () => {
    stubActivityAvailabilityFetch({
      settings: { scope: "host-default", mode: "allExcept", rules: { activityTypes: [], sets: [] } },
      items: [
        {
          ...availabilityDiagnosticEntry(),
          state: "available",
          layer: "catalog",
          referenceKind: "activityType"
        },
        {
          ...availabilityDiagnosticEntry({
            activityDefinitionId: "send-email-v1",
            activityTypeKey: "Elsa.Activities.Email.SendEmail",
            displayName: "Send Email",
            category: "Messaging",
            reason: "Disabled by the host baseline."
          }),
          state: "blockedByHostBaseline",
          layer: "hostBaseline",
          referenceKind: "activityType"
        }
      ]
    });

    const { container, unmount } = await renderRegisteredRoute("/workflows/activity-availability");

    await waitForText(container, "Run JavaScript");
    await waitForText(container, "Send Email");
    expect(availabilityCheckbox(container, "Run JavaScript").checked).toBe(true);
    expect(availabilityCheckbox(container, "Send Email").disabled).toBe(true);
    expect(availabilityCheckbox(container, "Every activity is available, except the ones you turn off").checked).toBe(true);

    await unmount();
  });

  it("keeps server details out of a failed load and loads again on request", async () => {
    const rawServerError = [
      "System.InvalidOperationException: Failed to bind the request.",
      "Authorization: Bearer secret-token",
      "Cookie: antiforgery=secret-cookie",
      "at Contoso.ActivityAvailabilityEndpoint.Invoke(HttpContext context)"
    ].join("\n");
    let diagnosticsAttempts = 0;
    vi.stubGlobal("fetch", vi.fn(async (input: RequestInfo | URL) => {
      const url = String(input);
      if (url.includes("/activities/availability/settings")) {
        return response({ scope: "host-default", mode: "AllExcept", rules: { activityTypes: [], sets: [] } });
      }
      if (url.includes("/activities/availability/diagnostics")) {
        diagnosticsAttempts += 1;
        return diagnosticsAttempts === 1
          ? response(rawServerError, 500)
          : response({ items: [], sets: [] });
      }
      if (url.includes("/design/activities/catalog")) return response({ activities: [] });
      return response(null, 404);
    }));

    const { container, unmount } = await renderRegisteredRoute("/workflows/activity-availability");

    await waitForText(container, "The activity availability could not be loaded");
    const alert = container.querySelector("[role='alert']");
    expect(alert?.textContent).not.toContain("InvalidOperationException");
    expect(alert?.textContent).not.toContain("Authorization");
    expect(alert?.textContent).not.toContain("secret-token");
    expect(alert?.textContent).not.toContain("Cookie");
    expect(alert?.textContent?.length).toBeLessThan(160);

    await click(buttonByText(container, "Try again"));
    await waitForText(container, "No activities are installed.");
    expect(container.querySelector("[role='alert']")).toBeNull();
    expect(diagnosticsAttempts).toBe(2);

    await unmount();
  });

  it("shows the details of an activity, and saves which activities and sets are turned off", async () => {
    let savedBody: { mode: number; rules: { activityTypes: string[]; sets: string[] } } | null = null;
    stubActivityAvailabilityFetch({
      items: [availabilityDiagnosticEntry()],
      sets: [{ name: "Scripting Tools", activityTypeKeys: [runJavaScriptTypeKey] }],
      activities: [runJavaScriptActivity],
      onSave: body => { savedBody = body; }
    });

    const { container, unmount } = await renderRegisteredRoute("/workflows/activity-availability");
    await waitForText(container, "Run JavaScript");

    await click(container.querySelector("button[aria-label='Details of Run JavaScript']"));
    const facts = container.querySelector(".activity-availability-row dl")?.textContent;
    expect(facts).toContain(runJavaScriptTypeKey);
    expect(facts).toContain("1.0.0");
    expect(facts).toContain("Script");

    // A set decides for its activities.
    await click(availabilityCheckbox(container, "Scripting Tools (1)"));
    expect(availabilityCheckbox(container, "Run JavaScript").checked).toBe(false);
    expect(availabilityCheckbox(container, "Run JavaScript").disabled).toBe(true);
    expect(container.textContent).toContain("Set: Scripting Tools");
    await click(buttonByText(container, "Discard"));

    // The other starting point takes its label at its word, and the saved one brings the saved choices back.
    const [everything, nothing] = container.querySelectorAll<HTMLInputElement>("input[type=radio]");
    await click(availabilityCheckbox(container, "Run JavaScript"));
    await click(nothing);
    expect(availabilityCheckbox(container, "Run JavaScript").checked).toBe(false);
    await click(everything);
    expect(availabilityCheckbox(container, "Run JavaScript").checked).toBe(true);

    expect(buttonByText(container, "Save")?.getAttribute("aria-disabled")).toBe("true");
    await click(availabilityCheckbox(container, "Run JavaScript"));
    expect(container.textContent).toContain("You have unsaved changes.");
    await click(buttonByText(container, "Save"));
    await vi.waitFor(() => expect(getNotifications().notify).toHaveBeenCalledWith(expect.objectContaining({ level: "success", title: "Activity availability saved" })));
    expect(savedBody).toEqual({ scope: "host-default", mode: 0, rules: { activityTypes: [runJavaScriptTypeKey], sets: [] } });
    await vi.waitFor(() => expect(container.textContent).not.toContain("You have unsaved changes."));

    await unmount();
  });

  it("removes a missing activity from the choices once it is saved", async () => {
    let savedBody: { rules: { activityTypes: string[]; sets: string[] } } | null = null;
    stubActivityAvailabilityFetch({
      settings: { scope: "host-default", mode: "AllExcept", rules: { activityTypes: ["Contoso.Gone"], sets: ["Old set"] } },
      items: [["ActivityType", "Contoso.Gone"], ["ActivitySet", "Old set"]].map(([referenceKind, referenceName]) => ({
        state: "UnresolvedReference", layer: "ManagementSettings", referenceKind, referenceName, reason: "Not installed."
      })),
      onSave: body => { savedBody = body; }
    });

    const { container, unmount } = await renderRegisteredRoute("/workflows/activity-availability");
    await waitForText(container, "Contoso.Gone");
    await click(container.querySelector("button[aria-label='Remove Contoso.Gone']"));
    expect(container.textContent).toContain("Will be removed when you save");
    await click(buttonByText(container, "Save"));
    await vi.waitFor(() => expect(savedBody?.rules).toEqual({ activityTypes: [], sets: ["Old set"] }));

    await unmount();
  });

  it("opens publication management for the selected published workflow from a shared executable", async () => {
    const definitionId = "workflow/opaque ?#";
    const otherDefinitionId = "workflow/shared";
    const capabilities = capabilityDocument();
    capabilities.capabilities.find(capability => capability.id === "elsa.api.publishing")!.links.push({
      rel: "publication-snapshot-preflight",
      href: "publishing/workflows/{versionId}/preflight",
      templated: true
    });
    const fetchMock = vi.fn(async (input: RequestInfo | URL) => {
      const url = String(input);
      if (url.includes("/runtime/workflows/activation-slots/")) return response({ items: [activationSlot("default")] });
      if (url.includes("/runtime/workflows/executables")) return response([executable({
        artifactId: "shared-artifact",
        definitionId: "legacy-primary-source",
        references: [
          executableReference({ sourceReferenceId: "published-first", artifactId: "shared-artifact", definitionId }),
          executableReference({ sourceReferenceId: "published-first-again", artifactId: "shared-artifact", definitionId }),
          executableReference({ sourceReferenceId: "published-second", artifactId: "shared-artifact", definitionId: otherDefinitionId }),
          executableReference({ sourceReferenceId: "test-run", artifactId: "shared-artifact", scope: "TestRun", definitionId: "test-run-source" })
        ]
      })]);
      if (url.includes(`/design/workflows/definitions/${encodeURIComponent(definitionId)}`)) {
        return response({ definition: definition({ id: definitionId, name: "Orders" }), draft: workflowDraft({ definitionId }), versions: [] });
      }
      if (url.includes("/design/workflows/definitions")) return response({ items: [
        definition({ id: definitionId, name: "Orders" }),
        definition({ id: otherDefinitionId, name: "Orders" }),
        definition({ id: "test-run-source", name: "Test run workflow" })
      ], page: 1, pageSize: 100, totalCount: 3 });
      if (url.includes("/activities")) return response({ activities: [] });
      return response({ items: [] });
    });
    vi.stubGlobal("fetch", fetchMock);
    const { container, unmount } = await renderRegisteredRoute("/workflows/executables?backend=selected", api => {
      Object.defineProperty(api, "backendSession", { value: {
        key: "selected-lifetime", profile: { id: "selected", name: "Selected", baseUrl: api.backend.baseUrl, environment: "Test", source: "configuration" },
        context: api.backend, identity: { status: "anonymous", roles: [], permissions: [] }, capabilities,
        pendingWrites: 0, disposed: false, refreshCapabilities: async () => capabilities
      } satisfies StudioBackendSession });
    }, true, capabilities);

    await waitForText(container, "legacy-primary-source, Orders and 2 more");
    await click(container.querySelector('button[aria-label^="Actions for"]'));
    const menu = document.body.querySelector<HTMLElement>('[role="menu"]')!;
    const manageChoices = Array.from(menu.querySelectorAll<HTMLElement>("[role='menuitem']"))
      .filter(item => item.textContent?.includes("Manage publication"));
    expect(manageChoices.map(item => item.textContent?.replace(/\s+/g, " ").trim())).toEqual([
      `Manage publication · Orders (${definitionId})`,
      `Manage publication · Orders (${otherDefinitionId})`
    ]);

    await click(manageChoices[0]);
    await waitForEditor(container);
    await waitForText(container, "Slot default");
    expect(window.location.pathname).toBe("/workflows/definitions");
    expect(new URLSearchParams(window.location.search).get("backend")).toBe("selected");
    expect(new URLSearchParams(window.location.search).get("definition")).toBe(definitionId);
    expect(new URLSearchParams(window.location.search).get("panel")).toBe("artifacts");
    expect(container.querySelector('[aria-label="Inspector panel tabs"] [role="tab"][aria-selected="true"]')?.textContent).toContain("Artifacts");

    await unmount();
  });

  it("dispatches executable Explain actions to Weaver", async () => {
    const fetchMock = vi.fn(async () => response([executable()]));
    const dispatchPrompt = vi.fn();
    vi.stubGlobal("fetch", fetchMock);
    const { container, unmount } = await renderRegisteredRoute("/workflows/executables", api => {
      api.weaver.promptActions.add({
        id: "weaver.workflows.explain-executable",
        label: "Explain executable",
        placement: "selection",
        contextKind: "workflow-executable",
        createPrompt: context => ({
          message: "Explain this workflow executable.",
          mode: "enqueue",
          attachments: [{ id: "executable-context", source: "workflow", label: "Executable", contentType: "workflow.executable", sensitivity: "internal", scope: "selection", sourceId: (context as { artifactId: string }).artifactId }]
        })
      });
      api.weaver.dispatchPrompt = dispatchPrompt;
    });

    await waitForExecutableRow(container);
    await click(await openExecutableAction(container, "Explain"));

    expect(dispatchPrompt).toHaveBeenCalledWith(expect.objectContaining({
      message: "Explain this workflow executable.",
      attachments: [expect.objectContaining({ contentType: "workflow.executable", sourceId: "artifact-1" })]
    }));
    expect(getNotifications().notify).toHaveBeenCalledWith({ level: "success", title: "Sent definition-1 to Weaver" });
    expect(container.textContent).not.toContain("Sent definition-1 to Weaver");

    await unmount();
  });

  it("sends the current designer draft snapshot to the transient test-run endpoint", async () => {
    vi.stubGlobal("ResizeObserver", class {
      observe() {}
      unobserve() {}
      disconnect() {}
    });
    const fetchMock = vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      if (url.includes("/capabilities")) return response(capabilityDocument());
      if (init?.method === "POST" && urlPath(url) === "/publishing/workflows/drafts/test-run-options") return response({ options: [
        {
          optionId: "http-start",
          driverId: "Elsa.HttpEndpoint",
          label: "HTTP endpoint",
          modes: [{ modeId: "http-request", label: "Send HTTP request", isDefault: true }]
        },
        {
          optionId: "custom-start",
          driverId: "Contoso.CustomStart",
          label: "Custom start",
          modes: [{ modeId: "custom-start", label: "Deliver custom data", isDefault: true }]
        }
      ] });
      if (init?.method === "POST" && urlPath(url) === "/publishing/workflows/drafts/test-runs") return response(testRunView());
      if (init?.method === "POST" && urlPath(url) === "/_elsa/publishing/workflows/drafts/test-runs") return response(null, 404);
      if (init?.method === "POST" && url.includes("/drafts/draft-1/promote")) throw new Error("Designer Run must not promote drafts.");
      if (init?.method === "POST" && url.includes("/versions/")) throw new Error("Designer Run must not publish versions.");
      if (init?.method === "POST" && url.includes("/executables/")) throw new Error("Designer Run must not call durable executable run.");
      if (url.includes("/activities")) return response({ activities: [
        activity({ activityVersionId: "flowchart-v1", activityTypeKey: "Elsa.Activities.Flowchart", category: "Composition", displayName: "Flowchart" }),
        activity({ activityVersionId: "write-line-v1", activityTypeKey: "Elsa.Activities.WriteLine", category: "Primitives", displayName: "Write Line" })
      ] });
      if (url.includes("/definitions/definition-1")) return response({
        definition: definition(),
        draft: draftWithFlowchartRoot([], [workflowInput()]),
        versions: []
      });
      return response({ items: [definition()] });
    });
    vi.stubGlobal("fetch", fetchMock);
    const { api, container, unmount } = await renderRegisteredRoute("/workflows/definitions?definition=definition-1", api => {
      api.workflowTestStimulusEditors?.add({
        id: "contoso.test-drive.custom-start",
        supports: ({ option, mode }) => option.driverId === "Contoso.CustomStart" && mode.modeId === "custom-start",
        component: ({ draft, controlProps, onChange, disabled }) => <input {...controlProps} aria-label="Custom stimulus" value={draft} disabled={disabled} onChange={event => onChange(event.currentTarget.value)} />,
        validate: () => undefined,
        serialize: ({ draft }) => JSON.parse(draft || "{}")
      });
    });

    await waitForText(container, "Add activity");
    await click(buttonByText(container, "Add activity"));
    await click(optionByText(container, "Write Line"));
    await click(Array.from(container.querySelectorAll<HTMLButtonElement>(".wf-palette-activity"))
      .find(button => button.textContent?.includes("Write Line")) ?? null);
    await click(buttonByText(container, "Test Run"));
    await waitForText(container, "Workflow inputs");
    const startSelector = container.querySelector<HTMLSelectElement>(".wf-test-drive-panel select")!;
    await waitForText(container, "HTTP endpoint");
    await select(startSelector, "trigger:http-start");
    await vi.waitFor(() => expect(container.querySelector("textarea[aria-label='Send HTTP request data']")).toBeTruthy());
    await select(startSelector, "trigger:custom-start");
    await vi.waitFor(() => expect(container.querySelector("input[aria-label='Custom stimulus']")).toBeTruthy());
    await select(startSelector, "direct");
    expect(fetchMock.mock.calls.some(([url, init]) => init?.method === "POST" && urlPath(String(url)) === "/publishing/workflows/drafts/test-runs")).toBe(false);
    await fill(inputByLabel(document.body, "Greeting"), "Hello from test run");
    await waitForEnabledButton(container, "Start Test Run");
    await click(buttonByText(container, "Start Test Run"));
    await waitForText(container, "test-run-1");
    expect(api.notifications!.notify).toHaveBeenCalledWith(expect.objectContaining({
      level: "success", title: "Test run started"
    }));
    expect(vi.mocked(api.notifications!.notify).mock.calls[0]?.[0].link).toBeUndefined();
    expect(container.querySelector(".wf-editor-run-status")).toBeNull();
    expect(buttonByText(container, "Open run")).not.toBeNull();

    const calls = fetchMock.mock.calls.map(([url, init]) => ({ url: String(url), method: init?.method ?? "GET", body: String(init?.body ?? "") }));
    const testRunCall = calls.find(call => call.method === "POST" && urlPath(call.url) === "/publishing/workflows/drafts/test-runs");
    expect(testRunCall).toBeTruthy();
    const requestBody = JSON.parse(testRunCall?.body ?? "{}");
    expect(requestBody.definitionId).toBe("definition-1");
    expect(requestBody.snapshotId).toMatch(/^draft-1-[0-9a-f]{64}$/);
    expect(requestBody.inputs).toEqual({ Greeting: "Hello from test run" });
    expect(requestBody.state.rootActivity).toMatchObject({
      nodeId: "root",
      activityVersionId: "flowchart-v1",
      structure: {
        kind: "elsa.flowchart.structure",
        payload: {
          activities: [
            expect.objectContaining({ activityVersionId: "write-line-v1" }),
            expect.objectContaining({ activityVersionId: "write-line-v1" })
          ]
        }
      }
    });
    expect(requestBody.state.rootActivity.structure.payload.startNodeId)
      .toBe(requestBody.state.rootActivity.structure.payload.activities[0].nodeId);
    expect(calls.some(call => call.method === "POST" && urlPath(call.url) === "/_elsa/publishing/workflows/drafts/test-runs")).toBe(false);
    expect(calls.some(call => call.url.includes("/drafts/draft-1/promote") && call.method === "POST")).toBe(false);
    expect(calls.some(call => call.url.includes("/versions/") && call.method === "POST")).toBe(false);
    expect(calls.some(call => call.url.includes("/executables/") && call.method === "POST")).toBe(false);
    expect(container.querySelector(".wf-test-run-capsule")).toBeNull();
    expect(container.querySelector(".wf-test-run-popover")).toBeNull();
    expect(container.querySelector("[aria-label='Inspector panel tabs'] [role='tab'][aria-selected='true']")?.textContent).toContain("Runtime");
    await waitForText(container, "test-run-1");
    expect(container.textContent).toContain("Runtime");
    expect(container.textContent).toContain("Temporary test · your draft is unchanged");
    expect(container.textContent).toContain("artifact-transient-1");
    expect(container.textContent).toContain("wfexec-1");
    expect(container.textContent).toContain("1 activity");
    expect(container.textContent).toContain("0 incidents");

    await unmount();
  });

  it("requires explicit confirmation before retrying a Test Run with unavailable expression validation", async () => {
    vi.stubGlobal("ResizeObserver", class {
      observe() {}
      unobserve() {}
      disconnect() {}
    });
    let testRunAttempts = 0;
    const fetchMock = vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      if (init?.method === "POST" && urlPath(url) === "/publishing/workflows/drafts/test-runs") {
        testRunAttempts++;
        return response(testRunAttempts === 1
          ? testRunView({
              status: "Rejected",
              reason: "Expression validation is unavailable. Set acknowledgeUnavailableExpressionValidation to proceed with this test run."
            })
          : testRunView());
      }
      if (url.includes("/activities")) return response({ activities: [
        activity({ activityVersionId: "flowchart-v1", activityTypeKey: "Elsa.Activities.Flowchart", category: "Composition", displayName: "Flowchart" })
      ] });
      if (url.includes("/definitions/definition-1")) return response({
        definition: definition(),
        draft: draftWithFlowchartRoot([], []),
        versions: []
      });
      return response({ items: [definition()] });
    });
    vi.stubGlobal("fetch", fetchMock);
    const { container, unmount } = await renderRegisteredRoute("/workflows/definitions?definition=definition-1");

    await waitForText(container, "Test Run");
    await click(buttonByText(container, "Test Run"));
    await waitForEnabledButton(container, "Start Test Run");
    await click(buttonByText(container, "Start Test Run"));
    await waitForText(document.body, "Expression validation is unavailable");
    expect(testRunAttempts).toBe(1);
    await click(buttonByText(document.body, "Proceed with Test Run"));
    await waitForText(container, "test-run-1");

    const requests = fetchMock.mock.calls
      .filter(([url, init]) => init?.method === "POST" && urlPath(String(url)) === "/publishing/workflows/drafts/test-runs")
      .map(([, init]) => JSON.parse(String(init?.body)));
    expect(requests).toHaveLength(2);
    expect(requests[0].acknowledgeUnavailableExpressionValidation).toBe(false);
    expect(requests[1].acknowledgeUnavailableExpressionValidation).toBe(true);
    await unmount();
  });

  it("hides stale designer test-run metadata after the draft changes", async () => {
    vi.stubGlobal("ResizeObserver", class {
      observe() {}
      unobserve() {}
      disconnect() {}
    });
    const fetchMock = vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      if (init?.method === "POST" && urlPath(url) === "/publishing/workflows/drafts/test-runs") return response(testRunView());
      if (init?.method === "POST" && urlPath(url) === "/_elsa/publishing/workflows/drafts/test-runs") return response(null, 404);
      if (url.includes("/design/activities/catalog")) return response({ activities: [catalogActivity(writeLineDescriptor())] });
      if (url.includes("/expressions/descriptors")) return response({ items: [
        { type: "Literal", displayName: "Literal", editingMode: "literal" },
        { type: "JavaScript", displayName: "JavaScript", editingMode: "text" }
      ] });
      if (url.includes("/activities")) return response({ activities: [
        activity({
          activityVersionId: "write-line-v1",
          activityTypeKey: "Elsa.WriteLine",
          category: "Primitives",
          displayName: "Write Line"
        })
      ] });
      if (url.includes("/definitions/definition-1")) return response({
        definition: definition(),
        draft: workflowDraft({
          state: {
            variables: [],
            rootActivity: {
              nodeId: "write-line-root",
              activityVersionId: "write-line-v1",
              inputs: [],
              outputs: [],
              structure: null
            },
            inputs: [],
            outputs: []
          }
        }),
        versions: []
      });
      return response({ items: [definition()] });
    });
    vi.stubGlobal("fetch", fetchMock);
    const { container, unmount } = await renderRegisteredRoute("/workflows/definitions?definition=definition-1");

    await waitForText(container, "Test Run");
    await click(buttonByText(container, "Test Run"));
    await waitForEnabledButton(container, "Start Test Run");
    await click(buttonByText(container, "Start Test Run"));
    await waitForText(container, "test-run-1");
    expect(container.querySelector("[aria-label='Inspector panel tabs'] [role='tab'][aria-selected='true']")?.textContent).toContain("Runtime");
    await waitForText(container, "test-run-1");
    expect(container.textContent).toContain("artifact-transient-1");
    expect(container.textContent).toContain("wfexec-1");

    await click(buttonByText(container, "Inspector"));
    await click(container.querySelector(".wf-canvas .react-flow__node"));
    const configurationTab = container.querySelector("[aria-label='Activity view'] [data-tab-id='configuration']");
    const runDataTab = container.querySelector("[aria-label='Activity view'] [data-tab-id='run-data']");
    expect(configurationTab).toBeTruthy();
    expect(runDataTab).toBeTruthy();
    expect(container.querySelector("[aria-label='Activity view'] [aria-selected='true']")?.textContent).toBe("Configuration");
    await click(runDataTab);
    expect(container.querySelector("[aria-label='Activity view'] [aria-selected='true']")?.textContent).toBe("Run data");
    await click(configurationTab);
    await waitForText(container, "Text");
    await fill(container.querySelector<HTMLInputElement>(".wf-property-row input[type='text']"), "Stale capsule clearing");

    await click(buttonByText(container, "Runtime"));
    await waitForText(container, "This result belongs to an earlier draft snapshot.");
    expect(container.textContent).toContain("test-run-1");
    expect(container.textContent).toContain("artifact-transient-1");
    expect(container.textContent).toContain("wfexec-1");

    await unmount();
  });

  it("shows compile rejection reasons for designer test runs", async () => {
    vi.stubGlobal("ResizeObserver", class {
      observe() {}
      unobserve() {}
      disconnect() {}
    });
    const fetchMock = vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      if (init?.method === "POST" && urlPath(url) === "/publishing/workflows/drafts/test-runs") return response(testRunView({
        artifactId: null,
        workflowExecutionId: null,
        status: "Rejected",
        commandDispatchStatus: null,
        reason: "Workflow version has no root activity to publish.",
        expiresAt: null
      }), 400);
      if (init?.method === "POST" && urlPath(url) === "/_elsa/publishing/workflows/drafts/test-runs") return response(null, 404);
      if (init?.method === "POST" && url.includes("/drafts/draft-1/promote")) throw new Error("Designer Run must not promote drafts.");
      if (url.includes("/activities")) return response({ activities: [
        activity({ activityVersionId: "flowchart-v1", activityTypeKey: "Elsa.Activities.Flowchart", category: "Composition", displayName: "Flowchart" })
      ] });
      if (url.includes("/definitions/definition-1")) return response({
        definition: definition(),
        draft: draftWithFlowchartRoot(),
        versions: []
      });
      return response({ items: [definition()] });
    });
    vi.stubGlobal("fetch", fetchMock);
    const { container, unmount } = await renderRegisteredRoute("/workflows/definitions?definition=definition-1");

    await waitForText(container, "Test Run");
    await click(buttonByText(container, "Test Run"));
    await waitForEnabledButton(container, "Start Test Run");
    await click(buttonByText(container, "Start Test Run"));
    await waitForText(container, "The server rejected this test run.");
    expect(container.querySelector("[aria-label='Inspector panel tabs'] [role='tab'][aria-selected='true']")?.textContent).toContain("Runtime");
    await waitForText(container, "Workflow version has no root activity to publish.");

    expect(container.textContent).toContain("The server rejected this test run.");
    expect(container.textContent).toContain("Temporary test · your draft is unchanged");
    expect(fetchMock.mock.calls.some(([url, init]) => init?.method === "POST" && String(url).includes("/drafts/draft-1/promote"))).toBe(false);

    await unmount();
  });

  it("filters workflow executables by definition query parameter", async () => {
    vi.stubGlobal("fetch", vi.fn(async () => response([
      executable({ definitionId: "definition-1", artifactVersion: "1.0.0-visible" }),
      executable({ artifactId: "artifact-2", definitionId: "definition-2", definitionVersionId: "version-2", sourceId: "definition-2", artifactVersion: "1.0.0-hidden" })
    ])));
    const { container, unmount } = await renderRegisteredRoute("/workflows/executables?definition=definition-1");

    await waitForText(container, "1.0.0-visible");
    const filterInput = inputByLabel(container, "Search executables");
    expect(filterInput?.value).toBe("definition-1");
    expect(container.textContent).not.toContain("1.0.0-hidden");

    await fill(filterInput, "version-2");
    await waitForText(container, "1.0.0-hidden");
    expect(window.location.search).toBe("?definition=version-2");
    expect(container.textContent).not.toContain("1.0.0-visible");

    await fill(inputByLabel(container, "Search executables"), "");
    await waitForText(container, "1.0.0-visible");
    expect(window.location.search).toBe("");

    await unmount();
  });

  it("opens a run from the Runs route", async () => {
    const capabilities = capabilityDocument();
    capabilities.capabilities.find(item => item.id === "elsa.api.runtime")!.links.push({ rel: "workflow-instances-page", href: "runtime/workflows/instances/page" });
    vi.stubGlobal("fetch", vi.fn(async (input: RequestInfo | URL) => {
      const url = String(input);
      if (url.startsWith("https://server.example/runtime/workflows/instances/page?runKind=PublishedRun")) return response({ items: [workflowInstance()] });
      return response(null, 404);
    }));
    // Home links to Published Runs, though the page has no such filter of its own.
    const { container, unmount } = await renderRegisteredRoute("/workflows/instances?runKind=PublishedRun", undefined, false, capabilities);
    await waitForText(container, "wfexec-1");
    expect([...container.querySelectorAll("select")].find(select => select.labels![0]?.textContent === "Kind")?.value).toBe("PublishedRun");
    await click(container.querySelector("tbody tr")!);
    expect(window.location.pathname).toBe("/workflows/instances/wfexec-1");
    await unmount();
  });

  it("discloses the exact Run it shows to Weaver and explains it with the context left to the page (spec 1193 FR-029)", async () => {
    vi.stubGlobal("ResizeObserver", class {
      observe() {}
      unobserve() {}
      disconnect() {}
    });
    vi.stubGlobal("fetch", vi.fn(async (input: RequestInfo | URL) => {
      const url = String(input);
      if (url.startsWith("https://server.example/runtime/workflows/instances/wfexec-1"))
        return response(workflowInstanceDetails({ instance: workflowInstance({ status: "Faulted", sourceReferenceId: "reference-pinned" }) }));
      if (url.startsWith("https://server.example/runtime/workflows/executables/artifact-1")) return response(executableDetail());
      if (url.startsWith("https://server.example/design/activities/catalog")) return response({ activities: [] });
      if (url.startsWith("https://server.example/design/workflows/definitions")) return response({ items: [] });
      return response(null, 404);
    }));
    const dispatchPrompt = vi.fn();
    const { api, container, unmount } = await renderRegisteredRoute("/workflows/instances/wfexec-1", configured => {
      configured.weaver.promptActions.add({ id: "weaver.workflows.explain-instance", label: "Explain run", placement: "selection", contextKind: "workflow-instance",
        createPrompt: context => ({ message: "Explain", mode: "enqueue", attachments: [], context } as never) });
      configured.weaver.dispatchPrompt = dispatchPrompt;
    });
    const runContext = async () => {
      const provider = api.weaver.contextProviders.list().find(item => item.id === "workflows.run-inspector")!;
      const result = await provider.collect({ surface: { route: "/workflows" }, mode: "explain" } as never);
      return Array.isArray(result) ? result : result.attachments;
    };
    await vi.waitFor(async () => expect(await runContext()).toHaveLength(1));
    const [attachment] = await runContext();
    // One exact Workflow Instance, never "the latest run"; with nothing selected its revision is the instance identity.
    expect(attachment).toMatchObject({ id: "workflows.run:wfexec-1", contentType: "workflows.run", client: { clientId: api.weaver.clientId },
      target: { moduleId: "Elsa.Studio.Workflows", resourceType: "workflow-run", resourceId: "wfexec-1", revision: "wfexec-1" },
      content: { workflowExecutionId: "wfexec-1", activityExecutionId: null } });
    await click(container.querySelector('button[aria-label="More run actions"]'));
    const explain = [...document.querySelectorAll('[role="menuitem"]')].find(item => item.textContent?.includes("Explain"))!;
    await click(explain);
    expect(dispatchPrompt).toHaveBeenCalledWith(expect.objectContaining({
      context: { workflowExecutionId: "wfexec-1", activityExecutionId: null, status: "Faulted", attached: true }
    }));
    await unmount();
    expect(await runContext()).toEqual([]);
  });

  it.each([
    ["a running run", "Running", true, true, true],
    ["a suspended run", "Suspended", true, true, true],
    ["a running run whose caller cannot manage it", "Running", false, true, false],
    ["an older host without the evaluated hint", "Running", undefined, true, true],
    ["a completed run", "Completed", true, true, false],
    ["a host without the Cancel route", "Running", true, false, false]
  ])("checks Cancel availability in the run header for %s (#6730)", async (_case, status, canManage, advertised, offered) => {
    vi.stubGlobal("ResizeObserver", class {
      observe() {}
      unobserve() {}
      disconnect() {}
    });
    vi.stubGlobal("fetch", vi.fn(async (input: RequestInfo | URL) => {
      const url = String(input);
      if (url.startsWith("https://server.example/runtime/workflows/instances/wfexec-1"))
        return response(workflowInstanceDetails({ instance: workflowInstance({ status, completedAt: null, canManage }),
          permissions: { canManage: canManage ?? false, canInspectValues: false } }));
      if (url.startsWith("https://server.example/runtime/workflows/executables/artifact-1")) return response(executableDetail());
      if (url.startsWith("https://server.example/design/activities/catalog")) return response({ activities: [] });
      if (url.startsWith("https://server.example/design/workflows/definitions")) return response({ items: [] });
      return response(null, 404);
    }));
    const { container, unmount } = await renderRegisteredRoute("/workflows/instances/wfexec-1", undefined, false,
      advertised ? withRunCancellation(capabilityDocument()) : capabilityDocument());
    await waitForRunWorkbench(container);
    await vi.waitFor(() => expect(container.querySelector(".wf-detail-header__identity")?.textContent).toContain(status));
    await flushPromises();

    const more = container.querySelector('button[aria-label="More run actions"]');
    if (!offered) {
      expect(more).toBeNull();
    } else {
      await click(more);
      expect([...document.querySelectorAll('[role="menuitem"]')].map(item => item.textContent)).toEqual(["Cancel run"]);
    }
    await unmount();
  });

  it.each([
    { canManage: false, canRetry: true, mode: "denied" },
    { canManage: true, canRetry: true, mode: "Retry" },
    { canManage: true, canRetry: true, mode: "Resume" },
    { canManage: true, canRetry: false, mode: "Resume" },
    { canManage: true, canRetry: undefined, mode: "Resume" }
  ])("Park recovery requires management and preserves operator intent ($mode, allowed $canRetry)", async ({ canManage, canRetry, mode }) => {
    vi.stubGlobal("ResizeObserver", class {
      observe() {}
      unobserve() {}
      disconnect() {}
    });
    const commands: unknown[] = [];
    const fetchMock = vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      if (url.endsWith("/wfexec-1/recovery")) {
        if (init?.method === "POST") {
          commands.push(JSON.parse(String(init.body)));
          return response(null, 202);
        }
        return response(commands.length > 0 ? { status: "NotParked" }
          : { status: "Available", parkedAt: "2026-07-01T00:00:00Z", token: "fixture", canRetry });
      }
      if (url.startsWith("https://server.example/runtime/workflows/instances/wfexec-1"))
        return response(workflowInstanceDetails({ instance: workflowInstance({ status: "Faulted", canManage }), permissions: { canManage, canInspectValues: false } }));
      if (url.startsWith("https://server.example/runtime/workflows/executables/artifact-1")) return response(executableDetail());
      if (url.startsWith("https://server.example/design/activities/catalog")) return response({ activities: [] });
      if (url.startsWith("https://server.example/design/workflows/definitions")) return response({ items: [] });
      return response(null, 404);
    });
    vi.stubGlobal("fetch", fetchMock);
    const capabilities = capabilityDocument();
    capabilities.capabilities.find(item => item.id === "elsa.api.runtime")!.links.push({
      rel: "workflow-instance-recovery", href: "runtime/workflows/instances/{workflowExecutionId}/recovery", templated: true
    });
    const { container, unmount } = await renderRegisteredRoute("/workflows/instances/wfexec-1", undefined, false, capabilities);
    await waitForRunWorkbench(container);
    const button = (label: string) => [...container.querySelectorAll("button")].find(item => item.textContent === label);
    if (canManage) {
      await vi.waitFor(() => expect(button("Resume without retry")).toBeDefined());
      const advanced = button("Resume without retry")!.closest("details")!;
      expect(advanced.open).toBe(false);
      expect(advanced.textContent).toContain("waiting indefinitely");
      expect(!!button("Retry failed delivery")).toBe(canRetry === true);
      if (canRetry) expect(button("Retry failed delivery")?.dataset.variant).toBe("primary");
      if (mode === "Resume") advanced.open = true;
      const selected = button(mode === "Resume" ? "Resume without retry" : "Retry failed delivery")!;
      selected.focus();
      selected.click();
      selected.click();
      await vi.waitFor(() => expect(container.textContent).toContain("This run is no longer parked."));
      expect(commands).toEqual([mode === "Retry" ? { mode, retryToken: "fixture" } : { mode, token: "fixture" }]);
      expect(button("Retry failed delivery")).toBeUndefined();
      expect(button("Resume without retry")).toBeUndefined();
    } else {
      await flushPromises();
      expect(button("Retry failed delivery")).toBeUndefined();
      expect(button("Resume without retry")).toBeUndefined();
      expect(fetchMock.mock.calls.some(([url]) => String(url).endsWith("/wfexec-1/recovery"))).toBe(false);
    }
    await unmount();
  });

  describe("retrying failed activities of a running run", () => {
    const text = (container: HTMLElement) => container.querySelector(".wf-park-recovery [role='status']")?.textContent ?? null;
    const retryButton = (container: HTMLElement) => container.querySelector<HTMLButtonElement>(".wf-park-recovery button");

    async function openRun(recovery: (method: string, body?: Record<string, string>) => unknown, canManage = true, isCompleted = () => false) {
      vi.stubGlobal("ResizeObserver", class {
        observe() {}
        unobserve() {}
        disconnect() {}
      });
      vi.stubGlobal("fetch", vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
        const url = String(input);
        if (url.endsWith("/wfexec-1/recovery")) return recovery(init?.method ?? "GET", init?.body ? JSON.parse(String(init.body)) : undefined);
        if (url.startsWith("https://server.example/runtime/workflows/instances/wfexec-1"))
          return response(workflowInstanceDetails({ instance: workflowInstance({ status: isCompleted() ? "Completed" : "Running", needsAttention: !isCompleted(), completedAt: null, canManage }), permissions: { canManage, canInspectValues: false } }));
        if (url.startsWith("https://server.example/runtime/workflows/executables/artifact-1")) return response(executableDetail());
        if (url.startsWith("https://server.example/design/activities/catalog")) return response({ activities: [] });
        if (url.startsWith("https://server.example/design/workflows/definitions")) return response({ items: [] });
        return response(null, 404);
      }));
      const capabilities = capabilityDocument();
      capabilities.capabilities.find(item => item.id === "elsa.api.runtime")!.links.push({
        rel: "workflow-instance-recovery", href: "runtime/workflows/instances/{workflowExecutionId}/recovery", templated: true
      });
      const rendered = await renderRegisteredRoute("/workflows/instances/wfexec-1", undefined, false, capabilities);
      await waitForRunWorkbench(rendered.container);
      return rendered;
    }

    it("retries all of them, and says so when one fails again", async () => {
      const waiting = ["first", "second"];
      const commands: Record<string, string>[] = [];
      const { container, unmount } = await openRun((method, body) => {
        if (method === "GET") return response({ status: "NotParked", activityRetries: waiting.map(token => ({ activityExecutionId: `activity-${token}`, token })) });
        commands.push(body!);
        waiting.splice(waiting.indexOf(body!.token), 1, ...(body!.token === "second" ? ["third"] : []));
        return response(null, 202);
      });
      await vi.waitFor(() => expect(text(container)).toBe("2 failed activities wait for a retry. Fix the cause first."));
      retryButton(container)!.focus();
      retryButton(container)!.click();
      retryButton(container)!.click();
      await vi.waitFor(() => expect(text(container)).toBe("After the retry, 1 failed activity waits for a retry. Check the cause before you try again."));
      expect(commands.map(command => command.token)).toEqual(["first", "second"]);
      expect(commands.every(command => command.reason && command.operationId)).toBe(true);
      expect(commands[0].operationId).not.toBe(commands[1].operationId);
      expect(document.activeElement?.getAttribute("role")).toBe("status");
      await unmount();
    });

    it("says that the retry worked once the run is completed, and keeps the focus there", async () => {
      let retried = false;
      const { container, unmount } = await openRun(method => {
        if (method === "GET") return response({ status: "NotParked", activityRetries: [{ activityExecutionId: "activity-1", token: "first" }] });
        retried = true;
        return response(null, 202);
      }, true, () => retried);
      await vi.waitFor(() => expect(retryButton(container)).not.toBeNull());
      retryButton(container)!.focus();
      retryButton(container)!.click();
      await vi.waitFor(() => expect(text(container)).toBe("The retry worked. The run is completed."));
      expect(document.activeElement?.textContent).toBe("The retry worked. The run is completed.");
      await unmount();
    });

    it("shows why a retry was refused and offers what still waits", async () => {
      let token = "stale";
      const { container, unmount } = await openRun(method => {
        if (method === "GET") return response({ status: "NotParked", activityRetries: [{ activityExecutionId: "activity-1", token }] });
        token = "current";
        return response({ status: "StaleActivityRetrySelection" }, 409);
      });
      await vi.waitFor(() => expect(retryButton(container)).not.toBeNull());
      retryButton(container)!.click();
      await vi.waitFor(() => expect(text(container)).toBe("A failed activity was already retried or stopped waiting. Check the run's current state."));
      await vi.waitFor(() => expect(retryButton(container)?.textContent).toBe("Retry"));
      await unmount();
    });

    it("retries the others when somebody else already retried one", async () => {
      let waiting = ["first", "second", "third"];
      const { container, unmount } = await openRun((method, body) => {
        if (method === "GET") return response({ status: "NotParked", activityRetries: waiting.map(token => ({ activityExecutionId: `activity-${token}`, token })) });
        waiting = waiting.filter(token => token !== body!.token);
        return body!.token === "first" ? response({ status: "StaleActivityRetrySelection" }, 409) : response(null, 202);
      });
      await vi.waitFor(() => expect(retryButton(container)?.textContent).toBe("Retry all 3"));
      retryButton(container)!.click();
      await vi.waitFor(() => expect(text(container)).toMatch(/^2 of 3 retries started\. A failed activity was already retried/));
      expect(waiting).toEqual([]);
      await unmount();
    });

    it("takes the button away while the connection is lost, without blaming permissions", async () => {
      const { container, unmount } = await openRun(() => response({ status: "NotParked", activityRetries: [{ activityExecutionId: "activity-1", token: "first" }] }));
      await vi.waitFor(() => expect(retryButton(container)).not.toBeNull());
      vi.spyOn(navigator, "onLine", "get").mockReturnValue(false);
      window.dispatchEvent(new Event("offline"));
      await vi.waitFor(() => expect(retryButton(container)).toBeNull());
      expect(container.textContent).not.toContain("somebody who can manage this run");
      vi.restoreAllMocks();
      await unmount();
    });

    it("tells somebody who may not manage the run that a retry is needed, without asking the server for it", async () => {
      const recovery = vi.fn();
      const { container, unmount } = await openRun(recovery, false);
      await vi.waitFor(() => expect(text(container)).toBe("A failed activity waits for a retry by somebody who can manage this run."));
      expect(retryButton(container)).toBeNull();
      expect(recovery).not.toHaveBeenCalled();
      await unmount();
    });
  });

  it("cancels the open run from its header after confirmation and shows it Cancelled (#6212)", async () => {
    vi.stubGlobal("ResizeObserver", class {
      observe() {}
      unobserve() {}
      disconnect() {}
    });
    let status = "Running";
    const fetchMock = vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      if (url === "https://server.example/runtime/workflows/instances/wfexec-1/cancel") {
        expect(init?.method).toBe("POST");
        status = "Cancelled";
        return response({ workflowExecutionId: "wfexec-1", status: "Cancelled" });
      }
      if (url.startsWith("https://server.example/runtime/workflows/instances/wfexec-1"))
        return response(workflowInstanceDetails({ instance: workflowInstance({ status, completedAt: null }), permissions: { canManage: true, canInspectValues: false } }));
      if (url.startsWith("https://server.example/runtime/workflows/executables/artifact-1")) return response(executableDetail());
      if (url.startsWith("https://server.example/design/activities/catalog")) return response({ activities: [] });
      if (url.startsWith("https://server.example/design/workflows/definitions")) return response({ items: [] });
      return response(null, 404);
    });
    vi.stubGlobal("fetch", fetchMock);
    const { api, container, unmount } = await renderRegisteredRoute("/workflows/instances/wfexec-1", undefined, false,
      withRunCancellation(capabilityDocument()));
    await vi.waitFor(() => expect(container.querySelector('button[aria-label="More run actions"]')).not.toBeNull());

    await click(container.querySelector('button[aria-label="More run actions"]'));
    await click([...document.querySelectorAll('[role="menuitem"]')].find(item => item.textContent === "Cancel run")!);

    await vi.waitFor(() => expect([...container.querySelectorAll(".wf-detail-header [role='status']")].map(item => item.textContent))
      .toContain("Workflow run wfexec-1 was cancelled."));
    expect(api.dialogs.confirm).toHaveBeenCalledWith(expect.objectContaining({
      title: "Cancel workflow run wfexec-1?", confirmLabel: "Cancel run", cancelLabel: "Keep running", tone: "danger"
    }));
    expect(fetchMock.mock.calls.filter(([url]) => String(url).endsWith("/wfexec-1/cancel"))).toHaveLength(1);
    await vi.waitFor(() => expect(container.querySelector(".wf-detail-header__identity")?.textContent).toContain("Cancelled"));
    expect(container.querySelector('button[aria-label="More run actions"]')).toBeNull();
    // The menu went away with its focused trigger; focus stays in the header.
    await vi.waitFor(() => expect(document.activeElement?.getAttribute("aria-label")).toBe("Refresh execution"));
    // A manual refresh clears the notice.
    await click(container.querySelector('button[aria-label="Refresh execution"]'));
    await vi.waitFor(() => expect([...container.querySelectorAll(".wf-detail-header [role='status']")].map(item => item.textContent))
      .not.toContain("Workflow run wfexec-1 was cancelled."));
    await unmount();
  }, 15_000);

  it("refreshes the run after a refused cancellation and shows why (#6212)", async () => {
    vi.stubGlobal("ResizeObserver", class {
      observe() {}
      unobserve() {}
      disconnect() {}
    });
    let status = "Running";
    let detailReads = 0;
    vi.stubGlobal("fetch", vi.fn(async (input: RequestInfo | URL) => {
      const url = String(input);
      if (url === "https://server.example/runtime/workflows/instances/wfexec-1/cancel") {
        status = "Completed";
        return response({ title: "The run was not cancelled", detail: "This run has already ended. Only running or suspended runs can be cancelled.", status: 409 }, 409);
      }
      if (url.startsWith("https://server.example/runtime/workflows/instances/wfexec-1")) {
        detailReads += 1;
        return response(workflowInstanceDetails({ instance: workflowInstance({ status, completedAt: null }), permissions: { canManage: true, canInspectValues: false } }));
      }
      if (url.startsWith("https://server.example/runtime/workflows/executables/artifact-1")) return response(executableDetail());
      if (url.startsWith("https://server.example/design/activities/catalog")) return response({ activities: [] });
      if (url.startsWith("https://server.example/design/workflows/definitions")) return response({ items: [] });
      return response(null, 404);
    }));
    const { container, unmount } = await renderRegisteredRoute("/workflows/instances/wfexec-1", undefined, false,
      withRunCancellation(capabilityDocument()));
    await vi.waitFor(() => expect(container.querySelector('button[aria-label="More run actions"]')).not.toBeNull());
    const readsBefore = detailReads;

    await click(container.querySelector('button[aria-label="More run actions"]'));
    await click([...document.querySelectorAll('[role="menuitem"]')].find(item => item.textContent === "Cancel run")!);

    await vi.waitFor(() => expect(container.querySelector(".wf-detail-header [role='alert']")?.textContent)
      .toContain("Workflow run wfexec-1 was not cancelled."));
    await vi.waitFor(() => expect(container.querySelector(".wf-detail-header__identity")?.textContent).toContain("Completed"));
    expect(detailReads).toBeGreaterThan(readsBefore);
    expect(container.querySelector('button[aria-label="More run actions"]')).toBeNull();
    await unmount();
  }, 15_000);

  it.each([false, true])("applies a second event route intent without reloading run evidence (narrow: %s)", async narrow => {
    if (narrow) vi.stubGlobal("ResizeObserver", class {
      constructor(private callback: ResizeObserverCallback) {}
      observe(target: Element) {
        if (target.classList.contains("wf-instance-detail-workbench"))
          this.callback([{ contentRect: { width: 390 } } as ResizeObserverEntry], this as unknown as ResizeObserver);
      }
      unobserve() {}
      disconnect() {}
    });
    const capabilities = capabilityDocument();
    capabilities.capabilities.find(item => item.id === "elsa.api.runtime")!.links.push(
      { rel: "workflow-history-page", href: "runtime/workflows/instances/{workflowExecutionId}/history", templated: true },
      { rel: "workflow-history-event", href: "runtime/workflows/instances/{workflowExecutionId}/history/events/{historyEventId}", templated: true }
    );
    const runPath = "https://server.example/runtime/workflows/instances/wfexec-1";
    const fetchMock = vi.fn(async (input: RequestInfo | URL) => {
      const url = String(input);
      if (url.startsWith(`${runPath}/history/events/`)) {
        const id = url.split("/").at(-1)!;
        return response({ coverage: historyCoverage, event: historyEvent(id === "route-event-A" ? 1 : 2,
          { workflowExecutionId: "wfexec-1", historyEventId: id, activityExecutionId: "activity-execution-1" }), readAt: "2026-11-05T09:02:00Z" });
      }
      if (url.startsWith(`${runPath}/history?`)) return response(historyPage([]));
      if (url === runPath) return response(workflowInstanceDetails());
      if (url.startsWith("https://server.example/runtime/workflows/executables/artifact-1")) return response(executableDetail());
      if (url.startsWith("https://server.example/design/activities/catalog")) return response({ activities: [] });
      if (url.startsWith("https://server.example/design/workflows/definitions")) return response({ items: [] });
      return response(null, 404);
    });
    vi.stubGlobal("fetch", fetchMock);
    const { container, rerender, unmount } = await renderRegisteredRoute(
      "/workflows/instances/wfexec-1?historyEvent=route-event-A&returnTo=%2Fworkflows%2Finstances", undefined, false, capabilities);
    await waitForText(container, "route-event-A");
    expect(fetchMock.mock.calls.filter(([url]) => url === runPath)).toHaveLength(1);
    await click(buttonByText(container, "Issues"));
    expect(container.querySelector('[aria-label="History event details"]')).toBeNull();
    window.history.pushState({}, "", "/workflows/instances/wfexec-1?historyEvent=route-event-B&historySearch=second&returnTo=%2Fworkflows%2Finstances%3Fstatus%3DCompleted");
    rerender();
    await vi.waitFor(() => expect(container.querySelector('[aria-label="History event details"]')?.textContent).toContain("route-event-B"));
    expect(fetchMock).toHaveBeenCalledWith(`${runPath}/history/events/route-event-B`, expect.any(Object));
    const filterTrigger = buttonByLabel(container, "Filter events")!;
    expect(filterTrigger.closest("[hidden]")).toBeNull();
    vi.spyOn(filterTrigger, "getBoundingClientRect").mockReturnValue(new DOMRect(16, 16, 28, 28));
    await click(filterTrigger);
    const filters = document.getElementById(filterTrigger.getAttribute("aria-controls")!);
    await vi.waitFor(() => expect(filters?.getAttribute("aria-hidden")).toBe("false"));
    expect(filters?.hasAttribute("inert")).toBe(false);
    expect(filters?.querySelector<HTMLInputElement>('[aria-label="Search recorded events"]')?.value).toBe("second");
    await click(filterTrigger);
    expect(new URLSearchParams(window.location.search).get("returnTo")).toBe("/workflows/instances?status=Completed");
    await click(buttonByText(container, "Details"));
    await click(buttonByText(container, "Diagram"));
    if (narrow) expect(container.querySelector(".narrow-canvas-view")).toBeTruthy();
    else await click(buttonByLabel(container, "Collapse run details panel"));
    window.history.pushState({}, "", "/workflows/instances/wfexec-1?historyEvent=route-event-C&view=diagram&returnTo=%2Fworkflows%2Finstances%3Fstatus%3DCompleted");
    rerender();
    await vi.waitFor(() => expect(container.querySelector('[aria-label="History event details"]')?.textContent).toContain("route-event-C"));
    expect(fetchMock).toHaveBeenCalledWith(`${runPath}/history/events/route-event-C`, expect.any(Object));
    expect(buttonByText(container, "Diagram")?.getAttribute("aria-selected")).toBe("true");
    if (narrow) expect(container.querySelector(".narrow-inspector-view")).toBeTruthy();
    else expect(buttonByLabel(container, "Collapse run details panel")).toBeTruthy();
    expect(new URLSearchParams(window.location.search).get("returnTo")).toBe("/workflows/instances?status=Completed");
    expect(fetchMock.mock.calls.filter(([url]) => url === runPath)).toHaveLength(1);
    await unmount();
  });

  it.each([false, true].flatMap(retained => ["sync", "original", "selected"].map(intent => ({ retained, intent }))))(
    "distinguishes history selection synchronization and navigation (retained: $retained, intent: $intent)", async ({ retained, intent }) => {
    const capabilities = capabilityDocument();
    capabilities.capabilities.find(item => item.id === "elsa.api.runtime")!.links.push(
      { rel: "workflow-history-page", href: "runtime/workflows/instances/{workflowExecutionId}/history", templated: true },
      { rel: "workflow-history-event", href: "runtime/workflows/instances/{workflowExecutionId}/history/events/{historyEventId}", templated: true }
    );
    const runPath = "https://server.example/runtime/workflows/instances/wfexec-1";
    const events = ["event-A", "event-B"].map((historyEventId, index) => historyEvent(index + 1,
      { workflowExecutionId: "wfexec-1", historyEventId, activityExecutionId: "activity-execution-1" }));
    vi.stubGlobal("fetch", vi.fn(async (input: RequestInfo | URL) => {
      const url = String(input);
      if (url.startsWith(`${runPath}/history/events/`)) {
        const id = url.split("/").at(-1)!;
        return response({ coverage: historyCoverage, event: events.find(event => event.historyEventId === id), readAt: "2026-11-05T09:02:00Z" });
      }
      if (url.startsWith(`${runPath}/history?`)) return response(historyPage(events));
      if (url === runPath) return response(workflowInstanceDetails());
      if (url.startsWith("https://server.example/runtime/workflows/executables/artifact-1")) return response(executableDetail());
      if (url.startsWith("https://server.example/design/activities/catalog")) return response({ activities: [] });
      if (url.startsWith("https://server.example/design/workflows/definitions")) return response({ items: [] });
      return response(null, 404);
    }));
    let visible = true, tabLocation = "/workflows/instances/wfexec-1?historyEvent=event-A";
    const { container, rerender, unmount } = await renderRegisteredRoute(tabLocation, undefined, false, capabilities, {}, false, screen => retained ? (
      <React.Activity mode={visible ? "visible" : "hidden"}><StudioWorkspaceTabProvider value={{ id: "run-tab", active: visible,
        location: tabLocation, isActive: () => visible, holdWork: () => () => {}, setTitle: () => {} }}>{screen}</StudioWorkspaceTabProvider></React.Activity>
    ) : screen);
    const eventText = () => container.querySelector('[aria-label="History event details"]')?.textContent;
    await vi.waitFor(() => expect(eventText()).toContain("event-A"));
    await click(container.querySelector<HTMLButtonElement>('[aria-label="Run timeline"] [data-history-event-id="event-B"]'));
    await vi.waitFor(() => expect(eventText()).toContain("event-B"));
    if (intent !== "sync") {
      await click(buttonByText(container, "Issues"));
      const target = intent === "original" ? "event-A" : "event-B";
      const path = `/workflows/instances/wfexec-1?historyEvent=${target}`;
      expect(requestStudioNavigation(`${window.location.pathname}${window.location.search}`, path)).toBe(true);
      tabLocation = path;
      window.history.pushState({}, "", path);
      window.dispatchEvent(new PopStateEvent("popstate")); // Accepted SDK navigation, including unchanged target URLs.
      rerender();
      await vi.waitFor(() => expect(eventText()).toContain(target));
      await unmount();
      return;
    }
    if (retained) {
      // The current host remembers the outgoing address-bar selection when switching tabs.
      tabLocation = `${window.location.pathname}${window.location.search}`;
      visible = false; window.history.replaceState({}, "", "/workflows/definitions"); rerender();
      visible = true; window.history.replaceState({}, "", tabLocation); rerender();
    } else rerender(); // Older hosts can re-render the same page after local replaceState synchronization.
    await vi.waitFor(() => expect(eventText()).toContain("event-B"));
    await click([...container.querySelectorAll("button")].find(button => button.textContent?.includes("Back to activity inspection")) ?? null);
    await vi.waitFor(() => expect(eventText()).toBeUndefined());
    await unmount();
  });

  it("renders direct workflow instance details from the pinned Runtime executable", async () => {
    vi.stubGlobal("ResizeObserver", class {
      observe() {}
      unobserve() {}
      disconnect() {}
    });
    const { incidentIds: _incidentIds, ...activityWithoutCollectionCounts } = activityExecution();
    const fetchMock = vi.fn(async (input: RequestInfo | URL) => {
      const url = String(input);
      if (url.startsWith("https://server.example/runtime/workflows/instances/wfexec-1")) {
        return response(workflowInstanceDetails({
          instance: workflowInstance({ sourceReferenceId: "reference-pinned" }),
          activities: [activityWithoutCollectionCounts]
        }));
      }

      if (url.startsWith("https://server.example/runtime/workflows/executables/artifact-1")) {
        return response(executableDetail());
      }

      if (url.startsWith("https://server.example/design/activities/catalog")) {
        return response({ activities: [activity({
          activityVersionId: "write-line-v1",
          activityTypeKey: "Elsa.WriteLine",
          category: "Primitives",
          displayName: "Write Line"
        })] });
      }

      if (url === "https://server.example/design/workflows/definitions/definition-1") {
        return response({ definition: definition({ id: "definition-1", name: "Order fulfillment" }), draft: null, versions: [] });
      }

      if (url.startsWith("https://server.example/design/workflows/definitions")) {
        return response({ items: [definition({ id: "definition-1", name: "Order fulfillment" })] });
      }

      throw new Error(`Unexpected request ${url}`);
    });
    vi.stubGlobal("fetch", fetchMock);
    const { container, unmount } = await renderRegisteredRoute("/workflows/instances/wfexec-1?selected=activity-execution-1");

    await waitForRunWorkbench(container);
    await waitForText(container, "Open definition");
    await waitForText(container, "Run · Order fulfillment");
    expect(container.querySelector(".wf-detail-header h2")?.textContent).toBe("Run · Order fulfillment");
    expect(container.querySelector(".wf-detail-header h2")?.getAttribute("title")).toBe("Run · Order fulfillment");
    const runInspector = container.querySelector(".wf-instance-inspector");
    expect(runInspector).not.toBeNull();
    expect(runInspector?.textContent).not.toContain("Workflow Instance ID");
    expect([...runInspector!.querySelectorAll("button")].filter(button => button.textContent?.includes("Explain"))).toHaveLength(0);
    await click(buttonByText(container, "Details"));
    expect(runInspector?.textContent).toContain("Workflow Instance ID");
    expect(runInspector?.querySelector("[aria-label='Copy Workflow Instance ID']")).toBeTruthy();
    await click(buttonByText(container, "Timeline"));
    // Execution metadata belongs to the selected execution's Activity inspector.
    await click(buttonByText(container, "Activity"));
    // Timeline is the primary workspace. Older hosts report unsupported history without fabricating an activity journal.
    await click(buttonByText(container, "Events"));
    await waitForText(container, "This host does not support durable run history");
    expect(container.querySelector("[aria-label='Run timeline']")).toBeTruthy();
    await waitForText(container, "Overview");
    const activityTabs = container.querySelector('[role="tablist"][aria-label="Activity execution details"]');
    const overviewTab = activityTabs?.querySelector('[data-tab-id="overview"]');
    expect(overviewTab?.getAttribute("aria-selected")).toBe("true");
    const overview = document.getElementById(overviewTab!.getAttribute("aria-controls")!);
    expect(overview?.closest("[hidden]")).toBeNull();
    const disclosure = overview!.querySelector<HTMLDetailsElement>(".wf-activity-execution-details")!;
    await click(disclosure.querySelector("summary"));
    expect(disclosure.open).toBe(true);
    expect(disclosure.textContent).toContain("Activity Execution IDactivity-execution-1");
    expect(overview!.querySelector(".wf-activity-summary-grid")?.textContent).toContain("IncidentsUnavailable");
    await click(buttonByText(container, "Diagram"));
    expect(buttonByLabel(container, "Collapse run details panel")).toBeTruthy();
    expect(buttonByLabel(container, "Maximize run details panel")).toBeTruthy();
    expect(container.querySelector("[aria-label='Resize run details panel']")).toBeTruthy();
    await click(buttonByLabel(container, "Collapse run details panel"));
    expect(buttonByLabel(container, "Expand run details panel")).toBeTruthy();
    await click(buttonByLabel(container, "Expand run details panel"));
    await click(buttonByLabel(container, "Maximize run details panel"));
    expect(buttonByLabel(container, "Restore run details panel")).toBeTruthy();
    await click(buttonByLabel(container, "Restore run details panel"));
    // Run metadata moved to the Details tab.
    await click(buttonByText(container, "Details"));
    expect(container.textContent).toContain("Published Run");
    const definitionCell = container.querySelector(".wf-instance-inspector .wf-identity-cell");
    expect(definitionCell?.querySelector("strong")?.textContent).toBe("Order fulfillment");
    expect(definitionCell?.querySelector("small")?.textContent).toBe("definition-1 · version-1");
    expect(definitionCell?.getAttribute("title")).toBe("Order fulfillment (definition-1 · version-1)");
    // Incidents live under the Issues tab.
    await click(buttonByText(container, "Issues"));
    expect(container.textContent).toContain("No incidents recorded.");
    expect(fetchMock).toHaveBeenCalledWith(
      "https://server.example/runtime/workflows/instances/wfexec-1",
      expect.any(Object)
    );
    expect(fetchMock).toHaveBeenCalledWith(
      "https://server.example/runtime/workflows/executables/artifact-1?ref=reference-pinned",
      expect.any(Object)
    );
    await click(buttonByText(container, "Open definition"));
    expect(window.location.pathname).toBe("/workflows/definitions");
    expect(new URLSearchParams(window.location.search).get("definition")).toBe("definition-1");

    await unmount();
  });

  it("uses the host router from every run tab and preserves browser history", async () => {
    const fetchMock = vi.fn(async (input: RequestInfo | URL) => {
      const url = String(input);
      if (url.includes("/runtime/workflows/instances/wfexec-1")) return response(workflowInstanceDetails());
      if (url.includes("/runtime/workflows/executables/artifact-1")) return response(executableDetail());
      if (url.includes("/design/workflows/definitions/definition-1")) {
        return response({ definition: definition(), draft: workflowDraft(), versions: [] });
      }
      if (url.includes("/design/activities/catalog")) return response({ activities: [] });
      return response(null, 404);
    });
    vi.stubGlobal("fetch", fetchMock);
    const { container, unmount } = await renderRegisteredRoute("/workflows/instances/wfexec-1", undefined, true);

    await waitForRunWorkbench(container);
    await waitForText(container, "Open definition");
    await click(buttonByText(container, "Open definition"));
    await waitForEditor(container);

    expect(window.location.pathname).toBe("/workflows/definitions");
    expect(new URLSearchParams(window.location.search).get("definition")).toBe("definition-1");
    expect(container.querySelector(".wf-instance-detail-workbench")).toBeNull();

    window.history.back();
    await waitForRunWorkbench(container);
    expect(window.location.pathname).toBe("/workflows/instances/wfexec-1");
    expect(container.querySelector(".wf-instance-detail-workbench")).toBeTruthy();

    window.history.forward();
    await waitForEditor(container);
    expect(window.location.pathname).toBe("/workflows/definitions");

    window.history.back();
    await waitForRunWorkbench(container);

    const openTab = async (tab: "Activity" | "Issues" | "Details") => {
      if (tab === "Activity") {
        await click(buttonByText(container, "Activity"));
      } else {
        await click(buttonByText(container, tab));
      }
      expect(container.querySelector(`[data-tab-id='${tab.toLowerCase()}']`)?.getAttribute("aria-selected")).toBe("true");
    };

    for (const tab of ["Activity", "Issues", "Details"] as const) {
      await openTab(tab);
      await waitForText(container, "Open definition");
      await click(buttonByText(container, "Open definition"));
      await waitForEditor(container);
      expect(window.location.pathname).toBe("/workflows/definitions");
      expect(container.querySelector(".wf-instance-detail-workbench")).toBeNull();

      window.history.back();
      await waitForRunWorkbench(container);
    }

    await unmount();
  });

  it("renders a published workflow run canvas from its pinned Runtime executable graph", async () => {
    vi.stubGlobal("ResizeObserver", class {
      observe() {}
      unobserve() {}
      disconnect() {}
    });
    const fetchMock = vi.fn(async (input: RequestInfo | URL) => {
      const url = String(input);
      if (url.startsWith("https://server.example/runtime/workflows/instances/wfexec-1")) {
        return response(workflowInstanceDetails({
          instance: workflowInstance({ sourceReferenceId: "reference-published", activityCount: 3 }),
          activities: [
            activityExecution({
              activityExecutionId: "root-execution",
              executableNodeId: "exec-root",
              authoredActivityId: "root",
              activityType: "Elsa.Flowchart"
            }),
            activityExecution(),
            activityExecution({
              activityExecutionId: "write-line-2-execution",
              executableNodeId: "exec-write-line-2",
              authoredActivityId: "write-line-2"
            })
          ]
        }));
      }

      if (url.startsWith("https://server.example/runtime/workflows/executables/artifact-1")) {
        return response(executableDetail({
          rootActivityType: "Elsa.Flowchart",
          rootActivity: executableWireNode({
            executableNodeId: "exec-root",
            authoredActivityId: "root",
            activityType: "Elsa.Flowchart",
            structureKind: "elsa.flowchart.structure",
            childSlots: [{ name: "Flowchart.Activities", activities: [
              executableWireNode(),
              executableWireNode({
                executableNodeId: "exec-write-line-2",
                authoredActivityId: "write-line-2"
              })
            ]}],
            connections: [{
              source: { nodeId: "write-line-1", port: "Done" },
              target: { nodeId: "write-line-2" }
            }]
          }),
          chosenReference: {
            sourceReferenceId: "reference-published",
            selection: "requested",
            layout: [
              { nodeId: "write-line-1", x: 180, y: 120 },
              { nodeId: "write-line-2", x: 520, y: 120 }
            ]
          }
        }));
      }

      if (url.startsWith("https://server.example/design/activities/catalog")) {
        return response({ activities: [
          activity({
            activityVersionId: "activity-flowchart-v1",
            activityTypeKey: "Elsa.Flowchart",
            category: "Flowchart",
            displayName: "Flowchart",
            designFacets: [{
              kind: "elsa.flowchart.structure",
              schemaVersion: "1.0.0",
              payload: {
                mode: "flowchart",
                supportsScopedVariables: true,
                slots: [{ name: "Flowchart.Activities", property: "activities", displayName: "Activities", cardinality: "many" }],
                initialPayload: { activities: [], connections: [], startNodeId: null }
              }
            }]
          }),
          activity({
            activityVersionId: "write-line-v1",
            activityTypeKey: "Elsa.WriteLine",
            category: "Primitives",
            displayName: "Write Line"
          })
        ] });
      }

      throw new Error(`Unexpected request ${url}`);
    });
    vi.stubGlobal("fetch", fetchMock);
    const { container, unmount } = await renderRegisteredRoute("/workflows/instances/wfexec-1");

    await waitForRunWorkbench(container);
    expect(container.querySelector(".wf-instance-canvas-shell > header")).toBeNull();
    const canvasText = () => container.querySelector(".wf-instance-canvas")?.textContent ?? "";
    expect(canvasText()).toContain("Write Line");
    expect(canvasText()).not.toContain("No workflow activities are available");
    const nodes = container.querySelectorAll(".wf-instance-canvas .react-flow__node");
    expect(nodes).toHaveLength(2);
    await click(buttonByText(container, "Events"));
    await waitForText(container, "This host does not support durable run history");
    expect(container.querySelector("[aria-label='Run timeline']")).toBeTruthy();
    expect(fetchMock.mock.calls.map(([url]) => String(url))).toContain(
      "https://server.example/runtime/workflows/executables/artifact-1?ref=reference-published"
    );

    await unmount();
  });

  it("copies incidents and hides normal root run data from the issues tab", async () => {
    vi.stubGlobal("ResizeObserver", class {
      observe() {}
      unobserve() {}
      disconnect() {}
    });
    const writeText = vi.fn(async () => undefined);
    const clipboardDescriptor = Object.getOwnPropertyDescriptor(navigator, "clipboard");
    Object.defineProperty(navigator, "clipboard", { configurable: true, value: { writeText } });
    const fetchMock = vi.fn(async (input: RequestInfo | URL) => {
      const url = String(input);
      if (url.startsWith("https://server.example/runtime/workflows/instances/wfexec-1")) {
        return response(workflowInstanceDetails({
          instance: workflowInstance({ status: "Failed", incidentCount: 1 }),
          activities: [
            activityExecution({
              activityExecutionId: "root-execution",
              executableNodeId: "root",
              authoredActivityId: "root",
              activityType: "Elsa.Flowchart",
              status: "Faulted",
              subStatus: "InputMaterializationFailed",
              incidentIds: ["incident-1"],
              faultCount: 1
            }),
            activityExecution()
          ],
          incidents: [incidentState({
            incidentId: "incident-1",
            activityExecutionId: "root-execution",
            executableNodeId: null,
            failureType: "InputMaterializationFailed",
            message: "Input 'Collection' failed to evaluate its JavaScript expression."
          })]
        }));
      }

      if (url.startsWith("https://server.example/runtime/workflows/executables/artifact-1")) {
        return response(executableDetail());
      }

      if (url.startsWith("https://server.example/design/activities/catalog")) {
        return response({ activities: [
          activity({
            activityVersionId: "flowchart-v1",
            activityTypeKey: "Elsa.Flowchart",
            category: "Flowchart",
            displayName: "Flowchart"
          }),
          activity({
            activityVersionId: "write-line-v1",
            activityTypeKey: "Elsa.WriteLine",
            category: "Primitives",
            displayName: "Write Line"
          })
        ] });
      }

      throw new Error(`Unexpected request ${url}`);
    });
    vi.stubGlobal("fetch", fetchMock);
    const { container, unmount } = await renderRegisteredRoute("/workflows/instances/wfexec-1");

    try {
      await waitForRunWorkbench(container);
      await click(buttonByText(container, "Issues (1)"));

      expect(container.textContent).toContain("InputMaterializationFailed");
      expect(container.textContent).toContain("Input 'Collection' failed to evaluate");
      expect(container.textContent).not.toContain("Unmatched run data");

      await click(buttonByLabel(container, "Copy incident InputMaterializationFailed"));

      expect(writeText).toHaveBeenCalledWith(expect.stringContaining("Incident: InputMaterializationFailed"));
      expect(writeText).toHaveBeenCalledWith(expect.stringContaining("Input 'Collection' failed to evaluate its JavaScript expression."));
      expect(getNotifications().notify).toHaveBeenCalledWith(expect.objectContaining({ level: "success", title: "Copied incident" }));
      expect(container.textContent).not.toContain("Copied incident");
    } finally {
      await unmount();
      if (clipboardDescriptor) Object.defineProperty(navigator, "clipboard", clipboardDescriptor);
      else Reflect.deleteProperty(navigator, "clipboard");
    }
  });

  it("shows a not-found state only when the run record is absent", async () => {
    const fetchMock = vi.fn(async (input: RequestInfo | URL) => {
      const url = String(input);
      if (url.startsWith("https://server.example/runtime/workflows/instances/wfexec-missing")) {
        return response({ error: "Workflow run was not found." }, 404);
      }

      throw new Error(`Unexpected request ${url}`);
    });
    vi.stubGlobal("fetch", fetchMock);
    const { container, unmount } = await renderRegisteredRoute("/workflows/instances/wfexec-missing");

    await waitForText(container, "Run wfexec-missing was not found.");
    expect(container.textContent).not.toContain("Definition graph unavailable");

    await unmount();
  });

  it("renders transient workflow instance details from its pinned Runtime executable", async () => {
    vi.stubGlobal("ResizeObserver", class {
      observe() {}
      unobserve() {}
      disconnect() {}
    });
    const draftVersionId = "draft:01KVWDKVN8HDDM9WPCGCK8QXJ4-2fead0b1";
    const fetchMock = vi.fn(async (input: RequestInfo | URL) => {
      const url = String(input);
      if (url.startsWith("https://server.example/runtime/workflows/instances/wfexec-1")) {
        return response(workflowInstanceDetails({
          instance: workflowInstance({
            definitionVersionId: draftVersionId,
            artifactId: "test-artifact-46792146fbed",
            artifactVersion: "draft",
            status: "Running",
            completedAt: null
          })
        }));
      }

      if (url.startsWith("https://server.example/runtime/workflows/executables/test-artifact-46792146fbed")) {
        return response(executableDetail({ artifactId: "test-artifact-46792146fbed" }));
      }

      if (url.startsWith("https://server.example/design/activities/catalog")) {
        return response({ activities: [activity({
          activityVersionId: "write-line-v1",
          activityTypeKey: "Elsa.WriteLine",
          category: "Primitives",
          displayName: "Write Line"
        })] });
      }

      throw new Error(`Unexpected request ${url}`);
    });
    vi.stubGlobal("fetch", fetchMock);
    const { container, unmount } = await renderRegisteredRoute("/workflows/instances/wfexec-1");

    await waitForRunWorkbench(container);
    expect(container.querySelector(".wf-detail-header h2")?.textContent).toBe("Run · definition-1");
    expect(fetchMock).toHaveBeenCalledWith("https://server.example/runtime/workflows/executables/test-artifact-46792146fbed", expect.any(Object));
    expect(container.querySelector(".wf-instance-canvas [data-id='send-email-1']")?.textContent).toContain("SendEmail");
    // Timeline reports the original host's history capability explicitly.
    await click(buttonByText(container, "Events"));
    await waitForText(container, "This host does not support durable run history");
    expect(container.querySelector("[aria-label='Run timeline']")).toBeTruthy();
    expect(fetchMock.mock.calls.map(([url]) => String(url)).some(url => url.includes(encodeURIComponent(draftVersionId)))).toBe(false);
    // Artifact metadata lives under the Details tab.
    await click(buttonByText(container, "Details"));
    expect(container.textContent).toContain("test-artifact-46792146fbed");

    await unmount();
  });
});

// Renders the definitions list with a stub suggest-metadata action, opens the Create dialog, and reveals
// the intent box — the shared arrange for the metadata-suggestion tests. publishSuggestion() feeds a
// Weaver reply back through the real onPromptResult bus using the requestId the dialog dispatched.
async function openCreateDialogWithSuggest() {
  vi.stubGlobal("fetch", vi.fn(async (input: RequestInfo | URL) =>
    String(input).includes("/activities") ? response({ activities: [] }) : response({ items: [definition()] })));

  const captured: { requestId?: string } = {};
  const rendered = await renderRegisteredRoute("/workflows/definitions", api => {
    api.weaver.promptActions.add({
      id: "weaver.workflows.suggest-create-metadata",
      label: "Suggest name and description",
      placement: "field-adornment",
      contextKind: "workflow-create-draft",
      createPrompt: () => ({ message: "suggest", mode: "enqueue", attachments: [] })
    });
    api.weaver.dispatchPrompt = request => { captured.requestId = request.requestId; };
  });

  await waitForText(rendered.container, "Hello World");
  await click(buttonByText(rendered.container, "New workflow"));
  await vi.waitFor(() => expect(dialog(rendered.container).querySelector("h2")?.textContent).toBe("New workflow"));
  // The button reveals the intent field rather than firing a context-free prompt.
  await click(buttonByText(dialog(rendered.container), "Suggest name and description"));

  const publishSuggestion = async (result: { text: string; status?: "completed" | "cancelled" | "failed"; autoApply?: boolean }) => {
    expect(captured.requestId).toBeTruthy();
    flushSync(() => rendered.api.weaver.publishPromptResult({ requestId: captured.requestId!, status: "completed", ...result }));
    await flushPromises();
  };

  return { ...rendered, captured, publishSuggestion };
}

function stubWorkflowEditorFetch() {
  vi.stubGlobal("ResizeObserver", class {
    observe() {}
    unobserve() {}
    disconnect() {}
  });
  vi.stubGlobal("fetch", vi.fn(async (input: RequestInfo | URL) => {
    const url = String(input);
    if (url.includes("/activities/availability/diagnostics")) return response({ items: [], sets: [] });
    if (url.includes("/activities")) return response({ activities: [] });
    if (url.includes("/definitions/definition-1")) return response({ definition: definition(), draft: workflowDraft(), versions: [] });
    return response(null, 404);
  }));
}

function executable(overrides: Partial<Record<string, unknown>> = {}) {
  return {
    artifactId: "artifact-1",
    artifactVersion: "1.0.0",
    artifactHash: "sha256:abc",
    definitionId: "definition-1",
    definitionVersionId: "version-1",
    createdAt: "2026-06-18T01:00:00Z",
    publishedAt: "2026-06-18T01:10:00Z",
    sourceKind: "definition",
    sourceId: "definition-1",
    sourceVersion: "1.0.0",
    rootActivityType: "Sequence",
    rootActivityVersion: "1.0.0",
    nodeCount: 3,
    ...overrides
  };
}

interface ActivationSlotFixture {
  view: WorkflowActivationSlot;
  record?: Publication;
}

/** A Runtime slot occupied by a publication of design version-1, plus the publication record it joins to. */
function publishedSlot(artifactId: string, slotName = "default"): ActivationSlotFixture {
  const record = publicationRecord(slotName, { artifactId, versionId: "version-1", sourceReferenceId: "reference-1" });
  return { view: activationSlot(slotName, { activeActivationId: record.publicationId, sourceKind: "publishing" }), record };
}

/** The current capability document plus the slot lifecycle relations proposed in elsa-foundation#1637. */
function publicationSlotLifecycleCapabilities() {
  const capabilities = capabilityDocument();
  capabilities.capabilities.find(capability => capability.id === "elsa.api.publishing")!.links.push(
    { rel: "publication-slot-unpublish", href: "publishing/workflows/{definitionId}/slots/{slotName}", templated: true },
    { rel: "publication-slot-restore", href: "publishing/workflows/{definitionId}/slots/{slotName}/restore", templated: true }
  );
  return capabilities;
}

async function renderArtifactsPanel(slots: ActivationSlotFixture[], capabilities = capabilityDocument(), onMutation?: (method: "DELETE" | "POST") => void) {
  vi.stubGlobal("ResizeObserver", class {
    observe() {}
    unobserve() {}
    disconnect() {}
  });
  const fetchMock = vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
    const url = String(input);
    if (init?.method === "DELETE" || init?.method === "POST") {
      onMutation?.(init.method);
      return response({});
    }
    if (url.endsWith("/design/workflows/versions/version-1")) return response(versionDetails("version-1"));
    const slotResponse = publicationSlotResponse(url, slots);
    if (slotResponse) return slotResponse;
    if (url.includes("/runtime/workflows/executables")) return response([
      executable({ artifactId: "artifact-current", definitionId: "definition-1" })
    ]);
    if (url.includes("/activities")) return response({ activities: [] });
    if (url.includes("/definitions/definition-1")) return response({ definition: definition(), draft: workflowDraft(), versions: [] });
    return response({ items: [definition()] });
  });
  vi.stubGlobal("fetch", fetchMock);
  const rendered = await renderRegisteredRoute("/workflows/definitions?definition=definition-1", undefined, false, capabilities);
  await waitForText(rendered.container, "Review & publish");
  await click(buttonByText(rendered.container, "Artifacts"));
  return { ...rendered, fetchMock };
}

/** Serves the Runtime slot list and the publication records it joins to; null for every other URL. */
function publicationSlotResponse(url: string, slots: ActivationSlotFixture[]) {
  if (url.includes("/runtime/workflows/activation-slots/definition-1")) return response({ items: slots.map(slot => slot.view) });
  const record = slots.find(slot => slot.record && url.endsWith(`/publishing/publications/${slot.record.publicationId}`))?.record;
  return record ? response(record) : null;
}

function executableReference(overrides: Partial<Record<string, unknown>> = {}) {
  return {
    sourceReferenceId: "ref-1",
    artifactId: "artifact-1",
    sourceKind: "definition",
    sourceId: "definition-1",
    sourceVersion: "2.0.0",
    definitionId: "definition-1",
    definitionVersionId: "version-2",
    artifactVersion: "2.0.0",
    createdAt: "2026-06-18T01:00:00Z",
    publishedAt: "2026-06-18T01:10:00Z",
    scope: "Published",
    expiresAt: null,
    deletedAt: null,
    deletedReason: null,
    ...overrides
  };
}

function executableWireNode(overrides: Partial<Record<string, unknown>> = {}) {
  return {
    executableNodeId: "exec-write-line-1",
    authoredActivityId: "write-line-1",
    activityType: "Elsa.WriteLine",
    activityTypeVersion: "1.0.0",
    structureKind: null,
    inputBindings: [],
    childSlots: [],
    ...overrides
  };
}

function executableDetail(overrides: Partial<Record<string, unknown>> = {}) {
  return {
    artifactId: "artifact-1",
    artifactHash: "sha256:abc",
    createdAt: "2026-06-18T01:00:00Z",
    rootActivityType: "Elsa.Sequence",
    rootActivityVersion: "1.0.0",
    nodeCount: 3,
    rootActivity: executableWireNode({
      executableNodeId: "exec-root",
      authoredActivityId: "root",
      activityType: "Elsa.Sequence",
      structureKind: "elsa.sequence.structure",
      childSlots: [{
        name: "Sequence.Activities",
        activities: [
          executableWireNode({ inputBindings: [{ inputName: "Text", source: "Literal", summary: "\"Hello\"" }] }),
          executableWireNode({ executableNodeId: "exec-send-email-1", authoredActivityId: "send-email-1", activityType: "Elsa.Activities.Email.SendEmail" })
        ]
      }]
    }),
    chosenReference: {
      sourceReferenceId: "ref-1",
      selection: "newest-live",
      layout: [{ nodeId: "write-line-1", x: 40, y: 20 }, { nodeId: "send-email-1", x: 320, y: 20 }]
    },
    references: [
      executableReference(),
      executableReference({ sourceReferenceId: "ref-0", artifactVersion: "1.0.0", sourceVersion: "1.0.0", definitionVersionId: "version-1", publishedAt: "2026-06-17T01:00:00Z" })
    ],
    ...overrides
  };
}

function testRunView(overrides: Partial<Record<string, unknown>> = {}) {
  return {
    testRunId: "test-run-1",
    definitionId: "definition-1",
    definitionVersionId: "draft:draft-1-abcdef12",
    artifactId: "artifact-transient-1",
    workflowExecutionId: "wfexec-1",
    status: "DispatchAccepted",
    commandDispatchStatus: "Accepted",
    activityCount: 1,
    incidentCount: 0,
    reason: null,
    expiresAt: "2099-06-24T12:00:00Z",
    ...overrides
  };
}

function workflowInstance(overrides: Partial<Record<string, unknown>> = {}) {
  return {
    workflowExecutionId: "wfexec-1",
    artifactId: "artifact-1",
    artifactVersion: "1.0.0",
    definitionId: "definition-1",
    definitionVersionId: "version-1",
    runKind: "PublishedRun",
    status: "Completed",
    subStatus: null,
    correlationId: "correlation-1",
    parentWorkflowExecutionId: null,
    tenantId: null,
    activityCount: 1,
    incidentCount: 0,
    createdAt: "2026-06-18T01:00:00Z",
    startedAt: "2026-06-18T01:00:01Z",
    completedAt: "2026-06-18T01:00:03Z",
    updatedAt: "2026-06-18T01:00:03Z",
    ...overrides
  };
}

function workflowInstanceDetails(overrides: Partial<Record<string, unknown>> = {}) {
  return {
    instance: workflowInstance(),
    activities: [activityExecution()],
    incidents: [],
    ...overrides
  };
}

function activityExecution(overrides: Partial<Record<string, unknown>> = {}) {
  return {
    activityExecutionId: "activity-execution-1",
    workflowExecutionId: "wfexec-1",
    executableNodeId: "write-line-1",
    authoredActivityId: "write-line-1",
    activityType: "Elsa.WriteLine",
    activityTypeVersion: "1.0.0",
    status: "Completed",
    subStatus: null,
    scheduledAt: "2026-06-18T01:00:01Z",
    startedAt: "2026-06-18T01:00:01Z",
    completedAt: "2026-06-18T01:00:03Z",
    schedulingActivityExecutionId: null,
    parentActivityExecutionId: null,
    branchId: null,
    iterationId: null,
    callStackDepth: 0,
    incidentIds: [],
    faultCount: 0,
    aggregateFaultCount: 0,
    metadata: {},
    ...overrides
  };
}

function incidentState(overrides: Partial<Record<string, unknown>> = {}) {
  return {
    incidentId: "incident-1",
    workflowExecutionId: "wfexec-1",
    activityExecutionId: "activity-execution-1",
    executableNodeId: "write-line-1",
    severity: "Error",
    status: "Blocking",
    resolutionOutcome: null,
    failureType: "InputMaterializationFailed",
    message: "Input failed.",
    createdAt: "2026-06-18T01:00:02Z",
    resolvedAt: null,
    isBlocking: true,
    metadata: {},
    ...overrides
  };
}

function workflowDefinitionVersionDetails(overrides: Partial<Record<string, unknown>> = {}) {
  return {
    id: "version-1",
    version: "1.0.0",
    definition: {
      id: "definition-1",
      name: "Hello World",
      description: "Writes text.",
      createdAt: "2026-06-18T01:00:00Z",
      lastModifiedAt: "2026-06-18T01:10:00Z"
    },
    state: {
      variables: [],
      rootActivity: flowchartRoot([{
        nodeId: "write-line-1",
        activityVersionId: "write-line-v1",
        inputs: [],
        outputs: [],
        structure: null
      }]),
      inputs: [],
      outputs: []
    },
    layout: [{ nodeId: "write-line-1", x: 180, y: 120 }],
    ...overrides
  };
}

function workflowDraft(overrides: Partial<Record<string, unknown>> = {}) {
  return {
    id: "draft-1",
    definitionId: "definition-1",
    sourceVersionId: null,
    state: {
      variables: [],
      rootActivity: null,
      inputs: [],
      outputs: []
    },
    layout: [],
    validationErrors: [],
    ...overrides
  };
}

function activityDefinitionRecoveryDraft() {
  return {
    draftId: "draft-1",
    definitionId: "definition-1",
    tenantId: "tenant-1",
    revision: 2,
    sourceVersionId: null,
    status: "active",
    contract: { contractSchemaVersion: "1", inputs: [], outputs: [], outcomes: [] },
    provider: { providerKey: "elsa.activity-graph", schemaVersion: "1", manifestFingerprint: "sha256:test", payload: { local: true } },
    layout: [],
    validation: null,
    createdAt: "2026-07-17T10:00:00Z",
    updatedAt: "2026-07-17T10:00:00Z",
    presentationLabel: null
  };
}

function apiWithRecoveryDraft(identity: StudioRuntimeIdentity) {
  const api = testApi();
  api.runtime.identity = identity;
  const store = createActivityDefinitionRecoveryStore({ enabled: true }, identity)!;
  store.write(activityDefinitionRecoveryDraft());
  return { api, store };
}

function draftWithFlowchartRoot(activities: unknown[] = [], inputs: unknown[] = []) {
  return workflowDraft({ state: { variables: [], rootActivity: flowchartRoot(activities), inputs, outputs: [] } });
}

function workflowInput(overrides: Partial<Record<string, unknown>> = {}) {
  return {
    referenceKey: "greeting",
    name: "Greeting",
    displayName: "Greeting",
    description: "Greeting to use for this run.",
    category: "General",
    uiHint: "",
    storageDriverType: null,
    type: { alias: "String", collectionKind: "Single" },
    isRequired: true,
    ...overrides
  };
}

// Contributed-panel double that records the latest designer panel context so tests can assert on its
// fields directly instead of round-tripping values through rendered text.
function capturingPanel() {
  const captured = {
    context: null as WorkflowDesignerPanelContext | null,
    component: ({ context }: { context: unknown }) => {
      captured.context = context as WorkflowDesignerPanelContext;
      return <div className="custom-right-panel">Module right panel</div>;
    }
  };
  return captured;
}

function flowchartRoot(activities: unknown[]) {
  return {
    nodeId: "root",
    activityVersionId: "flowchart-v1",
    inputs: [],
    outputs: [],
    structure: {
      kind: "elsa.flowchart.structure",
      schemaVersion: "1.0.0",
      payload: {
        activities,
        connections: [],
        startNodeId: null,
        nodeMetadata: {},
        connectionMetadata: {}
      }
    }
  };
}

function sequenceRoot(activities: unknown[]) {
  return {
    nodeId: "root",
    activityVersionId: "sequence-v1",
    inputs: [],
    outputs: [],
    structure: {
      kind: "elsa.sequence.structure",
      schemaVersion: "1.0.0",
      payload: { activities }
    }
  };
}

function activity(overrides: Partial<Record<string, unknown>> = {}) {
  return {
    activityVersionId: "activity-1",
    activityTypeKey: "Elsa.Activities.Activity",
    version: "1.0.0",
    category: "General",
    displayName: "Activity",
    description: null,
    executionType: "Action",
    inputs: [],
    outputs: [],
    designFacets: [],
    ...overrides
  };
}

function catalogActivity(descriptor: ReturnType<typeof writeLineDescriptor>) {
  const activityVersionId = `${descriptor.name.replace(/([a-z])([A-Z])/g, "$1-$2").toLowerCase()}-v1`;
  return activity({
    activityVersionId,
    activityTypeKey: descriptor.typeName,
    version: String(descriptor.version),
    category: descriptor.category,
    displayName: descriptor.displayName,
    description: null,
    executionType: descriptor.kind,
    inputs: descriptor.inputs,
    outputs: descriptor.outputs,
    ports: descriptor.ports ?? [],
    available: true,
    authoringTemplate: {
      nodeId: "activity",
      activityVersionId,
      inputs: {},
      outputs: {},
      structure: null
    }
  });
}

function writeLineDescriptor() {
  return {
    typeName: "Elsa.WriteLine",
    namespace: "Elsa.Activities.Primitives",
    name: "WriteLine",
    version: 1,
    category: "Primitives",
    displayName: "Write Line",
    kind: "Action",
    inputs: [{
      // Mirrors the real backend catalog: WriteLine declares [ActivityInput(Key = "text")], so the
      // stable referenceKey is lowercase and deliberately differs from the PascalCase display name.
      referenceKey: "text",
      name: "Text",
      typeName: "System.String",
      displayName: "Text",
      description: "Text to write.",
      order: 0,
      category: "General",
      isBrowsable: true,
      uiHint: "singleline",
      isWrapped: true,
      defaultSyntax: "Literal"
    }],
    outputs: [],
    ports: []
  };
}

function writeLinesDescriptor() {
  return {
    typeName: "Elsa.WriteLines",
    namespace: "Elsa.Activities.Primitives",
    name: "WriteLines",
    version: 1,
    category: "Primitives",
    displayName: "Write Lines",
    kind: "Action",
    inputs: [{
      // WriteLines has no explicit key, so its referenceKey defaults to the PascalCase property name —
      // the verbatim contract must preserve that casing too.
      referenceKey: "Lines",
      name: "Lines",
      typeName: "System.Collections.Generic.ICollection`1[[System.String, System.Private.CoreLib]], System.Private.CoreLib",
      displayName: "Lines",
      description: "Lines to write.",
      order: 0,
      category: "General",
      isBrowsable: true,
      // Collection list inputs commonly carry a "singleline" hint; the repeater must still win over the
      // single-line inline chrome (regression: the inline picker used to stretch over the whole list).
      uiHint: "singleline",
      isWrapped: true,
      defaultSyntax: "Literal"
    }],
    outputs: [],
    ports: []
  };
}

function availabilityCheckbox(container: ParentNode, label: string) {
  return [...container.querySelectorAll("label")].find(item => item.textContent === label)!.querySelector("input")!;
}

const runJavaScriptActivity = {
  activityVersionId: "run-javascript-v1",
  activityTypeKey: runJavaScriptTypeKey,
  version: "1.0.0",
  category: "Scripting",
  displayName: "Run JavaScript",
  description: "Runs JavaScript code inside a workflow.",
  executionType: "Task",
  inputs: [{ name: "script", displayName: "Script", type: { typeName: "String" }, description: "The code to run." }],
  outputs: [],
  designFacets: []
};

function availabilityDiagnosticEntry(overrides: Record<string, unknown> = {}) {
  return {
    activityDefinitionId: "run-javascript-v1",
    activityTypeKey: runJavaScriptTypeKey,
    displayName: "Run JavaScript",
    category: "Scripting",
    state: "Available",
    layer: "Catalog",
    referenceKind: "ActivityType",
    referenceName: runJavaScriptTypeKey,
    reason: "Catalog activity is available.",
    ...overrides
  };
}

// Shared fetch stub for the activity availability page: settings GET/PUT, diagnostics, and catalog.
function stubActivityAvailabilityFetch(options: {
  items?: unknown[];
  sets?: unknown[];
  activities?: unknown[];
  settings?: unknown;
  onSave?: (body: { scope?: string; mode: number; rules: { activityTypes: string[]; sets: string[] } }) => void;
} = {}) {
  vi.stubGlobal("fetch", vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
    const url = String(input);
    if (url.includes("/activities/availability/settings")) {
      if (init?.method === "PUT") {
        const body = JSON.parse(String(init.body));
        options.onSave?.(body);
        return response({ scope: "host-default", mode: body.mode, rules: body.rules });
      }
      return response(options.settings ?? { scope: "host-default", mode: "AllExcept", rules: { activityTypes: [], sets: [] } });
    }
    if (url.includes("/activities/availability/diagnostics")) return response({ items: options.items ?? [], sets: options.sets ?? [] });
    if (url.includes("/design/activities/catalog")) return response({ activities: options.activities ?? [] });
    return response(null, 404);
  }));
}

async function click(element: Element | null) {
  if (!(element instanceof HTMLElement)) throw new Error("Element not found");
  element.click();
  await flushPromises();
  flushSync(() => {});
}

// jsdom doesn't implement DataTransfer; a minimal stand-in is enough for the drag handlers, which only
// set effectAllowed/dropEffect and a text payload.
function makeDataTransfer() {
  const store: Record<string, string> = {};
  return {
    effectAllowed: "",
    dropEffect: "",
    setData: (format: string, value: string) => { store[format] = value; },
    getData: (format: string) => store[format] ?? ""
  };
}

async function fireDrag(element: Element | null, type: "dragstart" | "dragover" | "drop", dataTransfer: ReturnType<typeof makeDataTransfer>) {
  if (!(element instanceof HTMLElement)) throw new Error("Drag target not found");
  const event = new Event(type, { bubbles: true, cancelable: true });
  Object.defineProperty(event, "dataTransfer", { value: dataTransfer });
  element.dispatchEvent(event);
  await flushPromises();
  flushSync(() => {});
}

function buttonByText(container: HTMLElement, text: string) {
  return Array.from(container.querySelectorAll("button"))
    .find(button => button.textContent?.trim() === text) ?? null;
}

// Folder names are read from the tree alone: the definitions table (e.g. "Operations workflow") and
// the selected folder's breadcrumb, which can refresh to a new name after a rename, render them too.
function buttonByLabel(container: HTMLElement, label: string) {
  return Array.from(container.querySelectorAll("button"))
    .find(button => button.getAttribute("aria-label") === label) ?? null;
}

function checkboxByLabel(container: HTMLElement, label: string) {
  return Array.from(container.querySelectorAll<HTMLInputElement>("input[type='checkbox']"))
    .find(input => input.getAttribute("aria-label") === label) ?? null;
}

function inputByLabel(container: HTMLElement, label: string) {
  return Array.from(container.querySelectorAll<HTMLInputElement>("input"))
    .find(input => input.getAttribute("aria-label") === label) ?? null;
}

function textareaByLabel(container: HTMLElement, label: string) {
  return Array.from(container.querySelectorAll<HTMLTextAreaElement>("textarea"))
    .find(input => input.getAttribute("aria-label") === label) ?? null;
}

function dialog(container: HTMLElement) {
  const element = container.querySelector<HTMLElement>(".wf-dialog") ?? document.querySelector<HTMLElement>('[role="dialog"]');
  if (!element) throw new Error("Dialog not found");
  return element;
}

async function waitForEnabledButton(container: HTMLElement, text: string) {
  await vi.waitFor(() => {
    const button = buttonByText(container, text);
    expect(button instanceof HTMLButtonElement && !button.disabled).toBe(true);
  });
}

function optionByText(container: HTMLElement, text: string) {
  return Array.from(container.querySelectorAll<HTMLElement>("[role='option']"))
    .find(option => option.textContent?.includes(text)) ?? null;
}

const waitForExecutableRow = (container: HTMLElement) => vi.waitFor(() => expect(container.querySelector("tbody .studio-row-link")).not.toBeNull());

async function openExecutableAction(container: HTMLElement, name: string) {
  await click(container.querySelector('button[aria-label^="Actions for"]'));
  return Array.from(document.querySelectorAll<HTMLButtonElement>("[role='menuitem']")).find(item => item.textContent === name)!;
}

async function openDefinitionActions(container: HTMLElement, workflowName: string) {
  const accessibleName = `Actions for ${workflowName}`;
  await click(buttonByLabel(container, accessibleName));

  let menu: HTMLElement | undefined;
  await vi.waitFor(() => {
    menu = Array.from(document.body.querySelectorAll<HTMLElement>("[role='menu']"))
      .find(candidate => candidate.getAttribute("aria-label") === accessibleName);
    expect(menu).toBeDefined();
  });
  return menu!;
}

function urlPath(url: string) {
  return new URL(url).pathname;
}

async function fill(element: HTMLInputElement | HTMLTextAreaElement | null, value: string) {
  if (!element) throw new Error("Input not found");
  const prototype = element instanceof HTMLTextAreaElement ? HTMLTextAreaElement.prototype : HTMLInputElement.prototype;
  const valueSetter = Object.getOwnPropertyDescriptor(prototype, "value")?.set;
  valueSetter?.call(element, value);
  element.dispatchEvent(new Event("input", { bubbles: true }));
  await flushPromises();
  flushSync(() => {});
}

async function select(element: HTMLSelectElement | null, value: string) {
  if (!element) throw new Error("Select not found");
  const valueSetter = Object.getOwnPropertyDescriptor(HTMLSelectElement.prototype, "value")?.set;
  valueSetter?.call(element, value);
  element.dispatchEvent(new Event("change", { bubbles: true }));
  await flushPromises();
  flushSync(() => {});
}

function dragDataTransfer() {
  const values = new Map<string, string>();
  return {
    dropEffect: "none",
    effectAllowed: "all",
    setData: vi.fn((type: string, value: string) => {
      values.set(type, value);
    }),
    getData: vi.fn((type: string) => values.get(type) ?? ""),
    clearData: vi.fn((type?: string) => {
      if (type) values.delete(type);
      else values.clear();
    })
  };
}

function dispatchDragEvent(
  element: Element | null,
  type: string,
  options: { dataTransfer: ReturnType<typeof dragDataTransfer>; clientX: number; clientY: number }
) {
  if (!(element instanceof HTMLElement)) throw new Error(`Drag target not found: ${type}`);
  const event = new Event(type, { bubbles: true, cancelable: true });
  Object.defineProperties(event, {
    dataTransfer: { value: options.dataTransfer },
    clientX: { value: options.clientX },
    clientY: { value: options.clientY }
  });
  element.dispatchEvent(event);
}

function stubRect(element: HTMLElement, rect: Partial<DOMRect>) {
  element.getBoundingClientRect = () => ({
    x: rect.left ?? 0,
    y: rect.top ?? 0,
    left: rect.left ?? 0,
    top: rect.top ?? 0,
    right: rect.right ?? 0,
    bottom: rect.bottom ?? 0,
    width: rect.width ?? 0,
    height: rect.height ?? 0,
    toJSON: () => ({})
  } as DOMRect);
}

function stubElementFromPoint(element: HTMLElement) {
  const descriptor = Object.getOwnPropertyDescriptor(document, "elementFromPoint");
  Object.defineProperty(document, "elementFromPoint", { configurable: true, value: vi.fn(() => element) });

  return () => {
    if (descriptor) {
      Object.defineProperty(document, "elementFromPoint", descriptor);
      return;
    }

    Reflect.deleteProperty(document, "elementFromPoint");
  };
}

async function flushPromises() {
  await new Promise(resolve => setTimeout(resolve, 0));
}

async function waitForRunWorkbench(container: HTMLElement) {
  await vi.waitFor(() => expect(container.querySelector(".wf-instance-detail-workbench")).toBeTruthy(), { timeout: 5_000, interval: 20 });
}

async function waitForText(container: HTMLElement, text: string) {
  await vi.waitFor(() => {
    if (!container.textContent?.includes(text)) {
      throw new Error(`Timed out waiting for text: ${text}. Rendered: ${container.textContent}`);
    }
  }, { timeout: 5_000, interval: 20 });
}

async function waitForEditor(container: HTMLElement) {
  await vi.waitFor(() => {
    if (!container.querySelector(".wf-editor")) {
      throw new Error("Timed out waiting for the workflow editor.");
    }
  }, { timeout: 5_000, interval: 20 });
}

async function waitForButtonByText(container: HTMLElement, text: string) {
  return vi.waitFor(() => {
    const button = buttonByText(container, text);
    if (!button) throw new Error(`Timed out waiting for button: ${text}`);
    return button;
  }, { timeout: 5_000, interval: 20 });
}

async function waitForButtonByLabel(container: HTMLElement, label: string) {
  return vi.waitFor(() => {
    const button = buttonByLabel(container, label);
    if (!button) throw new Error(`Timed out waiting for button: ${label}`);
    return button;
  }, { timeout: 5_000, interval: 20 });
}

// Waits for a CANVAS node containing `text`. waitForText alone is not enough before interacting with
// the canvas: the inspector shows the scope owner as soon as the draft loads, so the activity's name
// can appear in the panel a flush before React Flow commits the node elements.
async function waitForCanvasNode(container: HTMLElement, text: string) {
  return vi.waitFor(() => {
    const node = Array.from(container.querySelectorAll(".wf-canvas .wf-node"))
      .find(candidate => candidate.textContent?.includes(text));
    if (!node) throw new Error(`Timed out waiting for canvas node: ${text}`);
    return node;
  }, { timeout: 5_000, interval: 20 });
}

async function waitForUrlParam(name: string, value: string) {
  for (let attempt = 0; attempt < 20; attempt += 1) {
    await flushPromises();
    if (new URLSearchParams(window.location.search).get(name) === value) return;
  }

  throw new Error(`Timed out waiting for URL parameter: ${name}=${value}`);
}

function folderBrowseCapabilities() {
  const capabilities = capabilityDocument();
  capabilities.capabilities[0].links.push({ rel: "workflow-folders", href: "design/workflows/folders" }, { rel: "workflow-definitions-page", href: "design/workflows/definition-pages" });
  return capabilities;
}

function withRunCancellation(document: ReturnType<typeof capabilityDocument>) {
  const runtime = document.capabilities.find(capability => capability.id === "elsa.api.runtime")!;
  (runtime.links as Array<{ rel: string; href: string; templated?: boolean }>).push(
    { rel: "workflow-instance-cancel", href: "runtime/workflows/instances/{workflowExecutionId}/cancel", templated: true });
  return document;
}
