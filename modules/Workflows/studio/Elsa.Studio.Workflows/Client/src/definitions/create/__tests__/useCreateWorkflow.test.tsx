import React from "react";
import { flushSync } from "react-dom";
import { createRoot, type Root } from "react-dom/client";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { createAssistantRegistry, StudioWorkspaceTabProvider, type StudioEndpointContext, type StudioAssistantClientExecutionResult, type StudioAssistantPreparedInvocation, type StudioAssistantRegistry, type StudioWorkspaceTabHandle } from "@elsa-workflows/studio-sdk";
import { afterEach, expect, it, vi } from "vitest";
import { flowchartActivity } from "../../../__tests__/fixtures/workflowCatalog";
import { clearApiCapabilityCache } from "../../../shared/capabilities";
import { registerWorkflowAssistant, type WorkflowAssistantController } from "../../../assistant/workflowAssistant";
import { useCreateWorkflow } from "../useCreateWorkflow";

let mounted: { root: Root; container: HTMLDivElement } | null = null;

afterEach(() => {
  clearApiCapabilityCache();
  vi.restoreAllMocks();
  if (mounted) {
    flushSync(() => mounted!.root.unmount());
    mounted.container.remove();
    mounted = null;
  }
});

it("discloses the saved templates its create dialog offers, so an assistant prefill can choose one (spec 1193 FR-023)", async () => {
  const template = { id: "template-1", name: "Approval", description: "Two steps", revision: "t-r3", createdAt: "2026-01-01T00:00:00Z", lastModifiedAt: "2026-01-01T00:00:00Z",
    content: { state: { variables: [], inputs: [], outputs: [], rootActivity: { nodeId: "root", activityVersionId: flowchartActivity().activityVersionId, inputs: [], outputs: [] } },
      layout: [], activityPresentation: [] } };
  const getJson = vi.fn(async (url: string) => url === "/capabilities"
    ? { capabilities: [{ ...definitionCapabilities.capabilities[0], links: [...definitionCapabilities.capabilities[0].links, { rel: "workflow-templates", href: "design/workflows/templates" }] }, activityCapability] }
    : url.endsWith("design/workflows/templates") ? [template] : routeJson(url));
  const assistantRegistry = createAssistantRegistry();
  const assistant = registerWorkflowAssistant(assistantRegistry);
  const container = render(context(getJson), vi.fn(), assistant);
  click(container.querySelector<HTMLButtonElement>("button[aria-label='New workflow']")!);
  await vi.waitFor(() => {
    const dialog = [...assistant.library!.snapshots].find(([key]) => key.startsWith("workflows.create-dialog:"))?.[1];
    expect((dialog?.content as { templates?: Array<{ id: string; revision: string }> } | undefined)?.templates).toEqual([
      { id: "template-1", name: "Approval", description: "Two steps", revision: "t-r3" }]);
  }, { timeout: 5_000, interval: 20 });
});

it("discloses the open create dialog only once it has read the templates it offers (spec 1193 FR-023)", async () => {
  const template = { id: "template-1", name: "Approval", description: "Two steps", revision: "t-r3", createdAt: "2026-01-01T00:00:00Z", lastModifiedAt: "2026-01-01T00:00:00Z",
    content: { state: { variables: [], inputs: [], outputs: [], rootActivity: { nodeId: "root", activityVersionId: flowchartActivity().activityVersionId, inputs: [], outputs: [] } },
      layout: [], activityPresentation: [] } };
  let releaseTemplates!: () => void;
  const templatesRead = new Promise<void>(resolve => { releaseTemplates = resolve; });
  const getJson = vi.fn(async (url: string) => {
    if (url === "/capabilities") return { capabilities: [{ ...definitionCapabilities.capabilities[0], links: [...definitionCapabilities.capabilities[0].links, { rel: "workflow-templates", href: "design/workflows/templates" }] }, activityCapability] };
    if (url.endsWith("design/workflows/templates")) { await templatesRead; return [template]; }
    return routeJson(url);
  });
  const assistantRegistry = createAssistantRegistry();
  const assistant = registerWorkflowAssistant(assistantRegistry);
  const container = render(context(getJson), vi.fn(), assistant);
  const dialog = () => [...assistant.library!.snapshots].find(([key]) => key.startsWith("workflows.create-dialog:"))?.[1];
  click(container.querySelector<HTMLButtonElement>("button[aria-label='New workflow']")!);
  await vi.waitFor(() => expect(getJson.mock.calls.some(([url]) => String(url).endsWith("design/workflows/templates"))).toBe(true), { timeout: 5_000, interval: 20 });
  await settle();
  expect(nameInput()).not.toBeNull();
  // The dialog is open but its offered templates are not read yet: a context now would be one about to change.
  expect(dialog()).toBeUndefined();
  const picker = () => createDialog()!.querySelector('select[aria-label="Starting point"]')!;
  expect(picker().getAttribute("aria-busy")).toBe("true");
  releaseTemplates();
  await vi.waitFor(() => expect((dialog()?.content as { templates?: unknown[] } | undefined)?.templates).toHaveLength(1), { timeout: 5_000, interval: 20 });
  expect(picker().getAttribute("aria-busy")).toBe("false");
  const disclosed = dialog()!;
  await settle();
  expect(dialog()!.target!.revision).toBe(disclosed.target!.revision);
});

