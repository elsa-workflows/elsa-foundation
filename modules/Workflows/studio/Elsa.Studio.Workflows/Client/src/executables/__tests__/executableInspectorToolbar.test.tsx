import { describe, expect, it, onTestFinished, vi } from "vitest";
import { definition, renderRegisteredRoute, response } from "../../__tests__/routeRenderingHelpers";

const auth = vi.hoisted(() => ({ permissions: undefined as string[] | undefined }));
vi.mock("@elsa-workflows/studio-sdk", async () => {
  const sdk = await vi.importActual<typeof import("@elsa-workflows/studio-sdk")>("@elsa-workflows/studio-sdk");
  return { ...sdk, useMay: () => (permission: string) => sdk.sessionMay(auth.permissions && { ...sdk.anonymousAuthSession, status: "authenticated", permissions: auth.permissions }, permission) };
});

describe("Executable Inspector toolbar", () => {
  it("offers a reader of executables neither a run nor the definition", async () => {
    auth.permissions = ["workflows/runtime:read"];
    onTestFinished(() => { auth.permissions = undefined; });
    vi.stubGlobal("fetch", vi.fn(async (input: RequestInfo | URL) => String(input).endsWith("/executables/artifact-1")
      ? response(executableDetail()) : String(input).includes("/activities") ? response({ activities: [] }) : response(null, 404)));
    const { container, unmount } = await renderRegisteredRoute("/workflows/executables/artifact-1");
    await vi.waitFor(() => expect(container.textContent).toContain("sha256:abc"), { timeout: 5_000 });
    expect(toolbarButton(container, "Run")).toBeNull();
    expect(toolbarButton(container, "Open source definition")).toBeNull();
    await unmount();
  });

  it.each([200, 500])("keeps the refreshed executable when an older response returns %s", async status => {
    let finishFirst!: (response: Response) => void;
    const first = new Promise<Response>(resolve => { finishFirst = resolve; });
    let requests = 0;
    vi.stubGlobal("fetch", vi.fn(async (input: RequestInfo | URL) => {
      const url = String(input);
      if (url.endsWith("/executables/artifact-1")) {
        requests++;
        return requests === 1 ? first : response({ ...executableDetail(), artifactHash: "sha256:current" });
      }
      if (url.includes("/activities")) return response({ activities: [] });
      return response(null, 404);
    }));
    const { container, unmount } = await renderRegisteredRoute("/workflows/executables/artifact-1");
    // The registered inspector route is lazy; wait for its toolbar before judging request ordering.
    await vi.waitFor(() => expect(refreshButton(container)).not.toBeNull(), { timeout: 5_000 });
    // The first read waits for the route's whole initial load, which a busy machine stretches past the default second.
    await vi.waitFor(() => expect(requests).toBe(1), { timeout: 5_000 });
    refreshButton(container)!.click();
    await vi.waitFor(() => expect(container.textContent).toContain("sha256:current"));
    finishFirst(response(executableDetail(), status));
    await new Promise(resolve => setTimeout(resolve, 0));
    expect(container.textContent).toContain("sha256:current");
    expect(container.textContent).not.toContain("sha256:abc");
    expect(container.querySelector("time")?.dateTime).toBe(executableDetail().createdAt);
    await unmount();
  });

  it("looks a definition up again on Refresh, with its buttons in place but off until the executable is in", async () => {
    let definitionReads = 0;
    let held = Promise.resolve();
    vi.stubGlobal("fetch", vi.fn(async (input: RequestInfo | URL) => {
      const url = String(input);
      if (url.endsWith("/executables/artifact-1")) { await held; return response(executableDetail()); }
      if (url.includes("/activities")) return response({ activities: [] });
      if (url.includes("/definitions/definition-1")) return ++definitionReads === 1
        ? response(null, 500) : response({ definition: definition(), draft: null, versions: [] });
      return response(null, 404);
    }));
    const { container, unmount } = await renderRegisteredRoute("/workflows/executables/artifact-1");
    await vi.waitFor(() => expect(toolbarButton(container, "Open source definition")?.title).toContain("could not be loaded"), { timeout: 5_000 });
    expect(toolbarButton(container, "Run")!.disabled).toBe(false);

    let release!: () => void; held = new Promise(resolve => { release = resolve; });
    refreshButton(container)!.click();
    await vi.waitFor(() => expect(toolbarButton(container, "Run")!.disabled).toBe(true));
    release();
    await vi.waitFor(() => expect(toolbarButton(container, "Open source definition")!.disabled).toBe(false));
    expect(toolbarButton(container, "Run")!.disabled).toBe(false);
    await unmount();
  });

  it("renders Run as the filled primary StudioButton, quiet return navigation and default actions", async () => {
    vi.stubGlobal("ResizeObserver", class {
      observe() {}
      unobserve() {}
      disconnect() {}
    });
    vi.stubGlobal("fetch", vi.fn(async (input: RequestInfo | URL) => {
      const url = String(input);
      if (url.includes("/executables/artifact-1")) return response(executableDetail());
      if (url.includes("/activities")) return response({
        activities: [{
          activityVersionId: "write-line-v1",
          activityTypeKey: "Elsa.WriteLine",
          version: "1.0.0",
          category: "Primitives",
          displayName: "Write Line",
          description: null,
          executionType: "Action",
          inputs: [],
          outputs: [],
          designFacets: []
        }]
      });
      if (url.includes("/definitions/definition-1")) return response({ definition: definition(), draft: null, versions: [] });
      return response(null, 404);
    }));

    const { container, unmount } = await renderRegisteredRoute("/workflows/executables/artifact-1", api => {
      api.assistant.promptActions.add({
        id: "assistant.workflows.explain-executable",
        label: "Explain executable",
        placement: "selection",
        contextKind: "workflow-executable",
        createPrompt: context => ({ message: "Explain", mode: "enqueue", attachments: [], context } as never)
      });
    });

    await vi.waitFor(() => {
      if (!toolbarButton(container, "Run")) throw new Error("Timed out waiting for Run");
    });

    const returnLink = container.querySelector<HTMLAnchorElement>(".wf-executable-toolbar nav[aria-label='Breadcrumb'] a");
    expect(returnLink?.textContent).toBe("Executables");
    expect(returnLink?.getAttribute("href")).toBe("/workflows/executables");

    const labels = ["Run", "Explain", "Open source definition"];
    for (const label of labels) {
      const button = toolbarButton(container, label);
      expect(button, label).toBeTruthy();
      expect(button?.classList.contains("studio-button"), label).toBe(true);
    }

    expect(toolbarButton(container, "Run")?.getAttribute("data-variant")).toBe("primary");
    for (const label of ["Explain", "Open source definition"]) {
      expect(toolbarButton(container, label)?.getAttribute("data-variant")).toBe("default");
    }
    expect(refreshButton(container)).not.toBeNull();

    expect(container.querySelectorAll(".wf-instance-inspector .wf-panel-tab-list button")).toHaveLength(3);
    expect(container.querySelector(".wf-instance-inspector .wf-panel-action-button")).toBeTruthy();
    expect(container.querySelector(".wf-instance-inspector [role='tab'][aria-selected='true']")?.textContent).toContain("Identity");

    await unmount();
  });
});

