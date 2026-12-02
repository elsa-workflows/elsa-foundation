import { authSessionEndedEvent } from "@elsa-workflows/studio-sdk";
import type { ActivityReferenceResourceKind } from "./activityReferenceRemapping";

// Copied activities never leave the editor they were copied in (cross-resource transfer is deferred to spec tasks
// T034/T035). Only a record of where the last copy came from outlives it, so a paste elsewhere can say why nothing
// happened. Every tab of the browser shares the record, so it also reaches tabs opened after the copy, and it counts
// until a newer copy replaces it: its message stays true however old it is, and an expiry would bring the silent paste
// back. Like Studio's other stored records, it belongs to one backend and one signed-in principal, so another user never
// reads it, and the end of a session removes every record once the editor's code has loaded in that page.

/** The backend and principal a record belongs to. */
export interface ActivityClipboardScope {
  backend: string;
  subject: string;
  tenantId: string;
}

export interface ActivityCopyOrigin {
  resourceKind: ActivityReferenceResourceKind;
  definitionId: string;
  count: number;
  /**
   * The browser tab that copied: it survives reloads in that tab, and a new tab gets its own. A tab made with the
   * browser's "Duplicate tab" starts with a copy of the original's session, so the two share an ID, and a paste of the
   * same workflow's activities between them stays silent.
   */
  tabId: string;
}

const recordPrefix = "elsa.studio.activityClipboard.copyOrigin:";
const tabIdKey = "elsa.studio.activityClipboard.tabId";
// This page's last copy, and whether it reached the shared record.
let lastInMemory: { key: string; origin: ActivityCopyOrigin; stored: boolean } | null = null;
let thisTabId: string | null = null;

export function activityCopyOriginKey(scope?: ActivityClipboardScope) {
  return `${recordPrefix}${JSON.stringify([scope?.backend ?? "", scope?.subject || "anonymous", scope?.tenantId || "default"])}`;
}

export function currentActivityClipboardTabId() {
  if (thisTabId) return thisTabId;
  try { thisTabId = sessionStorage.getItem(tabIdKey); } catch { /* Storage is unavailable. */ }
  if (!thisTabId) {
    thisTabId = typeof crypto !== "undefined" && typeof crypto.randomUUID === "function"
      ? crypto.randomUUID()
      : `${Date.now().toString(36)}-${Math.random().toString(36).slice(2)}`;
    try { sessionStorage.setItem(tabIdKey, thisTabId); } catch { /* This page keeps its ID in memory. */ }
  }
  return thisTabId;
}

export function rememberActivityCopyOrigin(key: string, origin: ActivityCopyOrigin) {
  try {
    localStorage.setItem(key, JSON.stringify(origin));
    lastInMemory = { key, origin, stored: true };
  } catch {
    // Storage is optional; memory still covers this page. Drop an older record so no tab can report it.
    lastInMemory = { key, origin, stored: false };
    try { localStorage.removeItem(key); } catch { /* Storage is unavailable. */ }
  }
}

export function readActivityCopyOrigin(key: string): ActivityCopyOrigin | null {
  // The shared record is the latest copy in any tab. Memory stands in for it only when storage cannot be read, or for
  // a copy this page could not store; a record removed elsewhere (another tab's failed write, a sign-out) stays gone.
  const own = lastInMemory?.key === key ? lastInMemory : null;
  let raw: string | null;
  try { raw = localStorage.getItem(key); } catch { return own?.origin ?? null; }
  try {
    const stored = JSON.parse(raw ?? "null") as Partial<ActivityCopyOrigin> | null;
    if (stored && typeof stored.definitionId === "string" && typeof stored.resourceKind === "string" &&
      typeof stored.count === "number" && typeof stored.tabId === "string")
      return stored as ActivityCopyOrigin;
  } catch { /* The record is unreadable. */ }
  return own && !own.stored ? own.origin : null;
}

/** Removes every copy-origin record, for every backend and principal. Studio calls it when a session ends. */
export function clearActivityCopyOrigins() {
  lastInMemory = null;
  try {
    for (let index = localStorage.length - 1; index >= 0; index--) {
      const key = localStorage.key(index);
      if (key?.startsWith(recordPrefix)) localStorage.removeItem(key);
    }
  } catch { /* Storage is unavailable. */ }
}

// Registered once per evaluation of this module, which Studio evaluates once per page.
if (typeof window !== "undefined") window.addEventListener(authSessionEndedEvent, clearActivityCopyOrigins);
