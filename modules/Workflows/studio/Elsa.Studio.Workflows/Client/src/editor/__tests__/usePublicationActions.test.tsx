import { StudioHttpError, type StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { createRoot, type Root } from "react-dom/client";
import { flushSync } from "react-dom";
import { afterEach, beforeEach, expect, it, vi } from "vitest";
import * as publishingApi from "../../publishing/publishingApi";
import { setDialogs } from "../../shared/dialogs";
import { setNotifications } from "../../shared/notifications";
import { usePublicationActions } from "../usePublicationActions";
import type { WorkflowPublicationStatus } from "../workflowPublicationStatus";

const context = { baseUrl: "https://server.example", http: {} } as unknown as StudioEndpointContext;
const live = (slotName: string) => ({ slotName, versionId: "version-3", artifactId: "artifact-id", sourceReferenceId: "reference-id", version: "3.0.0", revision: 7 });
const confirm = vi.fn();
const notify = vi.fn();
const setError = vi.fn();
const onChanged = vi.fn(async () => {});
let root: Root;
let host: HTMLElement;

beforeEach(() => {
  setDialogs({ confirm } as never);
  setNotifications({ notify } as never);
  confirm.mockResolvedValue(true);
  vi.spyOn(publishingApi, "getPublicationSlotLifecycleSupport").mockResolvedValue({ unpublishReviewed: true, restore: true });
  host = document.body.appendChild(document.createElement("div"));
  root = createRoot(host);
});

afterEach(() => {
  flushSync(() => root.unmount());
  host.remove();
  vi.restoreAllMocks();
  vi.clearAllMocks();
});

function Actions({ status }: { status: WorkflowPublicationStatus }) {
  const items = usePublicationActions({ context, definitionId: "definition-1", enabled: true, busy: false, status, onChanged, setError });
  return <>{items.map(item => "id" in item && <button key={item.id} onClick={() => item.onSelect?.()}>{item.label}</button>)}</>;
}

async function show(status: WorkflowPublicationStatus, labels: string[]) {
  flushSync(() => root.render(<QueryClientProvider client={new QueryClient()}><Actions status={status} /></QueryClientProvider>));
  await vi.waitFor(() => expect([...host.querySelectorAll("button")].map(button => button.textContent)).toEqual(labels));
}

it("unpublishes the live version that the author saw, after a confirmation", async () => {
  const unpublish = vi.spyOn(publishingApi, "unpublishReviewedSlot").mockResolvedValue({});
  await show({ status: "active", slots: [live("default")], formerSlotNames: [] }, ["Unpublish…"]);

  confirm.mockResolvedValueOnce(false);
  host.querySelector("button")!.click();
  await vi.waitFor(() => expect(confirm).toHaveBeenCalledWith(expect.objectContaining({ message: expect.stringContaining("Unpublish version 3.0.0?") })));
  expect(unpublish).not.toHaveBeenCalled();

  host.querySelector("button")!.click();
  await vi.waitFor(() => expect(onChanged).toHaveBeenCalledOnce());
  expect(unpublish).toHaveBeenCalledWith(context, "definition-1", "default", 7);
  expect(notify).toHaveBeenCalledWith(expect.objectContaining({ level: "success", title: "Workflow unpublished" }));
});

it("shows what is live now when someone else changed it first", async () => {
  vi.spyOn(publishingApi, "unpublishReviewedSlot").mockRejectedValue(new StudioHttpError(409, "Conflict", null, { errorCode: "slot_revision_conflict" }));
  await show({ status: "active", slots: [live("default")], formerSlotNames: [] }, ["Unpublish…"]);

  host.querySelector("button")!.click();
  await vi.waitFor(() => expect(onChanged).toHaveBeenCalledOnce());
  expect(setError).toHaveBeenLastCalledWith(expect.stringContaining("Someone else changed what is published"));
  expect(notify).not.toHaveBeenCalled();
});

it("names the slots when the workflow has more than one, and can put each one back", async () => {
  await show({ status: "active", slots: [live("default"), live("canary")], formerSlotNames: ["staging"] },
    ["Unpublish in default…", "Unpublish in canary…", "Undo unpublish in staging"]);
});

it("puts an unpublished version back, and gives the server's reason for a refusal", async () => {
  const restore = vi.spyOn(publishingApi, "restorePublicationSlot").mockRejectedValue(new StudioHttpError(409, "Another workflow uses this endpoint."));
  await show({ status: "empty", formerSlotNames: ["default"] }, ["Undo unpublish"]);

  host.querySelector("button")!.click();
  await vi.waitFor(() => expect(setError).toHaveBeenLastCalledWith(expect.objectContaining({ message: "Another workflow uses this endpoint." })));
  expect(restore).toHaveBeenCalledWith(context, "definition-1", "default");
  expect(notify).not.toHaveBeenCalled();
});

it("offers nothing for a workflow that was never live", async () => {
  await show({ status: "empty", formerSlotNames: [] }, []);
});

it("offers nothing on a server that can't unpublish", async () => {
  const support = vi.mocked(publishingApi.getPublicationSlotLifecycleSupport).mockResolvedValue({ unpublishReviewed: false, restore: false });
  await show({ status: "active", slots: [live("default")], formerSlotNames: [] }, []);
  await vi.waitFor(() => expect(support).toHaveBeenCalledOnce());
  await show({ status: "active", slots: [live("default")], formerSlotNames: [] }, []);
});
