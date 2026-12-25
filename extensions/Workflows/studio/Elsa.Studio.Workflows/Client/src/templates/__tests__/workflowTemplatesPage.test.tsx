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
  const props = { context: {}, ai: {}, navigate: vi.fn() } as unknown as Parameters<typeof WorkflowTemplatesPage>[0];
  flushSync(() => root.render(<QueryClientProvider client={new QueryClient()}><WorkflowTemplatesPage {...props} /></QueryClientProvider>));
  await vi.waitFor(() => expect(host.textContent).toContain("1 template"));
});
afterEach(() => { flushSync(() => root.unmount()); host.remove(); });

it("hides the templates once the user may no longer see them", async () => {
  vi.mocked(listWorkflowTemplates).mockRejectedValue(new StudioHttpError(403, "Forbidden"));
  click("Refresh templates");
  await vi.waitFor(() => expect(host.textContent).toContain("You don't have permission to view this list."));
  expect(host.textContent).not.toContain("Order starter");
  expect(button("New template").disabled).toBe(true);
});

it("names the template that could not be deleted and keeps it", async () => {
  vi.mocked(deleteWorkflowTemplate).mockRejectedValue(new Error("The store is offline."));
  click("Actions for Order starter");
  flushSync(() => [...document.querySelectorAll<HTMLElement>('[role="menuitem"]')].find(item => item.textContent === "Delete")!.click());
  await vi.waitFor(() => expect(host.textContent).toContain("“Order starter” could not be deleted. The store is offline."));
  expect(host.textContent).toContain("1 template");
});
