import { flushSync } from "react-dom";
import { createRoot, type Root } from "react-dom/client";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { afterEach, beforeEach, expect, it, vi } from "vitest";
import { StudioHttpError, type ElsaStudioModuleApi } from "@elsa-workflows/studio-sdk";
import { listActivities } from "../../activity-definitions/activityDesignApi";
import { setDialogs } from "../../shared/dialogs";
import { WorkflowTemplatesPage } from "../WorkflowTemplatesPage";
import { deleteWorkflowTemplate, listWorkflowTemplates, type WorkflowTemplate } from "../workflowTemplates";

vi.mock("../workflowTemplates", async original => ({ ...await original<typeof import("../workflowTemplates")>(), listWorkflowTemplates: vi.fn(), deleteWorkflowTemplate: vi.fn() }));
vi.mock("../../activity-definitions/activityDesignApi", () => ({ listActivities: vi.fn() }));

const template = { id: "starter", revision: "1", name: "Order starter", createdAt: "2026-12-25", lastModifiedAt: "2026-12-25",
  content: { state: { rootActivity: null, variables: [], inputs: [], outputs: [] }, layout: [], activityPresentation: [] } } as unknown as WorkflowTemplate;
const auth = vi.hoisted(() => ({ permissions: undefined as string[] | undefined }));
vi.mock("@elsa-workflows/studio-sdk", async original => {
  const sdk = await original<typeof import("@elsa-workflows/studio-sdk")>();
  return { ...sdk, useMay: () => (permission: string) => sdk.sessionMay(auth.permissions && { ...sdk.anonymousAuthSession, status: "authenticated", permissions: auth.permissions }, permission) };
});

let host: HTMLDivElement;
let root: Root;
const button = (name: string) => [...document.querySelectorAll<HTMLButtonElement>("button")].find(item => (item.ariaLabel ?? item.textContent) === name)!;
const click = (name: string) => flushSync(() => button(name).click());

beforeEach(async () => {
  vi.mocked(listActivities).mockResolvedValue({ activities: [] } as unknown as Awaited<ReturnType<typeof listActivities>>);
  vi.mocked(listWorkflowTemplates).mockResolvedValue([template]);
  setDialogs({ confirm: async () => true } as unknown as ElsaStudioModuleApi["dialogs"]);
  host = document.body.appendChild(document.createElement("div"));
  root = createRoot(host);
  show();
  await vi.waitFor(() => expect(host.textContent).toContain("1 template"));
});
afterEach(() => { flushSync(() => root.unmount()); host.remove(); auth.permissions = undefined; });

function show() {
  const props = { context: {}, ai: {}, navigate: vi.fn() } as unknown as Parameters<typeof WorkflowTemplatesPage>[0];
  flushSync(() => root.render(<QueryClientProvider client={new QueryClient()}><WorkflowTemplatesPage {...props} /></QueryClientProvider>));
}

it("shows a reader the templates without creating, copying or deleting them", async () => {
  auth.permissions = ["*:read"];
  show();
  await vi.waitFor(() => expect(host.textContent).toContain("1 template"));
  expect(button("New template")).toBeUndefined();
  expect(button("Actions for Order starter")).toBeUndefined();

  vi.mocked(listWorkflowTemplates).mockResolvedValue([]);
  click("Refresh templates");
  await vi.waitFor(() => expect(host.textContent).toContain("Creating a template requires workflow design access."));
});

it("hides the templates once the user may no longer see them, also when the next load fails for another reason", async () => {
  vi.mocked(listWorkflowTemplates).mockRejectedValue(new StudioHttpError(403, "Forbidden"));
  click("Refresh templates");
  await vi.waitFor(() => expect(host.textContent).toContain("You don't have permission to view this list."));
  expect(host.textContent).not.toContain("Order starter");
  expect(button("New template").disabled).toBe(true);
  vi.mocked(listWorkflowTemplates).mockRejectedValue(new Error("The server is offline."));
  click("Try again");
  await vi.waitFor(() => expect(host.textContent).toContain("The server is offline."));
  expect(host.textContent).not.toContain("Order starter");
});

it("doesn't copy a template whose latest content could not be loaded", async () => {
  vi.mocked(listWorkflowTemplates).mockRejectedValue(new Error("The server is offline."));
  click("Refresh templates");
  await vi.waitFor(() => expect(host.textContent).toContain("The server is offline."));
  click("Actions for Order starter");
  const copy = [...document.querySelectorAll<HTMLButtonElement>('[role="menuitem"]')].find(item => item.textContent === "Copy")!;
  expect(copy.disabled || copy.ariaDisabled === "true").toBe(true);
});

it("names the template that could not be deleted and keeps it", async () => {
  vi.mocked(deleteWorkflowTemplate).mockRejectedValue(new Error("The store is offline."));
  click("Actions for Order starter");
  flushSync(() => [...document.querySelectorAll<HTMLElement>('[role="menuitem"]')].find(item => item.textContent === "Delete")!.click());
  await vi.waitFor(() => expect(host.textContent).toContain("“Order starter” could not be deleted. The store is offline."));
  expect(host.textContent).toContain("1 template");
  const search = host.querySelector<HTMLInputElement>("input[type=search]")!;
  Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, "value")!.set!.call(search, "order");
  flushSync(() => search.dispatchEvent(new Event("input", { bubbles: true })));
  expect(host.textContent).not.toContain("could not be deleted");
});
