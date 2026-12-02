// The browser tab ID that activity copy records carry (see activityClipboardOrigin.ts). It lives in sessionStorage, so
// it survives reloads in the tab, and a new tab gets its own.
//
// The browser's "Duplicate tab" starts a tab with a copy of the original's session, tab ID included. So each page claims
// its ID on a channel the browser's tabs share: a live page that holds the ID answers that claim, and only the claimant
// whose claim it answers takes a new ID. A reload is no duplicate: the old page closes its channel when it goes away, so
// nothing answers. The module starts with Studio (module.tsx), so any Studio page answers, not only one with the editor
// open. A discarded original cannot answer; when it loads again the duplicate answers it, and the two swap roles.

const tabIdKey = "elsa.studio.activityClipboard.tabId";
const tabChannelName = "elsa.studio.activityClipboard.tabs";
let thisTabId: string | null = null;
let tabChannel: BroadcastChannel | null = null;
let pendingClaim: string | null = null;
const changeListeners = new Set<(previous: string, next: string) => void>();

export function randomClipboardId() {
  return typeof crypto !== "undefined" && typeof crypto.randomUUID === "function"
    ? crypto.randomUUID()
    : `${Date.now().toString(36)}-${Math.random().toString(36).slice(2)}`;
}

// The ID this tab already has, without creating one.
function knownTabId() {
  if (thisTabId) return thisTabId;
  try { thisTabId = sessionStorage.getItem(tabIdKey); } catch { /* Storage is unavailable. */ }
  return thisTabId;
}

export function currentActivityClipboardTabId() {
  return knownTabId() || adoptNewTabId();
}

function adoptNewTabId() {
  thisTabId = randomClipboardId();
  try { sessionStorage.setItem(tabIdKey, thisTabId); } catch { /* This page keeps its ID in memory. */ }
  return thisTabId;
}

/** Calls the listener when this page gives up a duplicated tab ID for a new one. */
export function onActivityClipboardTabIdChange(listener: (previous: string, next: string) => void) {
  changeListeners.add(listener);
  return () => { changeListeners.delete(listener); };
}

/** Opens this page's tab channel and claims its tab ID, if it has one. Safe to call more than once. */
export function startActivityClipboardTabs() {
  if (tabChannel || typeof BroadcastChannel === "undefined") return;
  try { tabChannel = new BroadcastChannel(tabChannelName); } catch { return; }
  // Node's channel (tests) would keep the process alive; browsers have no unref.
  (tabChannel as unknown as { unref?: () => void }).unref?.();
  const claimed = knownTabId();
  const claim = claimed ? (pendingClaim = randomClipboardId()) : null;
  tabChannel.onmessage = ({ data }: MessageEvent<{ type?: string; id?: string; claim?: string } | null>) => {
    if (data?.type === "claim" && typeof data.id === "string" && data.id === knownTabId() && typeof data.claim === "string" &&
      data.claim !== pendingClaim)
      tabChannel?.postMessage({ type: "taken", id: data.id, claim: data.claim });
    else if (claim && claimed && data?.type === "taken" && data.claim === claim && pendingClaim === claim && thisTabId === claimed) {
      pendingClaim = null;
      const next = adoptNewTabId();
      for (const listener of changeListeners) listener(claimed, next);
    }
  };
  if (claim) tabChannel.postMessage({ type: "claim", id: claimed, claim });
}

function stopActivityClipboardTabs() {
  tabChannel?.close();
  tabChannel = null;
}

// Registered once per evaluation of this module, which Studio evaluates once per page. A page restored from the
// back/forward cache reopens its channel and claims its ID again.
if (typeof window !== "undefined") {
  window.addEventListener("pagehide", stopActivityClipboardTabs);
  window.addEventListener("pageshow", event => { if (event.persisted) startActivityClipboardTabs(); });
  startActivityClipboardTabs();
  // A hot update in development replaces this module; its old channel must not answer the new one's claim.
  import.meta.hot?.dispose(stopActivityClipboardTabs);
}