function refreshButton(container: HTMLElement) {
  return container.querySelector<HTMLButtonElement>('.wf-executable-toolbar button[aria-label="Refresh executable"]');
}

function toolbarButton(container: HTMLElement, text: string) {
  return [...container.querySelectorAll<HTMLButtonElement>(".wf-executable-toolbar button")]
    .find(button => button.textContent?.replace(/\s+/g, " ").trim().includes(text)) ?? null;
}

function executableDetail() {
  return {
    artifactId: "artifact-1",
    artifactHash: "sha256:abc",
    createdAt: "2026-06-18T01:00:00Z",
    rootActivityType: "Elsa.WriteLine",
    rootActivityVersion: "1.0.0",
    nodeCount: 1,
    rootActivity: {
      executableNodeId: "exec-write-line-1",
      authoredActivityId: "write-line-1",
      activityType: "Elsa.WriteLine",
      activityTypeVersion: "1.0.0",
      structureKind: null,
      inputBindings: [],
      childSlots: []
    },
    chosenReference: { sourceReferenceId: "ref-1", selection: "newest-live", layout: [] },
    references: [{
      sourceReferenceId: "ref-1",
      artifactId: "artifact-1",
      sourceKind: "definition",
      sourceId: "definition-1",
      sourceVersion: "1.0.0",
      definitionId: "definition-1",
      definitionVersionId: "version-1",
      artifactVersion: "1.0.0",
      createdAt: "2026-06-18T01:00:00Z",
      publishedAt: "2026-06-18T01:10:00Z",
      scope: "Published",
      expiresAt: null,
      deletedAt: null,
      deletedReason: null
    }]
  };
}
