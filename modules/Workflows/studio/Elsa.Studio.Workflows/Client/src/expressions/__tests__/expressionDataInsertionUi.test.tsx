import React, { StrictMode } from "react";
import { flushSync } from "react-dom";
import { createRoot, type Root } from "react-dom/client";
import { afterEach, beforeEach, expect, it, onTestFinished } from "vitest";
import { StudioCodeEditor, javaScriptLanguageAdapter } from "@elsa-workflows/studio-code-editor";
import type { StudioActivityDescriptor, StudioExpressionEditorContribution, StudioExpressionEditorProps } from "@elsa-workflows/studio-sdk";
import { ActivityPropertiesPanel } from "../../activity-properties/ActivityPropertiesPanel";
import type { ActivityDataSelectionHost } from "../activityDataSelection";
import type { ActivityDataContextResult, ActivityDataSourceQuery } from "../activityDataSelectionApi";
import { useWorkflowDocument, type WorkflowDocumentApi } from "../../editor/workflowDocument";
import { useDraftHistory } from "../../editor/useDraftHistory";
import { getDraftContentRevision } from "../../editor/editorHelpers";
import type { WorkflowDraft } from "../../workflow-model/workflowTypes";
import { vi } from "vitest";

// This syntax fixture isolates host glue. Its engine/history are real; installed adapter/evaluator and
// actual adapter→publish→run data have their own owning tests and permanent composed journeys.
function Surface(props: StudioExpressionEditorProps) {
  return <StudioCodeEditor ariaLabel="Insertion expression" profile={props.context.surface === "expanded" ? "expanded" : "compact"}
    document={{ uri: props.context.document!.uri, language: "javascript", value: String(props.value), version: props.context.document!.sourceVersion }}
    languageAdapter={javaScriptLanguageAdapter} sessionKey={`${props.context.editorSessionScope}\u001f${props.context.document!.id}`}
    documentEditing={props.documentEditing} actions={props.actions} readOnly={props.disabled} focusOnMount={props.initialFocus}
    onFocus={props.context.onFocus} onBlur={props.context.onBlur} onExpand={props.onExpand}
    onChange={(document, edit) => props.onChange(document.value, edit)} />;
}
const contribution: StudioExpressionEditorContribution = { id: "fixture.text", supports: context => context.syntax === "JavaScript",
  sourceInsertion: { render: ({ alias, memberPath }) => ({ supported: true, insert: `args.${alias}${memberPath.map(segment => `[${JSON.stringify(segment)}]`).join("")}` }) },
  surfaces: { inline: Surface, expanded: Surface } };
const descriptor: StudioActivityDescriptor = { typeName: "Writer", inputs: [{ name: "Text", referenceKey: "Text", displayName: "Message", typeName: "System.String", isWrapped: true }], outputs: [], ports: [] };
const parameter = { kind: "ActivityResult" as const, producerNodeId: "fetch", projectionKey: "$result", isOptional: false };
let root: Root, container: HTMLDivElement, doc: WorkflowDocumentApi, history: ReturnType<typeof useDraftHistory>;
let ownerContext = {}, readOnly = false, installed = true, changes = 0;
let serverRefusal: ActivityDataContextResult | null = null;
// Member reads are on by default; the member-reads-off tests turn them off (owner decision, 17 Nov).
let memberReads = true;
let saving = false, baseRevision = "base", customerIdHasParts = false;
const rangeRects = Object.getOwnPropertyDescriptor(Range.prototype, "getClientRects");
const rangeBounds = Object.getOwnPropertyDescriptor(Range.prototype, "getBoundingClientRect");
const shape = (scalar: boolean) => ({ state: "known" as const, kind: scalar ? "scalar" as const : "object" as const,
  type: { alias: scalar ? "String" : "Customer", collectionKind: "Single" }, sourceContractRevision: "source", profileRevision: "profile", metadataRevision: "metadata",
  isNullable: false, presence: "required" as const, representation: null, isSensitive: false, isCredential: false, reasonCode: null, members: [], element: null, mapValue: null });
