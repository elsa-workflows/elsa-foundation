import { useEffect } from "react";
import { flushSync } from "react-dom";
import { createRoot, type Root } from "react-dom/client";
import { afterEach, beforeEach, expect, it, vi } from "vitest";
import type { StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import type { DraftValidationError, WorkflowDraft } from "../../workflow-model/workflowTypes";
import { combineValidationErrors } from "../draftValidation";
import { ValidationPanel } from "../../editor/editorPanels";
import { useWorkflowDocument } from "../../editor/workflowDocument";
import { useWorkflowPersistence } from "../../editor/useWorkflowPersistence";
import { useDraftValidations } from "../useDraftValidations";

const api = vi.hoisted(() => ({ save: vi.fn(), validations: vi.fn() }));
vi.mock("../../workflow-model/workflowDesignApi", () => ({ updateDraft: api.save }));
vi.mock("../draftValidationsApi", () => ({ getDraftValidations: api.validations }));
const context = { baseUrl: "https://backend.example" } as StudioEndpointContext;
const missingRecipient = { type: "InputOutput/MissingRequired", path: "send-invoice/inputs/Recipient", message: 'Required input "Recipient" on Send Invoice is empty.' };
const initial: WorkflowDraft = {
  id: "draft-1", definitionId: "definition-1", layout: [], validationErrors: [missingRecipient],
  state: { rootActivity: { nodeId: "root", activityVersionId: "sequence-v1", inputs: [], outputs: [], structure: {
    kind: "Sequence", schemaVersion: "1", payload: { activities: [{ nodeId: "send-invoice", activityVersionId: "send-invoice-v1", inputs: [], outputs: [] }] }
  } } }
};
const serverErrors: DraftValidationError[] = [{ code: missingRecipient.type, nodeId: "send-invoice", member: "inputs/Recipient", message: missingRecipient.message }];
let root: Root, container: HTMLDivElement;
let document: ReturnType<typeof useWorkflowDocument>;
let persistence: ReturnType<typeof useWorkflowPersistence>;
let saved: WorkflowDraft;
const noop = () => {};

function Probe() {
  document = useWorkflowDocument();
  persistence = useWorkflowPersistence({ context, draft: document.state.draft, editDraft: document.editDraft, setError: noop, setStatus: noop });
  const { markSaved } = persistence;
  const { loadDraft } = document;
  useEffect(() => { markSaved(initial); loadDraft(initial); }, [loadDraft, markSaved]);
  const validations = useDraftValidations({ context, draft: document.state.draft, persistedDraft: persistence.persistedDraft });
  const draft = document.state.draft;
  return draft ? <ValidationPanel
    draft={draft}
    errors={combineValidationErrors({ draftErrors: draft.validationErrors, serverErrors: validations.errors })}
    onRepair={noop}
    pending={validations.status === "loading"}
    unavailable={validations.status === "unavailable" || validations.status === "error"}
  /> : null;
}

async function settle() { await vi.advanceTimersByTimeAsync(0); flushSync(() => root.render(<Probe />)); }
async function advance(milliseconds: number) { await vi.advanceTimersByTimeAsync(milliseconds); await settle(); }
function removeSendInvoice() {
  flushSync(() => document.editDraft(({ draft }) => ({ ...draft!, state: { ...draft!.state, rootActivity: { ...draft!.state.rootActivity!, structure: {
    kind: "Sequence", schemaVersion: "1", payload: { activities: [] }
  } } } })));
}

beforeEach(async () => {
  vi.useFakeTimers(); vi.resetAllMocks(); saved = initial;
  api.validations.mockImplementation(async () => {
    const activities = saved.state.rootActivity?.structure?.payload.activities;
    return Array.isArray(activities) && activities.length ? serverErrors : [];
  });
  api.save.mockImplementation(async (_context, draft: WorkflowDraft) => (saved = { ...draft, validationErrors: [] }));
  container = window.document.createElement("div"); window.document.body.append(container); root = createRoot(container);
  flushSync(() => root.render(<Probe />)); await settle(); await advance(600); await settle();
  expect(container.querySelector<HTMLButtonElement>(".wf-validation-toggle")?.getAttribute("aria-expanded")).toBe("false");
  flushSync(() => container.querySelector<HTMLButtonElement>(".wf-validation-toggle")!.click());
  expect(container.textContent).toContain(missingRecipient.message);
  api.validations.mockClear();
});
afterEach(() => { flushSync(() => root.unmount()); container.remove(); vi.useRealTimers(); });

it("revalidates after autosave, never reading the old persisted activity during the validation debounce", async () => {
  removeSendInvoice();
  await advance(600); await settle();
  expect(api.validations).not.toHaveBeenCalled();
  await advance(600); await settle();
  await advance(600); await settle();
  expect(api.save).toHaveBeenCalledTimes(1);
  expect(api.validations).toHaveBeenCalledTimes(1);
  expect(container.textContent).not.toContain(missingRecipient.message);
  expect(container.textContent).toContain("No validation issues found");
});

it("waits for a slow save to complete before validating the removed activity", async () => {
  let finish!: (draft: WorkflowDraft) => void;
  api.save.mockImplementation((_context, _draft: WorkflowDraft) => new Promise<WorkflowDraft>(resolve => {
    finish = result => { saved = result; resolve(result); };
  }));
  removeSendInvoice();
  await advance(2000); await settle();
  expect(api.save).toHaveBeenCalledTimes(1);
  expect(api.validations).not.toHaveBeenCalled();
  finish({ ...document.state.draft!, validationErrors: [] }); await settle();
  await advance(600); await settle();
  expect(api.validations).toHaveBeenCalledTimes(1);
  expect(container.textContent).not.toContain(missingRecipient.message);
});

it("removes the deleted activity diagnostic once autosave and validation settle", async () => {
  removeSendInvoice();
  await advance(1200); await settle();
  await advance(600); await settle();
  expect(api.save).toHaveBeenCalledTimes(1);
  expect(container.textContent).not.toContain(missingRecipient.message);
  expect(container.textContent).toContain("No validation issues found");
});

it("revalidates a manual save when autosave is disabled", async () => {
  flushSync(() => persistence.setAutosaveEnabled(false));
  removeSendInvoice(); await advance(2000);
  expect(api.validations).not.toHaveBeenCalled();
  expect(api.save).not.toHaveBeenCalled();
  await persistence.saveDraft(document.state.draft!, "Saved"); await settle();
  await advance(600);
  expect(api.validations).toHaveBeenCalledTimes(1);
  expect(container.textContent).not.toContain(missingRecipient.message);
});