it("never settles the create dialog on a template read that failed for a catalog still loading (spec 1193 FR-023)", async () => {
  let releaseCatalog!: () => void;
  const catalogRead = new Promise<void>(resolve => { releaseCatalog = resolve; });
  let templateReads = 0;
  const getJson = vi.fn(async (url: string) => {
    if (url === "/capabilities") return templateCapabilities();
    if (url.endsWith("design/workflows/templates")) { if (templateReads++ === 0) throw new Error("transient"); return [savedTemplate("t-r3")]; }
    if (url.endsWith("design/activities/catalog")) { await catalogRead; return routeJson(url); }
    return routeJson(url);
  });
  const assistantRegistry = createAssistantRegistry();
  const assistant = registerWorkflowAssistant(assistantRegistry);
  const disclosed = recordDialogDisclosures(assistant);
  const container = render(context(getJson), vi.fn(), assistant);
  click(container.querySelector<HTMLButtonElement>("button[aria-label='New workflow']")!);
  await vi.waitFor(() => expect(templateReads).toBe(1), { timeout: 5_000, interval: 20 });
  await settle();
  releaseCatalog();
  await vi.waitFor(() => expect(disclosed.at(-1)).toEqual(["template-1"]), { timeout: 5_000, interval: 20 });
  // Disclosed once, with the read that followed the failure; the failure's notice did not outlive it.
  expect(disclosed).toEqual([["template-1"]]);
  expect(createDialog()!.textContent).not.toContain("Saved templates could not be loaded");
});

it("reopens a closed dialog through an assistant revert with its own fresh catalog and templates, even after an authority reset (spec 1193 FR-023)", async () => {
  let revision = "t-r3";
  const getJson = vi.fn(async (url: string) => url === "/capabilities" ? templateCapabilities() : url.endsWith("design/workflows/templates") ? [savedTemplate(revision)] : routeJson(url));
  const assistantRegistry = createAssistantRegistry();
  const assistant = registerWorkflowAssistant(assistantRegistry);
  const disclosed = recordDialogDisclosures(assistant, true);
  const first = context(getJson);
  const { container, rerender } = renderWithContext(first, assistant);
  click(container.querySelector<HTMLButtonElement>("button[aria-label='New workflow']")!);
  const dialog = () => [...assistant.library!.snapshots].find(([key]) => key.startsWith("workflows.create-dialog:"))?.[1];
  await vi.waitFor(() => expect(dialog()).toBeDefined(), { timeout: 5_000, interval: 20 });
  const snapshot = dialog()!;
  const contract = assistantRegistry.toolContracts.list().find(item => item.id === "workflow_create_dialog_prefill")!;
  const invocation = { invocationId: "i-1", client: snapshot.client, target: snapshot.target, expiresAt: new Date(Date.now() + 60_000).toISOString(),
    arguments: { baseRevision: snapshot.target!.revision, change: { name: "Prefilled" } } } as unknown as StudioAssistantPreparedInvocation;
  let result: StudioAssistantClientExecutionResult | undefined;
  await new Promise<void>(resolve => flushSync(() => { void contract.executeClient!(invocation).then(value => { result = value; resolve(); }); }));
  expect(result!.outcome).toBe("applied");
  // The revert restores the draft before the prefill; with the dialog closed and the authority reset, it reopens it.
  await vi.waitFor(() => expect(nameInput()?.value).toBe("Prefilled"), { timeout: 5_000, interval: 20 });
  flushSync(() => createDialog()!.dispatchEvent(new KeyboardEvent("keydown", { key: "Escape", bubbles: true })));
  await vi.waitFor(() => expect(nameInput()).toBeNull(), { timeout: 5_000, interval: 20 });
  revision = "t-r4";
  rerender(context(getJson));
  await settle();
  disclosed.length = 0;
  const token = (result!.result!.data as { undoToken: string }).undoToken;
  flushSync(() => { expect(assistant.library!.revert!(token)).toBe("Reverted the change on this page."); });
  await vi.waitFor(() => expect(createDialog()?.querySelector('select[aria-label="Starting point"]')?.getAttribute("aria-busy")).toBe("false"), { timeout: 5_000, interval: 20 });
  await vi.waitFor(() => expect(disclosed.at(-1)).toEqual(["template-1@t-r4"]), { timeout: 5_000, interval: 20 });
  // The reopened dialog never published the earlier session's templates.
  expect(disclosed.flat()).not.toContain("template-1@t-r3");
});