const request = vi.fn(async (_target: unknown, _signal: AbortSignal, _skip: number, query?: ActivityDataSourceQuery): Promise<ActivityDataContextResult> => {
  if (serverRefusal) return serverRefusal;
  const path = [...query?.memberPath ?? []];
  const customerId = customerIdHasParts ? { ...shape(false), members: [{ serializedName: "region", displayName: "Region", shape: shape(true) }] } : shape(true);
  const selected = path.length === 1 ? customerId : shape(path.length > 0);
  const rootShape = path.length ? selected : { ...selected, members: [{ serializedName: "customerId", displayName: "Customer ID", shape: customerId }] };
  return { state: "supported", code: null, documentRevision: getDraftContentRevision(doc.state.draft!), baseRevision, snapshotHash: "hash", contextRevision: "context",
    hasMoreSources: false, memberReadsEnabled: memberReads, expressionParametersEnabled: true, expressionType: "JavaScript",
    target: { displayName: "Message", target: { nodeId: "consumer", inputKey: "Text" }, constraint: null, type: { alias: "String", collectionKind: "Single" } },
    sources: [{ id: "activity:fetch:$result", displayName: "Fetch", activityResultSource: parameter, binding: null, reasonCode: "EarlierProducerRun", availability: "definite",
      parameterSource: parameter, parameterPath: path, type: rootShape.type, shape: rootShape }] };
});
function Harness() {
  doc = useWorkflowDocument();
  history = useDraftHistory({ draft: doc.state.draft, restoreDraft: snapshot => doc.editDraft(() => snapshot), transitions: doc.state.historyTransitions, onTransitionsCaptured: doc.acknowledgeHistoryTransitions });
  const draft = doc.state.draft;
  const host: ActivityDataSelectionHost = { ownerContext, expressionInsertion: true, documentRevision: draft ? getDraftContentRevision(draft) : "", baseRevision, saving,
    requestSources: request, describeActivity: () => ({ label: "Get Customer", outputLabels: {} }), findingsFor: () => [] };
  return draft ? <ActivityPropertiesPanel draftId={draft.id} activity={draft.state.rootActivity!} workflowState={draft.state} descriptor={descriptor}
    descriptorStatus="ready" expressionDescriptorStatus="ready" editors={[]} expressionEditors={installed ? [contribution] : []}
    expressionDescriptors={[{ type: "JavaScript", displayName: "JavaScript", editingMode: "text" }]} visibleVariables={[]} scopeStatus="ready"
    readOnly={readOnly} expressionEditorSessionScope="insertion-ui" activityDataSelection={host} onChange={(node, edit) => {
      changes++;
      doc.editDraft(({ draft: current }) => ({ ...current!, state: { ...current!.state, rootActivity: node } }),
        edit && edit.origin !== "input" ? { before: edit.before, after: edit.after } : undefined);
    }} /> : null;
}
function render() { flushSync(() => root.render(<StrictMode><Harness /></StrictMode>)); }
beforeEach(() => {
  // jsdom has no text geometry; only the missing DOM APIs are supplied, never editor/history behavior.
  if (!rangeRects) Object.defineProperty(Range.prototype, "getClientRects", { configurable: true, value: () => [] });
  if (!rangeBounds) Object.defineProperty(Range.prototype, "getBoundingClientRect", { configurable: true, value: () => new DOMRect() });
  window.dispatchEvent(new Event("elsa:auth-session-started")); ownerContext = {}; readOnly = false; installed = true; changes = 0; serverRefusal = null; memberReads = true; saving = false; baseRevision = "base"; customerIdHasParts = false; request.mockClear();
  container = document.createElement("div"); document.body.append(container); root = createRoot(container); render();
  const draft: WorkflowDraft = { id: "draft", definitionId: "definition", sourceVersionId: null, validationErrors: [], layout: [], state: { variables: [], inputs: [], outputs: [],
    rootActivity: { nodeId: "consumer", activityVersionId: "writer", inputs: [], outputs: [], Text: { typeName: "System.String", expression: { type: "JavaScript", value: "0" } } } } };
  flushSync(() => { history.resetHistory(draft); doc.loadDraft(draft); });
});
afterEach(() => {
  flushSync(() => root.unmount()); container.remove();
  window.dispatchEvent(new CustomEvent("elsa:expression-editor-session-ended", { detail: { scope: "insertion-ui" } }));
  if (!rangeRects) Reflect.deleteProperty(Range.prototype, "getClientRects");
  if (!rangeBounds) Reflect.deleteProperty(Range.prototype, "getBoundingClientRect");
});
function stored() { return (doc.state.draft!.state.rootActivity!.Text as { expression: { value: unknown } }).expression.value; }
const insertButton = () => document.querySelector<HTMLButtonElement>(".wf-expression-insert-data")!;
const content = () => document.querySelector<HTMLElement>(".cm-content")!;
function cursorOffset() {
  const selection = window.getSelection()!;
  const prefix = document.createRange(); prefix.selectNodeContents(content());
  prefix.setEnd(selection.anchorNode!, selection.anchorOffset);
  return prefix.toString().length;
}
function click(element: HTMLElement) { flushSync(() => element.click()); }
function key(element: HTMLElement, key: string, ctrlKey = false, shiftKey = false) {
  const event = new KeyboardEvent("keydown", { key, ctrlKey, shiftKey, bubbles: true, cancelable: true });
  flushSync(() => element.dispatchEvent(event)); return event.defaultPrevented;
}
async function open() {
  click(insertButton());
  await vi.waitFor(() => expect(document.querySelector(".wf-data-chooser-panel [role='option']")).not.toBeNull());
  await vi.waitFor(() => expect(document.querySelector(".wf-data-chooser-panel")!.contains(document.activeElement)).toBe(true));
}
async function selectMember() {
  const source = [...document.querySelectorAll<HTMLElement>(".wf-data-chooser-panel [role='group'][aria-label='Get Customer'] [role='option']")][0]!;
  click(source);
  await vi.waitFor(() => expect([...document.querySelectorAll("[role='option']")].some(element => element.textContent?.includes("customerId"))).toBe(true));
  click([...document.querySelectorAll<HTMLElement>("[role='option']")].find(element => element.textContent?.includes("customerId"))!);
  await vi.waitFor(() => expect(typeof stored()).toBe("object"));
}
it("activates the real compact engine, focuses the picker, and cancels without a mutation", async () => {
  expect(container.querySelector(".cm-editor")).toBeNull(); await open();
  expect(content()).not.toBeNull(); expect(stored()).toBe("0"); expect(changes).toBe(0);
  key(document.querySelector<HTMLElement>("[role='dialog']")!, "Escape");
  await vi.waitFor(() => expect(document.querySelector("[role='dialog']")).toBeNull());
  await vi.waitFor(() => expect(document.activeElement).toBe(insertButton()));
  expect(changes).toBe(0); expect(history.canUndoNow).toBe(false);
  const outside = document.createElement("button"); document.body.append(outside); outside.focus();
  await vi.waitFor(() => expect(container.querySelector(".cm-editor")).toBeNull()); outside.remove();
});
it("keeps keyboard focus on the compact insertion action until the author activates it", async () => {
  const button = insertButton();
  flushSync(() => button.focus());
  // Focusing an action must not mount an autofocus editor and redirect its eventual Enter key.
  expect(container.querySelector(".studio-code-editor-preview")).not.toBeNull();
  expect(document.activeElement).toBe(button);
  expect(document.querySelector(".wf-property-editor-dialog")).toBeNull();
  expect(request).not.toHaveBeenCalled(); expect(changes).toBe(0);
  await open(); expect(content()).not.toBeNull();
  key(document.querySelector<HTMLElement>(".wf-data-chooser-panel")!, "Escape");
  await vi.waitFor(() => expect(document.querySelector(".wf-data-chooser-panel")).toBeNull());
  await vi.waitFor(() => expect(document.activeElement).toBe(button));
  expect(stored()).toBe("0"); expect(changes).toBe(0);
});
it("inserts one portable edit through real picker focus and both editor/designer history", async () => {
  click(container.querySelector<HTMLButtonElement>(".studio-code-editor-preview")!);
  await vi.waitFor(() => expect(content()).not.toBeNull()); content().focus(); key(content(), "a", true);
  insertButton().focus(); await open(); expect(content()).not.toBeNull(); await selectMember();
  expect(stored()).toMatchObject({ source: 'args.data["customerId"]', parameters: { data: parameter } }); expect(changes).toBe(1);
  await vi.waitFor(() => expect(document.activeElement).toBe(content()));
  expect(key(content(), "z", true)).toBe(true); expect(stored()).toBe("0");
  // jsdom's default platform uses Mod-y; Shift-Mod-z is macOS/Linux-specific in the pinned keymap.
  expect(key(content(), "y", true)).toBe(true); expect(stored()).toMatchObject({ parameters: { data: parameter } });
  flushSync(() => history.undo()); expect(stored()).toBe("0");
  flushSync(() => history.redo()); expect(stored()).toMatchObject({ parameters: { data: parameter } });
});
it("transfers the real editor selection/history through compact unmount, expanded mount, and back", async () => {
  click(container.querySelector<HTMLButtonElement>(".studio-code-editor-preview")!);
  await vi.waitFor(() => expect(content()).not.toBeNull()); content().focus(); key(content(), "a", true);
  await open(); await selectMember();
  const compact = document.querySelector(".cm-editor")!;
  const selected = cursorOffset();
  click(container.querySelector<HTMLButtonElement>("[aria-label='Open expanded Message editor']")!);
  await vi.waitFor(() => expect(document.querySelector(".wf-property-editor-dialog .cm-editor")).not.toBeNull());
  const expanded = document.querySelector(".wf-property-editor-dialog .cm-editor")!;
  expect(expanded).not.toBe(compact); expect(compact.isConnected).toBe(false);
  await vi.waitFor(() => expect(document.activeElement).toBe(content()));
  expect(cursorOffset()).toBe(selected);
  content().focus(); expect(key(content(), "z", true)).toBe(true); expect(stored()).toBe("0");
  click(document.querySelector<HTMLButtonElement>("[aria-label='Close Message editor']")!);
  await vi.waitFor(() => expect(document.querySelector(".wf-property-editor-dialog")).toBeNull());
  await vi.waitFor(() => expect(document.activeElement).toBe(container.querySelector("[aria-label='Open expanded Message editor']")));
  click(container.querySelector<HTMLButtonElement>(".studio-code-editor-preview")!);
  await vi.waitFor(() => expect(content()).not.toBeNull());
  expect(document.querySelector(".cm-editor")).not.toBe(expanded);
  content().focus(); expect(key(content(), "y", true)).toBe(true);
  expect(stored()).toMatchObject({ source: 'args.data["customerId"]', parameters: { data: parameter } });
});
const data = () => document.querySelector<HTMLElement>(".wf-property-editor-data .wf-data-chooser-panel")!;
const dataOption = (label: string) => [...data().querySelectorAll<HTMLElement>("[role='option']")].find(element =>
  element.textContent?.includes(label) || element.closest("[role='group']")?.getAttribute("aria-label")?.includes(label));
