import React, { useState } from "react";
import { flushSync } from "react-dom";
import { createRoot, type Root } from "react-dom/client";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { authSessionEndedEvent } from "@elsa-workflows/studio-sdk";
import type { useActivityClipboard } from "../useActivityClipboard";
import type { BrowserStorageScope } from "../../../shared/browserStorageScope";
import { activityCopyOriginKey } from "../activityClipboardOrigin";
import { useWorkflowDocument, type WorkflowDocumentApi } from "../../workflowDocument";
import { useDraftHistory } from "../../useDraftHistory";
import { canonicalizeStateForWire, expandStateFromWire } from "../../../workflow-model/activityInputWire";
import type { ActivityNode, WorkflowDraft } from "../../../workflow-model/workflowTypes";
import { ifActivity, ifNode, leafNode, sequenceActivity, sequenceNode, writeLine } from "../../../__tests__/fixtures";

const catalog = new Map([[ifActivity.activityVersionId, ifActivity], [sequenceActivity.activityVersionId, sequenceActivity], [writeLine.activityVersionId, { ...writeLine,
  inputs: [{ name: "Text", referenceKey: "text", typeName: "String", isWrapped: true }] }]]);
const binding = { expressionType: "ActivityResultMember", value: { producerNodeId: "producer", projectionKey: "$result", memberPath: ["a.b", ""] } };
function initial(definitionId = "definition-a"): WorkflowDraft {
  const consumer = leafNode("consumer"); consumer.inputs = [{ referenceKey: "text", value: binding }];
  return { id: `${definitionId}-draft`, definitionId, state: { rootActivity: sequenceNode("root", [leafNode("producer"), consumer]) },
    layout: [], activityPresentation: [], validationErrors: [] };
}
let doc: WorkflowDocumentApi, history: ReturnType<typeof useDraftHistory>, clipboard: ReturnType<typeof useActivityClipboard>;
let root: Root, container: HTMLDivElement, editCount: number, status: string;
let disable: (value: boolean) => void;
// The copy origin is page-level state, so every test gets a fresh hook module. A fresh import also stands in for a full
// page load in this tab, or, with a new tab ID, for another tab of the same browser, which shares localStorage.
let useClipboard: typeof useActivityClipboard;
let scope: BrowserStorageScope | undefined;
let originModule: typeof import("../activityClipboardOrigin");
async function freshClipboardModule() {
  vi.resetModules();
  useClipboard = (await import("../useActivityClipboard")).useActivityClipboard;
  originModule = await import("../activityClipboardOrigin");
}
// A channel the test owns, to see and send the tabs' claim messages itself.
type TabMessage = { type?: string; id?: string; claim?: string };
function tabChannelProbe() {
  const channel = new BroadcastChannel("elsa.studio.activityClipboard.tabs");
  (channel as unknown as { unref?: () => void }).unref?.();
  const received: TabMessage[] = [];
  channel.onmessage = ({ data }: MessageEvent<TabMessage>) => { received.push(data); };
  return { channel, received };
}
// jsdom gives every simulated tab one sessionStorage, where a browser gives each tab its own. A page going away closes its
// tab channel, so every test ends that way, and a reload closes the old page first; a duplicate keeps the session.
const tabIdKey = "elsa.studio.activityClipboard.tabId";
function closePages() { window.dispatchEvent(new Event("pagehide")); }
async function reloadThisTab() { closePages(); await freshClipboardModule(); }
async function anotherTab() { sessionStorage.removeItem(tabIdKey); await freshClipboardModule(); }
async function duplicateThisTab() {
  const shared = sessionStorage.getItem(tabIdKey);
  await freshClipboardModule();
  await vi.waitFor(() => expect(sessionStorage.getItem(tabIdKey)).not.toBe(shared));
}
function remount() { flushSync(() => root.unmount()); root = createRoot(container); flushSync(() => root.render(<Probe />)); }
function Probe() {
  const [disabled, setDisabled] = useState(false); disable = setDisabled;
  doc = useWorkflowDocument();
  history = useDraftHistory({ draft: doc.state.draft, restoreDraft: snapshot => doc.editDraft(() => snapshot) });
  clipboard = useClipboard({ resourceKind: "workflow", draft: doc.state.draft, frames: doc.state.frames, catalogByVersion: catalog,
    selectedNodeIds: ["producer", "consumer"], disabled, definitionId: doc.state.draft?.definitionId ?? "",
    editDraft: recipe => { editCount++; doc.editDraft(recipe); }, select: ids => doc.select(ids[0]), setStatus: value => { status = value; }, storageScope: scope });
  return null;
}
function nodes() { return doc.state.draft!.state.rootActivity!.structure!.payload.activities as ActivityNode[]; }
function load(draft: WorkflowDraft) { flushSync(() => { history.resetHistory(draft); doc.loadDraft(draft); }); }
beforeEach(async () => {
  localStorage.clear(); sessionStorage.clear(); scope = undefined;
  await freshClipboardModule();
  editCount = 0; status = ""; container = document.createElement("div"); document.body.append(container); root = createRoot(container);
  flushSync(() => root.render(<Probe />)); load(initial());
});
afterEach(() => { flushSync(() => root.unmount()); container.remove(); closePages(); });