it("keeps an open create dialog and its name when its workspace tab goes to the background and returns", async () => {
  const getJson = vi.fn(async (url: string) => routeJson(url));
  const tab = renderInTab(context(getJson), vi.fn());

  click(tab.container.querySelector<HTMLButtonElement>("button[aria-label='New workflow']")!);
  await vi.waitFor(() => expect(nameInput()).not.toBeNull(), { timeout: 5_000, interval: 20 });
  await fill(nameInput()!, "Kept across tabs");

  tab.hide();
  await settle();
  expect(createDialog()?.style.display ?? "none").toBe("none");
  tab.reveal();
  await settle();

  expect(createDialog()).not.toBeNull();
  expect(nameInput()?.value).toBe("Kept across tabs");
});

it("holds opening a definition created while its workspace tab is in the background until the tab returns", async () => {
  const getJson = vi.fn(async (url: string) => routeJson(url));
  let resolveCreate!: (value: unknown) => void;
  const postJson = vi.fn(() => new Promise(resolve => { resolveCreate = resolve; }));
  const onOpen = vi.fn();
  const tab = renderInTab(context(getJson, postJson), onOpen);

  click(tab.container.querySelector<HTMLButtonElement>("button[aria-label='New workflow']")!);
  await vi.waitFor(() => expect(nameInput()).not.toBeNull(), { timeout: 5_000, interval: 20 });
  await fill(nameInput()!, "Created in background");
  await waitFor(() => expect(createButton()?.getAttribute("aria-disabled")).toBe("false"));
  click(createButton()!);
  await waitFor(() => expect(postJson).toHaveBeenCalledTimes(1));

  tab.hide();
  await settle();
  resolveCreate({ definition: { id: "created-definition", name: "Created in background" }, draft: null, versions: [] });
  await settle();

  expect(onOpen).not.toHaveBeenCalled();
  expect(tab.handle.holdWork).toHaveBeenCalled();

  tab.reveal();
  await waitFor(() => expect(onOpen).toHaveBeenCalledTimes(1));
  expect(onOpen).toHaveBeenCalledWith("created-definition");
});

const ai = { promptActions: { list: () => [] }, dispatchPrompt: vi.fn(), onPromptResult: () => () => {} } as unknown as StudioAssistantRegistry;

function Page({ context, onOpen = vi.fn(), assistant }: { context: StudioEndpointContext; onOpen?: (id: string) => void; assistant?: WorkflowAssistantController }) {
  const create = useCreateWorkflow({ context, ai, assistant, folderId: null, onOpen });
  return <><button aria-label="New workflow" onClick={create.open} />{create.dialog}</>;
}

function mount() {
  const container = document.body.appendChild(document.createElement("div"));
  const root = createRoot(container);
  const client = new QueryClient();
  mounted = { root, container };
  return { container, show: (page: React.ReactNode) => flushSync(() => root.render(<QueryClientProvider client={client}>{page}</QueryClientProvider>)) };
}

function render(context: StudioEndpointContext, onOpen: (id: string) => void, assistant?: WorkflowAssistantController) {
  const { container, show } = mount();
  show(<Page context={context} onOpen={onOpen} assistant={assistant} />);
  return container;
}