/** Opens the large editor on a host that answers like the real one: after a moment, and stale when the draft moved meanwhile. */
async function openLarge(delay = 20) {
  const answer = request.getMockImplementation()!;
  request.mockImplementation(async (...args) => {
    const asked = doc.state.draft!;
    const result = await answer(...args);
    await new Promise(resolve => setTimeout(resolve, delay));
    return getDraftContentRevision(doc.state.draft!) === getDraftContentRevision(asked) ? result
      : { ...result, state: "stale", code: "activity-data.revision-changed", sources: [], target: null };
  });
  onTestFinished(() => { request.mockImplementation(answer); });
  click(container.querySelector<HTMLButtonElement>("[aria-label='Open expanded Message editor']")!);
  await vi.waitFor(() => { expect(content()).not.toBeNull(); expect(document.activeElement).toBe(content()); });
}
function watchForAlerts() {
  const alerts: string[] = [];
  const observer = new MutationObserver(() => data()?.querySelectorAll("[role='alert']").forEach(alert => alerts.push(alert.textContent!)));
  observer.observe(document.body, { childList: true, subtree: true });
  onTestFinished(() => observer.disconnect());
  return alerts;
}
it("shows the data beside the large editor, inserts at the caret and stays open for the next choice", async () => {
  await openLarge(); const alerts = watchForAlerts();
  await vi.waitFor(() => expect(dataOption("Get Customer")).toBeTruthy());
  expect(document.querySelector(".wf-property-editor-dialog .wf-expression-insert-data")).toBeNull();
  expect(document.activeElement).toBe(content());
  key(content(), "a", true);
  await selectMember();
  expect(stored()).toMatchObject({ source: 'args.data["customerId"]', parameters: { data: parameter } });
  await vi.waitFor(() => expect(document.activeElement).toBe(content()));

  // The members stay for the next choice, which counts even while the list still catches up with the insertion.
  expect(dataOption("customerId")).toBeTruthy();
  click(dataOption("customerId")!);
  expect(dataOption("customerId")).toBeTruthy();
  await vi.waitFor(() => expect((stored() as { source: string }).source.match(/customerId/g)).toHaveLength(2));
  expect(alerts).toEqual([]);
});
it("keeps the data in place while the author types, and asks for fresh data once the typing pauses", async () => {
  await openLarge(150);
  await vi.waitFor(() => expect(dataOption("Get Customer")).toBeTruthy());
  const alerts = watchForAlerts();
  key(content(), "a", true); await selectMember();
  click([...data().querySelectorAll<HTMLButtonElement>("button")].find(button => button.textContent === "Back")!);
  const search = await vi.waitFor(() => { const found = data().querySelector<HTMLInputElement>("input[type='search']"); expect(found).not.toBeNull(); return found!; });
  const setValue = Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, "value")!.set!;
  const find = (text: string) => flushSync(() => { setValue.call(search, text); search.dispatchEvent(new Event("input", { bubbles: true })); });
  find("customer");
  content().focus();
  await new Promise(resolve => setTimeout(resolve, 300));
  request.mockClear();
  for (const letter of ["z", "y", "z", "y", "z"]) { key(content(), letter, true); await new Promise(resolve => setTimeout(resolve, 60)); }
  expect(request).not.toHaveBeenCalled();
  await vi.waitFor(() => expect(request).toHaveBeenCalledTimes(1));
  // A key while the answer is under way.
  key(content(), "y", true);
  await new Promise(resolve => setTimeout(resolve, 200));
  expect(search.isConnected).toBe(true); expect(search.value).toBe("customer"); expect(dataOption("Get Customer")).toBeTruthy();
  expect(document.activeElement).toBe(content()); expect(alerts).toEqual([]);

  find("invoice");
  expect(data().textContent).toContain("No data has this name.");
});
it("drops a choice that still waits when the author goes on typing", async () => {
  await openLarge(100);
  await vi.waitFor(() => expect(dataOption("Get Customer")).toBeTruthy());
  key(content(), "a", true); await selectMember();
  click(dataOption("customerId")!);
  key(content(), "z", true);
  await new Promise(resolve => setTimeout(resolve, 900));
  expect(stored()).toBe("0"); expect(dataOption("customerId")).toBeTruthy();
});
it("keeps the data and a waiting choice through the editor's own save", async () => {
  await openLarge();
  await vi.waitFor(() => expect(dataOption("Get Customer")).toBeTruthy());
  key(content(), "a", true); click(dataOption("Get Customer")!);
  await vi.waitFor(() => expect(dataOption("customerId")).toBeTruthy());
  saving = true; render();
  click(dataOption("customerId")!);
  await new Promise(resolve => setTimeout(resolve, 100));
  expect(stored()).toBe("0"); expect(dataOption("customerId")).toBeTruthy();
  saving = false; baseRevision = "saved"; render();
  await vi.waitFor(() => expect(stored()).toMatchObject({ source: 'args.data["customerId"]' }));
});
it("says that the parts of a source wait for the editor's own save, and keeps the focus in the data", async () => {
  await openLarge();
  await vi.waitFor(() => expect(dataOption("Get Customer")).toBeTruthy());
  saving = true; render();
  dataOption("Get Customer")!.focus(); click(dataOption("Get Customer")!);
  await vi.waitFor(() => expect(data().textContent).toContain("Updating for your latest changes"));
  expect(document.activeElement?.textContent).toBe("Back");
  saving = false; baseRevision = "saved"; render();
  await vi.waitFor(() => expect(document.activeElement).toBe(dataOption("customerId")));
});
it("says that the parts of a member wait for the editor's own save", async () => {
  customerIdHasParts = true;
  await openLarge();
  await vi.waitFor(() => expect(dataOption("Get Customer")).toBeTruthy());
  click(dataOption("Get Customer")!);
  await vi.waitFor(() => expect(dataOption("customerId")).toBeTruthy());
  saving = true; render();
  expect(data().textContent).not.toContain("Updating for your latest changes");
  click(dataOption("customerId")!);
  await vi.waitFor(() => expect(data().textContent).toContain("Updating for your latest changes"));
  saving = false; baseRevision = "saved"; render();
  await vi.waitFor(() => expect(dataOption("region")).toBeTruthy());
  expect(data().textContent).not.toContain("Updating for your latest changes");
});
it("keeps the focus in the data when the members load again", async () => {
  await openLarge();
  await vi.waitFor(() => expect(dataOption("Get Customer")).toBeTruthy());
  request.mockRejectedValueOnce(new Error("offline"));
  click(dataOption("Get Customer")!);
  const retry = () => [...data().querySelectorAll("button")].find(button => button.textContent === "Retry");
  await vi.waitFor(() => expect(retry()).toBeTruthy());
  let answer!: () => void;
  const serve = request.getMockImplementation()!;
  request.mockImplementationOnce(async (...args) => { await new Promise<void>(resolve => { answer = resolve; }); return serve(...args); });
  retry()!.focus(); click(retry()!);
  await vi.waitFor(() => expect(retry()).toBeUndefined());
  expect(document.activeElement?.textContent).toBe("Back");
  answer();
  await vi.waitFor(() => expect(document.activeElement).toBe(dataOption("customerId")));
});
it("keeps the focus in the data when the list loads again, and says that it waits for a save", async () => {
  const serve = request.getMockImplementation()!;
  onTestFinished(() => { request.mockImplementation(serve); });
  request.mockRejectedValue(new Error("offline"));
  await openLarge();
  const retry = () => [...data().querySelectorAll("button")].find(button => button.textContent === "Retry");
  await vi.waitFor(() => expect(retry()).toBeTruthy());
  retry()!.focus(); click(retry()!);
  expect(document.activeElement).toBe(data());
  await vi.waitFor(() => expect(retry()).toBeTruthy());
  request.mockImplementation(serve);
  saving = true; render();
  await vi.waitFor(() => expect(data().textContent).toContain("Updating for your latest changes"));
  saving = false; baseRevision = "saved"; render();
  await vi.waitFor(() => expect(document.activeElement).toBe(dataOption("Get Customer")));
});
it("says that the workflow changed elsewhere when the editor's own save fails", async () => {
  await openLarge();
  await vi.waitFor(() => expect(dataOption("Get Customer")).toBeTruthy());
  click(dataOption("Get Customer")!);
  await vi.waitFor(() => expect(dataOption("customerId")).toBeTruthy());
  saving = true; render();
  const answer = request.getMockImplementation()!;
  request.mockImplementation(async (...args) => ({ ...await answer(...args), state: "stale", code: "activity-data.base-changed", sources: [], target: null }));
  click(dataOption("customerId")!);
  await vi.waitFor(() => expect(data().textContent).toContain("Updating for your latest changes"));
  saving = false; render();
  await vi.waitFor(() => expect(data().textContent).toContain("Reload"));
  expect(stored()).toBe("0");
});
it("goes back one step, and forgets the waiting choice", async () => {
  await openLarge(100);
  await vi.waitFor(() => expect(dataOption("Get Customer")).toBeTruthy());
  key(content(), "a", true); click(dataOption("Get Customer")!);
  await vi.waitFor(() => expect(dataOption("customerId")).toBeTruthy());
  click(dataOption("customerId")!);
  click([...data().querySelectorAll<HTMLButtonElement>("button")].find(button => button.textContent === "Back")!);
  await vi.waitFor(() => expect(dataOption("Get Customer")).toBeTruthy());
  await new Promise(resolve => setTimeout(resolve, 300));
  expect(stored()).toBe("0"); expect(dataOption("Get Customer")).toBeTruthy();
});
it("removes the data beside the large editor when the session ends", async () => {
  await openLarge();
  await vi.waitFor(() => expect(dataOption("Get Customer")).toBeTruthy());
  flushSync(() => { window.dispatchEvent(new Event("elsa:auth-session-ended")); });
  await vi.waitFor(() => expect(data()).toBeNull());
  flushSync(() => { window.dispatchEvent(new Event("elsa:auth-session-started")); });
  await vi.waitFor(() => expect(dataOption("Get Customer")).toBeTruthy());
});
it("invalidates an already accepted listing on owner-context change, but not a harmless host rerender", async () => {
  await open(); const before = JSON.stringify(doc.state.draft);
  const oldOption = document.querySelector<HTMLElement>("[role='dialog'] [role='option']")!;
  render(); expect(document.querySelector("[role='dialog'] [role='option']")).not.toBeNull();
  ownerContext = {}; render(); click(oldOption);
  await vi.waitFor(() => expect(document.querySelector("[role='dialog']")).toBeNull());
  expect(JSON.stringify(doc.state.draft)).toBe(before); expect(changes).toBe(0);
});

