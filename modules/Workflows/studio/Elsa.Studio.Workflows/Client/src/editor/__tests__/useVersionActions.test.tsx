import { StudioHttpError, type StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { createRoot, type Root } from "react-dom/client";
import { flushSync } from "react-dom";
import { afterEach, beforeEach, expect, it, vi, type MockInstance } from "vitest";
import * as designApi from "../../workflow-model/workflowDesignApi";
import { setDialogs } from "../../shared/dialogs";
import { setNotifications } from "../../shared/notifications";
import { useVersionActions } from "../useVersionActions";

const context = { baseUrl: "https://server.example", http: {} } as unknown as StudioEndpointContext;
const old = { id: "v-1", version: "1.0.0", createdAt: "2026-06-01T00:00:00Z" };
const draftHasChanges = () => new StudioHttpError(409, "Conflict", null, { errorCode: "draft-has-changes" });
const calls: string[] = [];
const confirm = vi.fn();
const notify = vi.fn();
const setError = vi.fn();
const setAutosavePaused = vi.fn();
const setOperation = vi.fn();
const flushPendingSave = vi.fn(async () => { calls.push("flush"); });
const hasUnsavedEdits = vi.fn(() => false);
let loadsDraft: boolean | undefined;
const reload = vi.fn(async (options?: { shouldLoadDraft(): boolean }) => { calls.push("reload"); loadsDraft = options?.shouldLoadDraft() ?? true; });
let restoreVersion: MockInstance<typeof designApi.restoreWorkflowVersion>;
let promote: MockInstance<typeof designApi.promoteDraft>;
let root: Root;
let host: HTMLElement;

beforeEach(async () => {
  calls.length = 0;
  loadsDraft = undefined;
  setDialogs({ confirm } as never);
  setNotifications({ notify } as never);
  vi.spyOn(designApi, "supportsWorkflowVersionChanges").mockResolvedValue(true);
  restoreVersion = vi.spyOn(designApi, "restoreWorkflowVersion").mockImplementation(async () => { calls.push("restore"); return { ...old, id: "v-4", version: "4.0.0" }; });
  promote = vi.spyOn(designApi, "promoteDraft").mockImplementation(async () => { calls.push("promote"); return {} as never; });
  host = document.body.appendChild(document.createElement("div"));
  root = createRoot(host);
  flushSync(() => root.render(<QueryClientProvider client={new QueryClient()}><Actions /></QueryClientProvider>));
  await vi.waitFor(() => expect(button("Restore")).toBeDefined());
});

afterEach(() => {
  flushSync(() => root.unmount());
  host.remove();
  vi.restoreAllMocks();
  vi.clearAllMocks();
});

function Actions() {
  const { actions, dialog } = useVersionActions({ context, enabled: true, busy: false, draftId: "draft-1", flushPendingSave, hasUnsavedEdits, reload, setAutosavePaused, setOperation, setError });
  return <>{actions ? <><button onClick={() => actions.restore(old)}>Restore</button><button onClick={() => actions.remove(old)}>Delete</button></> : null}{dialog}</>;
}

const button = (label: string) => [...document.querySelectorAll("button")].find(item => item.textContent === label)!;
const finished = () => vi.waitFor(() => expect(setOperation).toHaveBeenLastCalledWith("idle"));

it("saves pending edits, restores the version and shows the new draft", async () => {
  button("Restore").click();
  await finished();
  expect(calls).toEqual(["flush", "restore", "reload"]);
  expect(restoreVersion).toHaveBeenCalledWith(context, "v-1", false);
  expect(loadsDraft).toBe(true);
  expect(notify).toHaveBeenCalledWith(expect.objectContaining({ title: "Version 1.0.0 restored as version 4.0.0" }));
  expect(setAutosavePaused.mock.calls).toEqual([[true], [false]]);
});

it("keeps edits that the author made while the version was restored", async () => {
  hasUnsavedEdits.mockReturnValueOnce(true);
  button("Restore").click();
  await finished();
  expect(loadsDraft).toBe(false);
});

it("saves the draft as a version first when the author wants to keep its changes", async () => {
  restoreVersion.mockRejectedValueOnce(draftHasChanges());
  button("Restore").click();
  await vi.waitFor(() => expect(document.querySelector("[role='alertdialog']")?.textContent).toContain("Restoring version 1.0.0 replaces your draft."));
  // Nothing changed yet, so the draft keeps its undo history.
  expect(calls).toEqual(["flush"]);

  button("Save and restore").click();
  await vi.waitFor(() => expect(calls).toEqual(["flush", "flush", "promote", "restore", "reload"]));
  expect(promote).toHaveBeenCalledWith(context, "draft-1");
  expect(restoreVersion).toHaveBeenLastCalledWith(context, "v-1", false);
  expect(document.querySelector("[role='alertdialog']")).toBeNull();
});

it("replaces the draft only when the author says so", async () => {
  restoreVersion.mockRejectedValueOnce(draftHasChanges());
  button("Restore").click();
  await vi.waitFor(() => expect(button("Discard changes")).toBeDefined());
  button("Discard changes").click();
  await vi.waitFor(() => expect(restoreVersion).toHaveBeenLastCalledWith(context, "v-1", true));
  expect(promote).not.toHaveBeenCalled();
});

it("shows the old content and the reason when the server refuses it as a version", async () => {
  restoreVersion.mockRejectedValueOnce(new StudioHttpError(422, "The draft is not valid."));
  setError.mockImplementation(error => { if (error) calls.push("error"); });
  button("Restore").click();
  await finished();
  expect(calls).toEqual(["flush", "reload", "error"]);
  expect(setError).toHaveBeenLastCalledWith(expect.objectContaining({ message: "The draft is not valid." }));
  expect(notify).not.toHaveBeenCalled();
});

it("deletes a version after a confirmation, and leaves the draft alone", async () => {
  const remove = vi.spyOn(designApi, "deleteWorkflowVersion").mockResolvedValue();
  confirm.mockResolvedValueOnce(false);
  button("Delete").click();
  await vi.waitFor(() => expect(confirm).toHaveBeenCalledWith(expect.objectContaining({ title: "Delete version 1.0.0?", tone: "danger" })));
  expect(remove).not.toHaveBeenCalled();

  confirm.mockResolvedValueOnce(true);
  button("Delete").click();
  await finished();
  expect(remove).toHaveBeenCalledWith(context, "v-1");
  expect(loadsDraft).toBe(false);
});

it("gives the server's reason when a version is still in use", async () => {
  vi.spyOn(designApi, "deleteWorkflowVersion").mockRejectedValue(new StudioHttpError(409, "Version 1.0.0 has runs that are not finished."));
  confirm.mockResolvedValueOnce(true);
  button("Delete").click();
  await finished();
  expect(setError).toHaveBeenLastCalledWith(expect.objectContaining({ message: "Version 1.0.0 has runs that are not finished." }));
  expect(reload).not.toHaveBeenCalled();
});