function renderWithContext(initial: StudioEndpointContext, assistant: WorkflowAssistantController) {
  const { container, show } = mount();
  const rerender = (context: StudioEndpointContext) => show(<Page context={context} assistant={assistant} />);
  rerender(initial);
  return { container, rerender };
}

function renderInTab(context: StudioEndpointContext, onOpen: (id: string) => void) {
  const { container, show } = mount();
  let active = true;
  const handle = {
    id: "tab-1",
    get active() { return active; },
    location: "/workflows/definitions",
    isActive: () => active,
    holdWork: vi.fn(() => () => {}),
    setTitle: vi.fn()
  } satisfies StudioWorkspaceTabHandle;
  const showTab = (visible: boolean) => {
    active = visible;
    show(<React.Activity mode={visible ? "visible" : "hidden"}>
      <StudioWorkspaceTabProvider value={handle}><Page context={context} onOpen={onOpen} /></StudioWorkspaceTabProvider>
    </React.Activity>);
  };
  showTab(true);
  return { container, handle, hide: () => showTab(false), reveal: () => showTab(true) };
}

function routeJson(url: string) {
  if (url === "/capabilities") return { capabilities: [...definitionCapabilities.capabilities, activityCapability] };
  return { activities: [flowchartActivity()] };
}

function createDialog() {
  return document.querySelector<HTMLElement>('form[role="dialog"]');
}

function nameInput() {
  return createDialog()?.querySelector<HTMLInputElement>('input[aria-label="Display name"]') ?? null;
}

function createButton() {
  const dialog = createDialog();
  return [...(dialog?.querySelectorAll<HTMLButtonElement>("button") ?? [])].find(button => button.textContent?.trim() === "Create") ?? null;
}

async function fill(element: HTMLInputElement, value: string) {
  const setter = Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, "value")?.set;
  flushSync(() => {
    setter?.call(element, value);
    element.dispatchEvent(new Event("input", { bubbles: true }));
  });
  await settle();
}

async function settle() {
  for (let i = 0; i < 5; i++) await new Promise(resolve => setTimeout(resolve, 0));
}

function templateCapabilities() {
  return { capabilities: [{ ...definitionCapabilities.capabilities[0], links: [...definitionCapabilities.capabilities[0].links, { rel: "workflow-templates", href: "design/workflows/templates" }] }, activityCapability] };
}

function savedTemplate(revision: string) {
  return { id: "template-1", name: "Approval", description: "Two steps", revision, createdAt: "2026-01-01T00:00:00Z", lastModifiedAt: "2026-01-01T00:00:00Z",
    content: { state: { variables: [], inputs: [], outputs: [], rootActivity: { nodeId: "root", activityVersionId: flowchartActivity().activityVersionId, inputs: [], outputs: [] } },
      layout: [], activityPresentation: [] } };
}

/** Every create-dialog context the page publishes, as its offered template ids (with revisions when asked). */
function recordDialogDisclosures(assistant: WorkflowAssistantController, withRevision = false) {
  const disclosed: string[][] = [];
  const snapshots = assistant.library!.snapshots;
  const set = snapshots.set.bind(snapshots);
  snapshots.set = (key, value) => {
    if (key.startsWith("workflows.create-dialog:"))
      disclosed.push(((value.content as { templates?: Array<{ id: string; revision: string }> }).templates ?? []).map(item => withRevision ? `${item.id}@${item.revision}` : item.id));
    return set(key, value);
  };
  return disclosed;
}

function context(getJson: (url: string) => Promise<unknown>, postJson?: (url: string, body: unknown) => Promise<unknown>): StudioEndpointContext {
  return { baseUrl: "https://studio.test/", http: { getJson, postJson } } as unknown as StudioEndpointContext;
}

function click(element: Element) {
  flushSync(() => element.dispatchEvent(new MouseEvent("click", { bubbles: true })));
}

async function waitFor(assertion: () => void) {
  let lastError: unknown;
  for (let attempt = 0; attempt < 40; attempt++) {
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

const definitionCapabilities = {
  capabilities: [{
    id: "elsa.api.workflow-design",
    contractVersion: "1",
    links: [{ rel: "workflow-definitions", href: "design/workflows/definitions" }]
  }]
};

const activityCapability = {
  id: "elsa.api.activity-design",
  contractVersion: "1",
  links: [{ rel: "activity-catalog", href: "design/activities/catalog" }]
};