it.each(["read-only", "module-loss", "revoked"])("preserves the owner when an accepted picker loses authority: %s", async scenario => {
  await open(); const before = JSON.stringify(doc.state.draft);
  const oldOption = document.querySelector<HTMLElement>("[role='dialog'] [role='option']")!;
  if (scenario === "read-only") { readOnly = true; render(); }
  else if (scenario === "module-loss") { installed = false; render(); }
  else flushSync(() => window.dispatchEvent(new Event("elsa:auth-session-ended")));
  click(oldOption);
  await vi.waitFor(() => expect(document.querySelector("[role='dialog']")).toBeNull());
  expect(JSON.stringify(doc.state.draft)).toBe(before); expect(changes).toBe(0);
});
it("explains incompatible portable source capability without proposing a native fallback or changing content", async () => {
  serverRefusal = { state: "incompatible", code: "activity-data.parameter-response-unreadable", sources: [], hasMoreSources: false,
    documentRevision: getDraftContentRevision(doc.state.draft!), baseRevision: "base", target: null, expressionParametersEnabled: false };
  click(insertButton());
  await vi.waitFor(() => expect(document.querySelector(".wf-data-chooser-panel")?.textContent).toContain("Your expression is preserved."));
  const panel = document.querySelector<HTMLElement>(".wf-data-chooser-panel")!;
  await vi.waitFor(() => expect(document.activeElement).toBe(panel));
  expect(panel.textContent).toContain("compatible expression data insertion");
  expect(panel.textContent).not.toContain("Use an expression instead"); expect(panel.querySelector("[role='option']")).toBeNull();
  key(panel, "Escape"); await vi.waitFor(() => expect(document.querySelector(".wf-data-chooser-panel")).toBeNull());
  await vi.waitFor(() => expect(document.activeElement).toBe(insertButton()));
  expect(stored()).toBe("0"); expect(changes).toBe(0); expect(history.canUndoNow).toBe(false);
});

