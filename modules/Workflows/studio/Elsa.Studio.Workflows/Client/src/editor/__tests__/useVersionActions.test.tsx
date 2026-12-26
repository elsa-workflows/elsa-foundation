import { useState } from "react";
import { StudioHttpError, type StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { createRoot, type Root } from "react-dom/client";
import { flushSync } from "react-dom";
import { afterEach, beforeEach, expect, it, vi, type MockInstance } from "vitest";
import * as designApi from "../../workflow-model/workflowDesignApi";
import type { WorkflowDraft } from "../../workflow-model/workflowTypes";
import { setDialogs } from "../../shared/dialogs";
import { setNotifications } from "../../shared/notifications";
import { useVersionActions } from "../useVersionActions";
import { useWorkflowPersistence } from "../useWorkflowPersistence";

const context = { baseUrl: "https://server.example", http: {} } as unknown as StudioEndpointContext;
const old = { id: "v-1", version: "1.0.0", createdAt: "2026-06-01T00:00:00Z" };
const draftOf = (content: string) => ({ id: "draft-1", definitionId: "d-1", state: { content }, layout: [], validationErrors: [] }) as unknown as WorkflowDraft;
const contentOf = (draft: WorkflowDraft | null) => (draft?.state as unknown as { content: string }).content;
const draftHasChanges = () => new StudioHttpError(409, "Conflict", null, { errorCode: "draft-has-changes" });
const confirm = vi.fn();
const notify = vi.fn();
const setError = vi.fn();
const setOperation = vi.fn();
let stored: WorkflowDraft;
let beforeReload: () => void;
let loads: number;
let editor: { shown: WorkflowDraft; edit(content: string): void; saveState: string; remove(): Promise<string> };
let restoreVersion: MockInstance<typeof designApi.restoreWorkflowVersion>;
let promote: MockInstance<typeof designApi.promoteDraft>;
let root: Root;
let host: HTMLElement;

beforeEach(async () => {
  stored = draftOf("latest");
  beforeReload = () => {};
  loads = 0;
  setDialogs({ confirm } as never);
  setNotifications({ notify } as never);
  vi.spyOn(designApi, "supportsWorkflowVersionChanges").mockResolvedValue(true);
  vi.spyOn(designApi, "updateDraft").mockImplementation(async (_context, draft) => stored = { ...draft });
  restoreVersion = vi.spyOn(designApi, "restoreWorkflowVersion").mockImplementation(async () => {
    stored = draftOf("old");
    return { ...old, id: "v-4", version: "4.0.0" };
  });
  promote = vi.spyOn(designApi, "promoteDraft").mockResolvedValue({} as never);
  host = document.body.appendChild(document.createElement("div"));
  root = createRoot(host);
  flushSync(() => root.render(<QueryClientProvider client={new QueryClient()}><Editor /></QueryClientProvider>));
  await vi.waitFor(() => expect(button("Restore")).toBeDefined());
});

afterEach(() => {
  flushSync(() => root.unmount());
  host.remove();
  vi.restoreAllMocks();
  vi.clearAllMocks();
});

/** The editor's own persistence, with a loader that treats the draft like the real one. */
function Editor() {
  const [draft, setDraft] = useState(stored);
  const persistence = useWorkflowPersistence({ context, draft, editDraft: recipe => setDraft(current => recipe({ draft: current } as never) ?? current) });
  const { markSaved } = persistence;
  useState(() => markSaved(stored));
  const { actions, dialog } = useVersionActions({
    context, enabled: true, busy: false, draftId: draft.id, setOperation, setError, ...persistence,
    reload: async ({ shouldLoadDraft }) => {
      beforeReload();
      if (!shouldLoadDraft(stored)) return;
      loads++;
      markSaved(stored);
      setDraft(stored);
    }
  });
  editor = { shown: draft, edit: content => flushSync(() => setDraft(draftOf(content))), saveState: persistence.saveState.state, remove: () => actions!.remove(old) };
  return <>{actions ? <button onClick={() => void actions.restore(old)}>Restore</button> : null}{dialog}</>;
}

const button = (label: string) => [...document.querySelectorAll("button")].find(item => item.textContent === label)!;
const finished = () => vi.waitFor(() => expect(setOperation).toHaveBeenLastCalledWith("idle"));
/** What the author sees is what the server has. */
const inStep = () => vi.waitFor(() => {
  expect(editor.saveState).toBe("saved");
  expect(contentOf(stored)).toBe(contentOf(editor.shown));
}, { timeout: 5000 });

it("saves pending edits, restores the version and shows the old content", async () => {
  editor.edit("edited");
  button("Restore").click();
  await finished();
  expect(designApi.updateDraft).toHaveBeenCalledTimes(1);
  expect(restoreVersion).toHaveBeenCalledWith(context, "v-1", false);
  await inStep();
  expect(contentOf(editor.shown)).toBe("old");
  expect(notify).toHaveBeenCalledWith(expect.objectContaining({ title: "Version 1.0.0 restored as version 4.0.0" }));
});

it("keeps and saves edits that the author made while the version was restored", async () => {
  beforeReload = () => editor.edit("newer");
  button("Restore").click();
  await finished();
  await inStep();
  expect(contentOf(editor.shown)).toBe("newer");
});

it("saves what it shows when the restored draft could not be loaded", async () => {
  beforeReload = () => { throw new Error("The catalog is not available."); };
  button("Restore").click();
  await finished();
  expect(setError).toHaveBeenLastCalledWith(expect.objectContaining({
    message: "Version 1.0.0 restored as version 4.0.0, but the editor could not refresh and still shows the draft from before. The catalog is not available."
  }));
  expect(notify).not.toHaveBeenCalled();
  await inStep();
  expect(contentOf(editor.shown)).toBe("latest");
});

it("saves the draft as a version first when the author wants to keep its changes", async () => {
  restoreVersion.mockRejectedValueOnce(draftHasChanges());
  button("Restore").click();
  await vi.waitFor(() => expect(document.querySelector("[role='alertdialog']")?.textContent).toContain("Restoring version 1.0.0 replaces your draft."));
  expect(loads, "Nothing changed yet, so the draft keeps its undo history").toBe(0);

  button("Save and restore").click();
  await vi.waitFor(() => expect(contentOf(editor.shown)).toBe("old"));
  expect(promote).toHaveBeenCalledWith(context, "draft-1");
  expect(promote.mock.invocationCallOrder[0]).toBeLessThan(restoreVersion.mock.invocationCallOrder[1]);
  expect(restoreVersion).toHaveBeenLastCalledWith(context, "v-1", false);
  expect(document.querySelector("[role='alertdialog']")).toBeNull();
});

it("replaces the draft only when the author says so", async () => {
  restoreVersion.mockRejectedValueOnce(draftHasChanges());
  button("Restore").click();
  await vi.waitFor(() => expect(button("Discard and restore")).toBeDefined());
  button("Discard and restore").click();
  await vi.waitFor(() => expect(restoreVersion).toHaveBeenLastCalledWith(context, "v-1", true));
  expect(promote).not.toHaveBeenCalled();
});

it("shows the old content and the reason when the server refuses it as a version", async () => {
  restoreVersion.mockImplementationOnce(async () => {
    stored = draftOf("old");
    throw new StudioHttpError(422, "The draft is not valid.");
  });
  button("Restore").click();
  await finished();
  expect(contentOf(editor.shown)).toBe("old");
  expect(setError).toHaveBeenLastCalledWith(expect.objectContaining({ message: "The draft is not valid." }));
  expect(notify).not.toHaveBeenCalled();
});

it("leaves the draft and its undo history alone when the version is gone", async () => {
  restoreVersion.mockRejectedValueOnce(new StudioHttpError(404, "Entity cannot be found"));
  button("Restore").click();
  await finished();
  expect(loads).toBe(0);
  expect(setError).toHaveBeenLastCalledWith("Version 1.0.0 no longer exists.");
});

it("deletes a version after a confirmation, and leaves the draft alone", async () => {
  const remove = vi.spyOn(designApi, "deleteWorkflowVersion").mockResolvedValue();
  confirm.mockResolvedValueOnce(false);
  expect(await editor.remove()).toBe("kept");
  expect(confirm).toHaveBeenCalledWith(expect.objectContaining({ title: "Delete version 1.0.0?", tone: "danger" }));
  expect(remove).not.toHaveBeenCalled();

  confirm.mockResolvedValueOnce(true);
  expect(await editor.remove()).toBe("gone");
  expect(remove).toHaveBeenCalledWith(context, "v-1");
  expect(loads).toBe(0);
});

it("gives the server's reason when a version is still in use", async () => {
  vi.spyOn(designApi, "deleteWorkflowVersion").mockRejectedValue(new StudioHttpError(409, "Version 1.0.0 has runs that are not finished."));
  confirm.mockResolvedValueOnce(true);
  expect(await editor.remove()).toBe("kept");
  expect(setError).toHaveBeenLastCalledWith(expect.objectContaining({ message: "Version 1.0.0 has runs that are not finished." }));
});

it("counts a version that someone else already deleted as deleted", async () => {
  vi.spyOn(designApi, "deleteWorkflowVersion").mockRejectedValue(new StudioHttpError(404, "Entity cannot be found"));
  const refreshed = vi.fn();
  beforeReload = refreshed;
  confirm.mockResolvedValueOnce(true);
  expect(await editor.remove()).toBe("gone");
  expect(refreshed).toHaveBeenCalled();
});