describe("actual resource-local clipboard and history", () => {
  it.each(["paste", "duplicate"] as const)("commits %s reference identities in one edit, restores them with Undo/Redo and reopens losslessly", operation => {
    const before = structuredClone(doc.state.draft);
    expect(clipboard.copy()).toBe(true);
    expect(clipboard[operation]()).toBe(true);
    expect(editCount).toBe(1);
    const producerId = nodes()[2].nodeId;
    expect(nodes()[3].inputs).toEqual([{ referenceKey: "text", value: { ...binding, value: { ...binding.value, producerNodeId: producerId } } }]);
    flushSync(() => history.undo());
    expect(doc.state.draft).toEqual(before);
    expect(history.canUndoNow).toBe(false);
    flushSync(() => history.redo());
    expect(nodes()[2].nodeId).toBe(producerId);
    const applied = canonicalizeStateForWire(doc.state.draft!.state);
    load({ ...doc.state.draft!, state: expandStateFromWire(JSON.parse(JSON.stringify(applied))) });
    expect(canonicalizeStateForWire(doc.state.draft!.state)).toEqual(applied);
    expect((nodes()[3].text as { expression: { value: unknown } }).expression.value).toEqual({ ...binding.value, producerNodeId: producerId });
  });

  it("clears the clipboard on a resource change even when the destination has identical node IDs", () => {
    expect(clipboard.copy()).toBe(true);
    load(initial("definition-b"));
    const before = structuredClone(doc.state.draft);
    expect(clipboard.paste()).toBe(false);
    expect(doc.state.draft).toEqual(before);
    expect(editCount).toBe(0);
    expect(status).toBe("Can't paste activities from another workflow yet.");
  });

  it("explains a refused paste after the editor reopens on another workflow", () => {
    expect(clipboard.copy()).toBe(true);
    // Studio keys the editor by definition ID, so opening another workflow mounts a fresh editor.
    remount(); load(initial("definition-c"));
    const before = structuredClone(doc.state.draft);
    expect(clipboard.paste()).toBe(false);
    expect(doc.state.draft).toEqual(before);
    expect(editCount).toBe(0);
    expect(status).toBe("Can't paste activities from another workflow yet.");
  });

  it.each([["a full page load", reloadThisTab], ["a tab opened after the copy", anotherTab]] as const)("explains a refused paste after %s", async (_, next) => {
    expect(clipboard.copy()).toBe(true);
    await next(); remount(); load(initial("definition-d"));
    expect(clipboard.paste()).toBe(false);
    expect(editCount).toBe(0);
    expect(status).toBe("Can't paste activities from another workflow yet.");
  });

  it("reports a newer copy made in another tab over this tab's own older copy", async () => {
    remount(); load(initial("definition-b"));
    expect(clipboard.copy()).toBe(true);
    const thisTab = useClipboard;
    // Another tab of the same browser copies later, in another workflow.
    await anotherTab(); remount(); load(initial("definition-a"));
    expect(clipboard.copy()).toBe(true);
    // Back in this tab, the editor reopens on its own workflow, where its snapshot is gone.
    useClipboard = thisTab; remount(); load(initial("definition-b")); status = "";
    expect(clipboard.paste()).toBe(false);
    expect(editCount).toBe(0);
    expect(status).toBe("Can't paste activities from another workflow yet.");
  });

  it("explains a paste of activities copied in another tab of the same workflow", async () => {
    expect(clipboard.copy()).toBe(true);
    await anotherTab(); remount(); load(initial());
    expect(clipboard.paste()).toBe(false);
    expect(editCount).toBe(0);
    expect(status).toBe("Can't paste across browser tabs. Copy the activities here.");
    flushSync(() => clipboard.duplicate(["producer"]));
    await anotherTab(); remount(); load(initial());
    expect(clipboard.paste()).toBe(false);
    expect(status).toBe("Can't paste across browser tabs. Copy the activity here.");
  });

  it("explains a paste when another tab copied later in the workflow this tab opens", async () => {
    expect(clipboard.copy()).toBe(true);
    const thisTab = useClipboard;
    await anotherTab(); remount(); load(initial("definition-b"));
    expect(clipboard.copy()).toBe(true);
    useClipboard = thisTab; remount(); load(initial("definition-b")); status = "";
    expect(clipboard.paste()).toBe(false);
    expect(editCount).toBe(0);
    expect(status).toBe("Can't paste across browser tabs. Copy the activities here.");
  });

  it("tells a duplicated tab apart from the tab it was duplicated from", async () => {
    const original = useClipboard, originalOrigin = originModule;
    const shared = originalOrigin.currentActivityClipboardTabId();
    await duplicateThisTab();
    expect(originalOrigin.currentActivityClipboardTabId(), "the original keeps its ID").toBe(shared);
    expect(originModule.currentActivityClipboardTabId(), "the duplicate takes a new one").not.toBe(shared);
    remount(); load(initial("definition-b"));
    expect(clipboard.copy()).toBe(true);
    useClipboard = original; remount(); load(initial("definition-b")); status = "";
    expect(clipboard.paste()).toBe(false);
    expect(editCount).toBe(0);
    expect(status).toBe("Can't paste across browser tabs. Copy the activities here.");
  });

  it("answers a claim for its ID, and ignores an answer to another page's claim", async () => {
    const id = originModule.currentActivityClipboardTabId();
    const probe = tabChannelProbe();
    try {
      probe.channel.postMessage({ type: "claim", id, claim: "probe-claim" });
      await vi.waitFor(() => expect(probe.received).toContainEqual({ type: "taken", id, claim: "probe-claim" }));
      probe.channel.postMessage({ type: "taken", id, claim: "someone-elses-claim" });
      await new Promise(resolve => setTimeout(resolve, 50));
      expect(originModule.currentActivityClipboardTabId()).toBe(id);
    } finally { probe.channel.close(); }
  });

  it("moves a copy made before the answer arrived to the duplicate's new ID", async () => {
    const original = useClipboard, shared = originModule.currentActivityClipboardTabId();
    const probe = tabChannelProbe();
    try {
      // The original cannot answer yet (a frozen background tab, say); the test answers for it later.
      closePages();
      await freshClipboardModule();
      await vi.waitFor(() => expect(probe.received.some(message => message.type === "claim" && message.id === shared)).toBe(true));
      const claim = probe.received.find(message => message.type === "claim" && message.id === shared)!.claim;
      remount(); load(initial("definition-b"));
      expect(clipboard.copy()).toBe(true);
      expect(JSON.parse(localStorage.getItem(activityCopyOriginKey())!).tabId).toBe(shared);
      probe.channel.postMessage({ type: "taken", id: shared, claim });
      await vi.waitFor(() => expect(JSON.parse(localStorage.getItem(activityCopyOriginKey())!).tabId).not.toBe(shared));
      expect(JSON.parse(localStorage.getItem(activityCopyOriginKey())!).tabId).toBe(originModule.currentActivityClipboardTabId());
      useClipboard = original; remount(); load(initial("definition-b")); status = "";
      expect(clipboard.paste()).toBe(false);
      expect(status).toBe("Can't paste across browser tabs. Copy the activities here.");
    } finally { probe.channel.close(); }
  });

  it("moves this page's own unstored copy to the new ID too", async () => {
    const shared = originModule.currentActivityClipboardTabId();
    const probe = tabChannelProbe();
    try {
      closePages();
      await freshClipboardModule();
      await vi.waitFor(() => expect(probe.received.some(message => message.type === "claim" && message.id === shared)).toBe(true));
      const claim = probe.received.find(message => message.type === "claim" && message.id === shared)!.claim;
      remount(); load(initial("definition-b"));
      const write = vi.spyOn(Storage.prototype, "setItem").mockImplementation(() => { throw new DOMException("Full", "QuotaExceededError"); });
      try { expect(clipboard.copy()).toBe(true); } finally { write.mockRestore(); }
      probe.channel.postMessage({ type: "taken", id: shared, claim });
      await vi.waitFor(() => expect(originModule.currentActivityClipboardTabId()).not.toBe(shared));
      // The duplicate's editor reopens on the workflow it copied: its own lost copy stays silent.
      remount(); load(initial("definition-b")); status = "";
      expect(clipboard.paste()).toBe(false);
      expect(status).toBe("");
    } finally { probe.channel.close(); }
  });

  it("does not move the original's newer copy when it equals the duplicate's early copy", async () => {
    const original = useClipboard, shared = originModule.currentActivityClipboardTabId();
    const probe = tabChannelProbe();
    try {
      closePages();
      await freshClipboardModule();
      const duplicate = useClipboard;
      await vi.waitFor(() => expect(probe.received.some(message => message.type === "claim" && message.id === shared)).toBe(true));
      const claim = probe.received.find(message => message.type === "claim" && message.id === shared)!.claim;
      remount(); load(initial("definition-b"));
      expect(clipboard.copy()).toBe(true);
      // While the duplicate still shares the ID, the original copies the same activities of the same workflow.
      useClipboard = original; remount(); load(initial("definition-b"));
      expect(clipboard.copy()).toBe(true);
      useClipboard = duplicate;
      probe.channel.postMessage({ type: "taken", id: shared, claim });
      await vi.waitFor(() => expect(originModule.currentActivityClipboardTabId()).not.toBe(shared));
      expect(JSON.parse(localStorage.getItem(activityCopyOriginKey())!).tabId, "the original's copy keeps its ID").toBe(shared);
      useClipboard = original; remount(); load(initial("definition-b")); status = "";
      expect(clipboard.paste()).toBe(false);
      expect(status).toBe("");
    } finally { probe.channel.close(); }
  });

  it("still knows its own early copy when moving it in storage failed", async () => {
    const shared = originModule.currentActivityClipboardTabId();
    const probe = tabChannelProbe();
    try {
      closePages();
      await freshClipboardModule();
      await vi.waitFor(() => expect(probe.received.some(message => message.type === "claim" && message.id === shared)).toBe(true));
      const claim = probe.received.find(message => message.type === "claim" && message.id === shared)!.claim;
      remount(); load(initial("definition-b"));
      expect(clipboard.copy()).toBe(true);
      const write = vi.spyOn(Storage.prototype, "setItem").mockImplementation(() => { throw new DOMException("Full", "QuotaExceededError"); });
      try {
        probe.channel.postMessage({ type: "taken", id: shared, claim });
        await vi.waitFor(() => expect(originModule.currentActivityClipboardTabId()).not.toBe(shared));
      } finally { write.mockRestore(); }
      expect(JSON.parse(localStorage.getItem(activityCopyOriginKey())!).tabId, "the stored record kept the old ID").toBe(shared);
      remount(); load(initial("definition-b")); status = "";
      expect(clipboard.paste()).toBe(false);
      expect(status).toBe("");
    } finally { probe.channel.close(); }
  });

  it("lets the latest copy win over this editor's own older copy", () => {
    expect(clipboard.copy()).toBe(true);
    // Another tab copies one activity of this same workflow later; its record replaces this editor's.
    localStorage.setItem(activityCopyOriginKey(), JSON.stringify({ resourceKind: "workflow", definitionId: "definition-a", count: 1, tabId: "another-tab", copyId: "newer" }));
    const before = structuredClone(doc.state.draft);
    expect(clipboard.paste()).toBe(false);
    expect(doc.state.draft).toEqual(before);
    expect(editCount).toBe(0);
    expect(status).toBe("Can't paste across browser tabs. Copy the activity here.");
    localStorage.setItem(activityCopyOriginKey(), JSON.stringify({ resourceKind: "workflow", definitionId: "definition-b", count: 2, tabId: "another-tab", copyId: "newest" }));
    expect(clipboard.paste()).toBe(false);
    expect(status).toBe("Can't paste activities from another workflow yet.");
    // A newer copy of this workflow in this tab, from another editor, wins as well.
    localStorage.setItem(activityCopyOriginKey(), JSON.stringify({ resourceKind: "workflow", definitionId: "definition-a", count: 1,
      tabId: originModule.currentActivityClipboardTabId(), copyId: "newer-here" }));
    expect(clipboard.paste()).toBe(false);
    expect(status).toBe("Can't paste an older copy. Copy the activities again.");
    expect(editCount).toBe(0);
    // Copying here again makes this editor's copy the latest.
    expect(clipboard.copy()).toBe(true);
    expect(clipboard.paste()).toBe(true);
    expect(editCount).toBe(1);
  });

  it("pastes its own copy when the latest record cannot be told apart", () => {
    expect(clipboard.copy()).toBe(true);
    localStorage.setItem(activityCopyOriginKey(), JSON.stringify({ resourceKind: "workflow", definitionId: "definition-b", count: 2, tabId: "another-tab" }));
    expect(clipboard.paste()).toBe(true);
    expect(editCount).toBe(1);
  });

  it("is answered by a page that has only Studio's tab module, without the editor", async () => {
    const shared = originModule.currentActivityClipboardTabId();
    // The original page shows no editor: only the module Studio starts on every page is loaded.
    closePages();
    vi.resetModules();
    const editorless = await import("../activityClipboardTab");
    editorless.startActivityClipboardTabs();
    expect(editorless.currentActivityClipboardTabId()).toBe(shared);
    await duplicateThisTab();
    expect(editorless.currentActivityClipboardTabId(), "the original keeps its ID").toBe(shared);
    expect(originModule.currentActivityClipboardTabId(), "the duplicate takes a new one").not.toBe(shared);
  });

  it("is not disturbed by a copy of the tab module that another Studio module bundles", async () => {
    const shared = originModule.currentActivityClipboardTabId();
    const probe = tabChannelProbe();
    try {
      // Assistant Workflows bundles its own copy of the Workflows module's code, so a page evaluates the tab module twice.
      // Nothing starts the second copy; started, it would claim this tab's ID and this page would answer it.
      vi.resetModules();
      await import("../activityClipboardTab");
      await new Promise(resolve => setTimeout(resolve, 50));
      expect(probe.received, "the copy claims nothing").toEqual([]);
      expect(sessionStorage.getItem(tabIdKey)).toBe(shared);
      expect(originModule.currentActivityClipboardTabId()).toBe(shared);
    } finally { probe.channel.close(); }
  });

  it("reopens its channel when the page comes back from the back/forward cache", async () => {
    const shared = originModule.currentActivityClipboardTabId();
    const probe = tabChannelProbe();
    try {
      window.dispatchEvent(new PageTransitionEvent("pagehide", { persisted: true }));
      probe.channel.postMessage({ type: "claim", id: shared, claim: "while-cached" });
      await new Promise(resolve => setTimeout(resolve, 50));
      expect(probe.received, "a cached page does not answer").not.toContainEqual(expect.objectContaining({ type: "taken" }));
      window.dispatchEvent(new PageTransitionEvent("pageshow", { persisted: true }));
      // Restored, it claims its ID again and answers a claim on it.
      await vi.waitFor(() => expect(probe.received).toContainEqual(expect.objectContaining({ type: "claim", id: shared })));
      probe.channel.postMessage({ type: "claim", id: shared, claim: "after-restore" });
      await vi.waitFor(() => expect(probe.received).toContainEqual({ type: "taken", id: shared, claim: "after-restore" }));
    } finally { probe.channel.close(); }
  });

  it("keeps its tab ID across a reload", async () => {
    expect(clipboard.copy()).toBe(true); status = "";
    await reloadThisTab(); remount(); load(initial());
    // A claim answered by the page that went away would change the ID shortly after the load.
    await new Promise(resolve => setTimeout(resolve, 50));
    expect(clipboard.paste()).toBe(false);
    expect(status).toBe("");
  });

  it("keeps each backend's and principal's record apart", async () => {
    scope = { backend: "https://elsa.example/api", subject: "alice", tenantId: "tenant-1" };
    remount(); load(initial());
    expect(clipboard.copy()).toBe(true);
    for (const other of [{ ...scope, subject: "bob" }, { ...scope, tenantId: "tenant-2" }, { ...scope, backend: "https://other.example/api" }]) {
      scope = other; status = "";
      await reloadThisTab(); remount(); load(initial("definition-b"));
      expect(clipboard.paste()).toBe(false);
      expect(status, JSON.stringify(other)).toBe("");
    }
    scope = { backend: "https://elsa.example/api", subject: "alice", tenantId: "tenant-1" };
    await reloadThisTab(); remount(); load(initial("definition-b"));
    expect(clipboard.paste()).toBe(false);
    expect(status).toBe("Can't paste activities from another workflow yet.");
  });

  it("forgets every record when the session ends", async () => {
    expect(clipboard.copy()).toBe(true); status = "";
    window.dispatchEvent(new Event(authSessionEndedEvent));
    remount(); load(initial("definition-b"));
    expect(clipboard.paste()).toBe(false);
    expect(status).toBe("");
    await anotherTab(); remount(); load(initial("definition-b"));
    expect(clipboard.paste()).toBe(false);
    expect(status).toBe("");
  });

  it("uses the singular form for one copied activity", () => {
    flushSync(() => clipboard.duplicate(["producer"]));
    remount(); load(initial("definition-e"));
    expect(clipboard.paste()).toBe(false);
    expect(status).toBe("Can't paste an activity from another workflow yet.");
  });

  it("says nothing on paste when nothing was copied", () => {
    expect(clipboard.paste()).toBe(false);
    remount(); load(initial("definition-b"));
    expect(clipboard.paste()).toBe(false);
    expect(status).toBe("");
  });

  it("says nothing when the editor reopens on the workflow the activities came from", () => {
    expect(clipboard.copy()).toBe(true); status = "";
    remount(); load(initial());
    expect(clipboard.paste()).toBe(false);
    expect(status).toBe("");
  });

  it("says nothing while the document is read-only, even after a copy elsewhere", () => {
    expect(clipboard.copy()).toBe(true); status = "";
    remount(); load(initial("definition-b")); flushSync(() => disable(true));
    expect(clipboard.paste()).toBe(false);
    expect(status).toBe("");
  });

  it("ignores an unreadable or malformed stored origin after a full page load", async () => {
    for (const stored of ["{not json", JSON.stringify({ definitionId: "definition-a" }),
      JSON.stringify({ resourceKind: "workflow", definitionId: "definition-a", count: "2", tabId: "tab" }),
      JSON.stringify({ resourceKind: "workflow", definitionId: "definition-a", count: 2 })]) {
      localStorage.setItem(activityCopyOriginKey(), stored);
      await reloadThisTab(); remount(); load(initial("definition-b"));
      expect(clipboard.paste()).toBe(false);
      expect(status, stored).toBe("");
    }
  });

  it("does not report an older copy after a reload when storing the latest copy failed", async () => {
    expect(clipboard.copy()).toBe(true);
    remount(); load(initial("definition-b"));
    const write = vi.spyOn(Storage.prototype, "setItem").mockImplementation(() => { throw new DOMException("Full", "QuotaExceededError"); });
    try { expect(clipboard.copy()).toBe(true); } finally { write.mockRestore(); }
    status = "";
    await reloadThisTab(); remount(); load(initial("definition-b"));
    expect(clipboard.paste()).toBe(false);
    expect(status).toBe("");
  });

  it("does not fall back to this tab's copy after another tab's failed write removed the record", async () => {
    expect(clipboard.copy()).toBe(true);
    const thisTab = useClipboard;
    await anotherTab(); remount(); load(initial("definition-b"));
    const write = vi.spyOn(Storage.prototype, "setItem").mockImplementation(() => { throw new DOMException("Full", "QuotaExceededError"); });
    try { expect(clipboard.copy()).toBe(true); } finally { write.mockRestore(); }
    useClipboard = thisTab; remount(); load(initial("definition-b")); status = "";
    expect(clipboard.paste()).toBe(false);
    expect(status).toBe("");
  });

  it("still explains this page's own copy when storing it failed", () => {
    const write = vi.spyOn(Storage.prototype, "setItem").mockImplementation(() => { throw new DOMException("Full", "QuotaExceededError"); });
    try { expect(clipboard.copy()).toBe(true); } finally { write.mockRestore(); }
    remount(); load(initial("definition-b"));
    expect(clipboard.paste()).toBe(false);
    expect(status).toBe("Can't paste activities from another workflow yet.");
  });

  it("preserves but cannot apply the clipboard while the document is read-only", () => {
    expect(clipboard.copy()).toBe(true);
    flushSync(() => disable(true));
    expect(clipboard.copy()).toBe(false);
    expect(clipboard.duplicate()).toBe(false);
    expect(clipboard.paste()).toBe(false);
    expect(nodes()).toHaveLength(2); expect(editCount).toBe(0);
    flushSync(() => disable(false));
    expect(clipboard.paste()).toBe(true);
    expect(nodes()).toHaveLength(4); expect(editCount).toBe(1);
  });

  it("explains why a slot for one activity takes no copy, and pastes into it once it is empty", () => {
    const branch = { kind: "root" as const, ownerNodeId: "root", slotId: "elsa.if.structure:then", label: "Then" };
    load({ ...initial(), state: { rootActivity: ifNode("root", leafNode("producer")) } });
    flushSync(() => doc.navigateToScope([branch]));
    expect(clipboard.canDuplicate).toBe(false);
    expect(clipboard.copy()).toBe(true);
    clipboard.duplicate();
    expect(status).toBe("Can't duplicate here. Then holds only one activity.");
    clipboard.paste();
    expect(status).toBe("Can't paste here. Then holds only one activity.");
    expect(editCount).toBe(0);
    flushSync(() => doc.editDraft(({ draft }) => ({ ...draft!, state: { rootActivity: ifNode("root") } })));
    expect(clipboard.paste()).toBe(true);
    expect((doc.state.draft!.state.rootActivity!.structure!.payload.then as ActivityNode).activityVersionId).toBe(writeLine.activityVersionId);
  });
});