const memberNavigation = () => document.querySelector("[role='dialog'] nav[aria-label='Member path'], [role='dialog'] [role='listbox'][aria-label='Members'], [role='dialog'] input[aria-label='Member name']");
const sourceOption = () => document.querySelector<HTMLElement>("[role='dialog'] [role='group'][aria-label='Get Customer'] [role='option']")!;
it("with member reads on, opens the members of an object source before inserting", async () => {
  await open(); expect(sourceOption().querySelector("svg")).not.toBeNull();
  click(sourceOption());
  await vi.waitFor(() => expect([...document.querySelectorAll("[role='option']")].some(element => element.textContent?.includes("customerId"))).toBe(true));
  expect(memberNavigation()).not.toBeNull(); expect(stored()).toBe("0"); expect(changes).toBe(0);
  expect(request.mock.calls.at(-1)![3]).toMatchObject({ parameterSource: parameter, memberPath: [], includeMemberShapes: true });
});
it("with member reads off, offers no member navigation and inserts the whole value in one edit", async () => {
  memberReads = false;
  click(container.querySelector<HTMLButtonElement>(".studio-code-editor-preview")!);
  await vi.waitFor(() => expect(content()).not.toBeNull()); content().focus(); key(content(), "a", true);
  await open();
  // Like the native chooser with member reads off, a source row does not lead into its members.
  expect.soft(sourceOption().querySelector("svg")).toBeNull(); expect(memberNavigation()).toBeNull();
  click(sourceOption()); expect.soft(memberNavigation()).toBeNull();
  await vi.waitFor(() => expect(typeof stored()).toBe("object"));
  await vi.waitFor(() => expect(document.querySelector("[role='dialog']")).toBeNull());
  expect(stored()).toMatchObject({ source: "args.data", parameters: { data: parameter } }); expect(changes).toBe(1);
  const focused = request.mock.calls.map(call => call[3]).filter(query => query?.parameterSource);
  expect(focused).toEqual([{ expressionType: "JavaScript", parameterSource: parameter, expectedSnapshotHash: "hash", memberPath: [] }]);
  expect(request.mock.calls.every(call => (call[3]?.memberPath ?? []).length === 0)).toBe(true);
  await vi.waitFor(() => expect(document.activeElement).toBe(content()));
});
it("keeps editor focus when a source is inserted before the chooser's next paint", async () => {
  memberReads = false;
  click(container.querySelector<HTMLButtonElement>(".studio-code-editor-preview")!);
  await vi.waitFor(() => expect(content()).not.toBeNull());
  content().focus(); key(content(), "a", true);

  const frames = new Map<number, FrameRequestCallback>();
  let nextFrame = -1;
  const schedule = vi.spyOn(window, "requestAnimationFrame").mockImplementation(callback => {
    const id = nextFrame--;
    frames.set(id, callback);
    return id;
  });
  const cancelFrame = window.cancelAnimationFrame.bind(window);
  const cancel = vi.spyOn(window, "cancelAnimationFrame").mockImplementation(id => {
    if (id < 0) frames.delete(id);
    else cancelFrame(id);
  });
  function paint() {
    for (const id of [...frames.keys()]) {
      const callback = frames.get(id);
      frames.delete(id);
      callback?.(performance.now());
    }
  }
  try {
    click(insertButton());
    paint(); // The loading panel takes focus before its options arrive.
    await vi.waitFor(() => expect(sourceOption()).not.toBeNull());
    expect(document.activeElement).toBe(document.querySelector(".wf-data-chooser-panel"));
    click(sourceOption());
    await request.mock.results.at(-1)!.value;
    expect(changes).toBe(1);
    expect(document.activeElement).toBe(content());
    paint(); // The options' autofocus frame races the close commit.
    expect(document.activeElement).toBe(content());
  } finally {
    schedule.mockRestore();
    cancel.mockRestore();
  }
  await vi.waitFor(() => expect(document.querySelector("[role='dialog']")).toBeNull());
  expect(stored()).toMatchObject({ source: "args.data", parameters: { data: parameter } });
  expect(changes).toBe(1);
  expect(document.activeElement).toBe(content());
});
it("with member reads off, keeps a stored request-path parameter and its member access unchanged", async () => {
  memberReads = false;
  const legacy = { kind: "WorkflowRequest", memberKey: "payload", path: "body.customer" };
  const definition = { language: "JavaScript", source: 'args.legacy["customerId"]', resultType: { alias: "String", collectionKind: "Single" },
    parameters: { legacy }, options: { keep: true }, capabilityProfile: "binding-readonly-v1" };
  flushSync(() => doc.editDraft(({ draft }) => ({ ...draft!, state: { ...draft!.state, rootActivity: { ...draft!.state.rootActivity!,
    Text: { typeName: "System.String", expression: { type: "JavaScript", value: definition } } } } })));
  await open(); expect(stored()).toBe(definition); expect(changes).toBe(0);
  expect.soft(sourceOption().querySelector("svg")).toBeNull(); click(sourceOption());
  await vi.waitFor(() => expect(changes).toBe(1));
  const after = stored() as typeof definition;
  expect(after.parameters).toEqual({ legacy, data: parameter }); expect(after.parameters.legacy).toStrictEqual(legacy);
  expect(after.source).toContain('args.legacy["customerId"]'); expect(after.source.replace('args.legacy["customerId"]', "")).toBe("args.data");
  expect(after.options).toEqual({ keep: true });
});
it("places the chooser above or below the compact source line, never over it (#6387)", async () => {
  // An exception to this file's rule of supplying only missing DOM APIs: jsdom lays nothing out, so this test gives
  // geometry, and only geometry, to three boxes: the compact editor, its Insert data button and the chooser. Editor,
  // history and popover behaviour stay real. The compact editor ends 96px above the viewport's bottom (768px), so the
  // chooser has to open upward.
  const original = HTMLElement.prototype.getBoundingClientRect;
  const bounds = vi.spyOn(HTMLElement.prototype, "getBoundingClientRect").mockImplementation(function (this: HTMLElement) {
    if (this.classList.contains("studio-code-editor-compact")) return new DOMRect(16, 600, 300, 72);
    if (this.classList.contains("wf-expression-insert-data")) return new DOMRect(16, 644, 88, 28);
    if (this.classList.contains("wf-data-chooser")) return new DOMRect(0, 0, 300, 300);
    return original.call(this);
  });
  const contentHeight = vi.spyOn(Element.prototype, "scrollHeight", "get").mockImplementation(function (this: Element) {
    return this.classList.contains("wf-data-chooser") ? 300 : 0;
  });
  try {
    await open();
    const popover = document.querySelector<HTMLElement>(".wf-data-chooser")!;
    await vi.waitFor(() => expect(popover.dataset.placement).toBe("top"));
    // The chooser ends above the compact editor's top edge, with the popover gap, so the source line stays visible.
    expect(parseFloat(popover.style.top) + 300).toBeLessThanOrEqual(600 - 6);
  } finally {
    contentHeight.mockRestore();
    bounds.mockRestore();
  }
});
it("closes the chooser when the author presses into the compact source line, and leaves focus there", async () => {
  await open();
  const press = typeof PointerEvent === "function" ? new PointerEvent("pointerdown", { bubbles: true }) : new MouseEvent("pointerdown", { bubbles: true });
  flushSync(() => content().dispatchEvent(press));
  await vi.waitFor(() => expect(document.querySelector("[role='dialog']")).toBeNull());
  // Focus does not jump to Insert data a frame later.
  await new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(resolve)));
  expect(document.activeElement).not.toBe(insertButton());
  expect(stored()).toBe("0"); expect(changes).toBe(0);
});
