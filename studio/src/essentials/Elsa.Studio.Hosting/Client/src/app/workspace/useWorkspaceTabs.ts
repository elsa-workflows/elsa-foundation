import { useCallback, useEffect, useLayoutEffect, useMemo, useRef, useState, type RefObject } from "react";
import {
  authSessionEndedEvent,
  isHomeRunDetailPath,
  notifyStudioNavigationGuardReleased,
  recordHomeRunDetailOpened,
  requestStudioNavigation,
  reviewStudioNavigation,
  settleStudioNavigationReview,
  studioNavigationRequestedEvent,
  studioWorkspaceTabRequestedEvent,
  type StudioNavigationRequest,
  type StudioWorkspaceTabRequest,
  type StudioWorkspaceTabTitle
} from "@elsa-workflows/studio-sdk";
import { currentRelativeLocation, observeHistoryWrites, readHistoryTabId, withHistoryTabId } from "./history";
import {
  activateTab,
  createTab,
  defaultLocationKey,
  getActiveTab,
  homeLocation,
  insertTab,
  locationPathname,
  mergeDuplicateResources,
  moveTab,
  neighbourOf,
  removeTabs,
  setPinned,
  unqualifyLocation,
  updateTab,
  type WorkspaceState,
  type WorkspaceTab
} from "./model";
import { forgetWorkspaceTitles, readWorkspace, restoreWorkspace, writeWorkspace, type WorkspaceScope } from "./storage";

export interface WorkspaceTabsOptions {
  scope: WorkspaceScope;
  /** Adds the backend qualifier; null when the location targets another backend. */
  qualifyPath(path: string): string | null;
  /** The resource a location shows, from its route's workspace options; null for lists and unknown routes. */
  resourceKeyOf(location: string): string | null;
  /** Default title used in guard notices. */
  titleOf(tab: WorkspaceTab): string;
  contentRef: RefObject<HTMLElement | null>;
}

export interface WorkspaceTabsController {
  state: WorkspaceState;
  activeTab: WorkspaceTab;
  /** Pathname of the active tab, which is the screen the shell renders. */
  path: string;
  notice: string | null;
  dismissNotice(): void;
  navigate(path: string): void;
  open(path: string, options?: { activate?: boolean; newTab?: boolean }): void;
  activate(id: string): void;
  close(id: string): void;
  closeOthers(id: string): void;
  closeAll(): void;
  setPinned(id: string, pinned: boolean): void;
  move(id: string, toIndex: number): void;
  setTitle(id: string, title: StudioWorkspaceTabTitle | null): void;
  /** Whether the tab is active now; read inside async callbacks, unlike `state.activeId` from a render. */
  isActive(id: string): boolean;
  /** Reports unsaved or pending work of a tab until the returned function is called. */
  holdWork(id: string): () => void;
  screenKeyOf(location: string): string;
}

const unsavedNotice = (title: string) => `"${title}" has unsaved changes or a save in progress. Save or discard them before closing its tab.`;

export function useWorkspaceTabs({ scope, qualifyPath, resourceKeyOf, titleOf, contentRef }: WorkspaceTabsOptions): WorkspaceTabsController {
  const scopeKey = JSON.stringify(scope);
  const [state, setStateValue] = useState<WorkspaceState>(() => restoreWorkspace(readWorkspace(scope), unqualifyLocation(currentRelativeLocation())));
  const [notice, setNotice] = useState<string | null>(null);
  const stateRef = useRef(state);
  // The active tab's newest location, kept current from every history write so a tab is never
  // restored from a stale address (screens update filters with replaceState and no event).
  const activeLocationRef = useRef(getActiveTab(state).location);
  const navigationVersion = useRef(0);
  const displacedEntries = useRef(new Map<string, { location: string; state: unknown }>());
  const acceptedLocationRef = useRef(currentRelativeLocation());
  // Where the active tab was before a screen pushed an entry the shell has not accepted yet. A screen
  // that opens a resource another tab shows pushes first; that tab keeps this location.
  const locationBeforePushRef = useRef<string | null>(null);
  const pendingScrollRef = useRef<number | null>(null);
  const forgetTitlesRef = useRef(false);
  const heldWork = useRef(new Map<string, Set<symbol>>());
  // Tabs whose screen answered the probe itself. Such a screen can't tell when its work ends in the background.
  const probedWork = useRef(new Set<string>());
  const optionsRef = useRef({ qualifyPath, resourceKeyOf, titleOf });
  optionsRef.current = { qualifyPath, resourceKeyOf, titleOf };

  const commit = useCallback((next: WorkspaceState) => {
    stateRef.current = next;
    setStateValue(next);
  }, []);

  const screenKeyOf = useCallback((location: string) => `${locationPathname(location)}|${optionsRef.current.resourceKeyOf(location) ?? ""}`, []);

  /** Another tab already showing the resource at `location`. Lists only match on an explicit open. */
  const findShowing = useCallback((location: string, options: { excludeId?: string; matchLists: boolean }) => {
    const { resourceKeyOf: keyOf } = optionsRef.current;
    const key = keyOf(location);
    const tabs = stateRef.current.tabs.filter(tab => tab.id !== options.excludeId);
    if (key) return tabs.find(tab => keyOf(tab.location) === key);
    if (!options.matchLists) return undefined;
    const locationKey = defaultLocationKey(location);
    return tabs.find(tab => !keyOf(tab.location) && defaultLocationKey(tab.location) === locationKey);
  }, []);

  /** Makes the active tab's location the address bar entry, tagged with its tab. */
  const writeAddress = useCallback((tab: WorkspaceTab, mode: "push" | "replace") => {
    const qualified = optionsRef.current.qualifyPath(tab.location) ?? optionsRef.current.qualifyPath(homeLocation) ?? homeLocation;
    const data = withHistoryTabId(tab.historyState, tab.id);
    if (mode === "push") window.history.pushState(data, "", qualified);
    else window.history.replaceState(data, "", qualified);
    acceptedLocationRef.current = currentRelativeLocation();
    activeLocationRef.current = unqualifyLocation(acceptedLocationRef.current);
  }, []);

  const hasWork = useCallback((id: string) => probedWork.current.has(id) || heldWork.current.has(id), []);

  /**
   * Moves the workspace to another tab. Switching is not navigation, so it never asks the outgoing
   * screen's guards to block; it only probes them so the strip can mark background tabs that hold
   * unsaved or pending work that their screen didn't report through `holdWork`.
   */
  const switchTo = useCallback((id: string, mode: "push" | "replace" = "push") => {
    const current = stateRef.current;
    if (id === current.activeId || !current.tabs.some(tab => tab.id === id)) return;
    navigationVersion.current++;
    const outgoing = getActiveTab(current);
    const outgoingLocation = locationBeforePushRef.current ?? activeLocationRef.current;
    locationBeforePushRef.current = null;
    if (requestStudioNavigation(outgoingLocation, outgoingLocation, "probe")) probedWork.current.delete(outgoing.id);
    else probedWork.current.add(outgoing.id);
    let next = updateTab(current, outgoing.id, {
      location: outgoingLocation,
      scrollTop: contentRef.current?.scrollTop ?? outgoing.scrollTop,
      guarded: hasWork(outgoing.id),
      historyState: mode === "push" ? window.history.state : outgoing.historyState
    });
    next = activateTab(next, id);
    const incoming = getActiveTab(next);
    pendingScrollRef.current = incoming.scrollTop ?? 0;
    writeAddress(incoming, mode);
    commit(next);
    setNotice(null);
    if (isHomeRunDetailPath(locationPathname(incoming.location))) recordHomeRunDetailOpened();
  }, [commit, contentRef, hasWork, writeAddress]);

  const open = useCallback((path: string, options: { activate?: boolean; newTab?: boolean } = {}) => {
    const location = unqualifyLocation(path);
    const activate = options.activate ?? true;
    if (!options.newTab) {
      const existing = findShowing(location, { matchLists: true });
      if (existing) {
        if (activate) switchTo(existing.id);
        return;
      }
    }
    const tab = createTab(location);
    const next = insertTab(stateRef.current, tab);
    stateRef.current = next;
    if (activate) switchTo(tab.id);
    else commit(next);
  }, [commit, findShowing, switchTo]);

  const accept = useCallback((location: string) => {
    const traversed = unqualifyLocation(location) !== activeLocationRef.current;
    const pushedFrom = locationBeforePushRef.current;
    locationBeforePushRef.current = null;
    acceptedLocationRef.current = currentRelativeLocation();
    activeLocationRef.current = unqualifyLocation(location);
    const current = stateRef.current;
    const active = getActiveTab(current);
    // Another page starts at its top. A page that only changes its query, such as for a filter, stays where it is.
    if (locationPathname(active.location) !== locationPathname(activeLocationRef.current)) pendingScrollRef.current = 0;
    const previousLocation = pushedFrom ?? (traversed ? undefined : active.previousLocation);
    if (active.location !== activeLocationRef.current || active.previousLocation !== previousLocation) commit(updateTab(current, active.id, { location: activeLocationRef.current, previousLocation }));
  }, [commit]);

  /** Ordinary navigation replaces the active tab's screen, unless another tab already shows that resource. */
  const navigate = useCallback((nextPath: string) => {
    const owner = findShowing(unqualifyLocation(nextPath), { excludeId: stateRef.current.activeId, matchLists: false });
    if (owner) {
      switchTo(owner.id);
      return;
    }
    const origin = acceptedLocationRef.current;
    const version = ++navigationVersion.current;
    const ownerId = stateRef.current.activeId;
    settleStudioNavigationReview(reviewStudioNavigation(origin, nextPath), allowed => {
      if (!allowed || version !== navigationVersion.current || ownerId !== stateRef.current.activeId || origin !== acceptedLocationRef.current) return;
      const qualified = optionsRef.current.qualifyPath(nextPath);
      if (!qualified) return;
      window.history.pushState(withHistoryTabId(null, ownerId), "", qualified);
      accept(currentRelativeLocation());
      if (isHomeRunDetailPath(locationPathname(qualified))) recordHomeRunDetailOpened();
      window.dispatchEvent(new PopStateEvent("popstate"));
    });
  }, [accept, findShowing, switchTo]);

  /** Closes tabs, asking the active tab's guards with a `close` intent and keeping guarded background tabs. */
  const finishClose = useCallback((ids: string[], fallbackId: string | undefined, activeAllowed: boolean) => {
    const current = stateRef.current;
    const remove = new Set<string>();
    const kept: WorkspaceTab[] = [];
    for (const id of ids) {
      const tab = current.tabs.find(candidate => candidate.id === id);
      if (!tab) continue;
      if (id !== current.activeId) {
        if (tab.guarded) kept.push(tab);
        else remove.add(id);
        continue;
      }
      if (activeAllowed) remove.add(id);
      else kept.push(tab);
    }
    if (ids.length === 1 && kept.length === 1 && kept[0].id !== current.activeId) {
      // A single background tab with unfinished work comes to the front so its editor can explain itself.
      switchTo(kept[0].id);
      setNotice(unsavedNotice(optionsRef.current.titleOf(kept[0])));
      return;
    }
    setNotice(kept.length === 0 ? null : kept.length === 1 ? unsavedNotice(optionsRef.current.titleOf(kept[0])) : `${kept.length} tabs have unsaved changes or a save in progress and stayed open.`);
    if (remove.size === 0) return;
    const activeRemoved = remove.has(current.activeId);
    let next = removeTabs(current, remove);
    if (activeRemoved && fallbackId && next.tabs.some(tab => tab.id === fallbackId)) next = activateTab(next, fallbackId);
    if (!activeRemoved) {
      commit(next);
      return;
    }
    const incoming = getActiveTab(next);
    pendingScrollRef.current = incoming.scrollTop ?? 0;
    // Push, so Back returns to the closed tab's last address and reopens it.
    writeAddress(incoming, "push");
    commit(next);
  }, [commit, switchTo, writeAddress]);

  const closeMany = useCallback((ids: string[], fallbackId?: string) => {
    const current = stateRef.current;
    if (!ids.includes(current.activeId)) { finishClose(ids, fallbackId, false); return; }
    const version = ++navigationVersion.current;
    const origin = activeLocationRef.current;
    const survivor = fallbackId ? current.tabs.find(tab => tab.id === fallbackId)
      : neighbourOf({ ...current, tabs: current.tabs.filter(tab => tab.id === current.activeId || !ids.includes(tab.id)) }, current.activeId);
    settleStudioNavigationReview(reviewStudioNavigation(origin, survivor?.location ?? homeLocation, "close"), allowed => {
      if (version === navigationVersion.current && stateRef.current.activeId === current.activeId && activeLocationRef.current === origin) finishClose(ids, fallbackId, allowed);
    });
  }, [finishClose]);

  const close = useCallback((id: string) => closeMany([id]), [closeMany]);
  const closeOthers = useCallback((id: string) => closeMany(stateRef.current.tabs.filter(tab => tab.id !== id && !tab.pinned).map(tab => tab.id), id), [closeMany]);
  const closeAll = useCallback(() => {
    const unpinned = stateRef.current.tabs.filter(tab => !tab.pinned);
    const firstPinned = stateRef.current.tabs.find(tab => tab.pinned);
    closeMany(unpinned.map(tab => tab.id), firstPinned?.id);
  }, [closeMany]);

  const setTitle = useCallback((id: string, title: StudioWorkspaceTabTitle | null) => {
    const current = stateRef.current;
    const tab = current.tabs.find(candidate => candidate.id === id);
    if (!tab) return;
    const location = id === current.activeId ? activeLocationRef.current : tab.location;
    const value = title ? { title: title.title, ...(title.detail ? { detail: title.detail } : {}), screenKey: screenKeyOf(location) } : undefined;
    if (JSON.stringify(value) === JSON.stringify(tab.title)) return;
    commit(updateTab(current, id, { title: value }));
  }, [commit, screenKeyOf]);

  // The address is the active tab: tag the entry the page opened on and show a restored tab's location.
  useLayoutEffect(() => {
    const active = getActiveTab(stateRef.current);
    const qualified = optionsRef.current.qualifyPath(active.location);
    if (qualified) window.history.replaceState(withHistoryTabId(window.history.state, active.id), "", qualified);
    acceptedLocationRef.current = currentRelativeLocation();
    activeLocationRef.current = unqualifyLocation(acceptedLocationRef.current);
    pendingScrollRef.current = active.scrollTop ?? null;
  }, []);

  useEffect(() => observeHistoryWrites(() => stateRef.current.activeId, (location, tabId, kind) => {
    if (tabId !== stateRef.current.activeId) return;
    if (kind === "push") locationBeforePushRef.current ??= activeLocationRef.current;
    activeLocationRef.current = unqualifyLocation(location);
  }), []);

  // Capture phase: the shell decides which tab an entry belongs to before screens react to it. When Back
  // or Forward lands on another tab's entry, the visible screen never sees that address.
  useEffect(() => {
    const onPopState = (event: PopStateEvent) => {
      const version = ++navigationVersion.current;
      // Another Back or Forward can leave a provisional entry before its dialog settles.
      // Restore that entry's original address and state whenever the browser returns to it.
      const provisionalId = window.history.state?.["elsa.studio.pendingTraversal"];
      const displaced = displacedEntries.current.get(provisionalId);
      if (displaced) {
        window.history.replaceState(displaced.state, "", displaced.location);
        displacedEntries.current.delete(provisionalId);
      }
      const qualified = optionsRef.current.qualifyPath(currentRelativeLocation());
      if (!qualified) {
        window.history.replaceState(window.history.state, "", acceptedLocationRef.current);
        return;
      }
      if (qualified !== currentRelativeLocation()) window.history.replaceState(window.history.state, "", qualified);
      const location = unqualifyLocation(currentRelativeLocation());
      const current = stateRef.current;
      const entryTabId = readHistoryTabId(window.history.state);
      if (entryTabId && entryTabId !== current.activeId) {
        event.stopImmediatePropagation();
        const owner = findShowing(location, { matchLists: false });
        if (current.tabs.some(tab => tab.id === entryTabId)) {
          // The entry belongs to a tab that is still open: return to that tab as it is now.
          switchTo(entryTabId, "replace");
        } else if (owner) {
          // The closed tab's resource is open elsewhere: focus that tab rather than open a second editor.
          if (owner.id !== current.activeId) switchTo(owner.id, "replace");
          // Keep the active screen's newest address, which screens may have replaced without an event.
          else writeAddress({ ...owner, location: activeLocationRef.current }, "replace");
        } else {
          // The entry belongs to a closed tab: Back reopens it at that address.
          const reopened = createTab(location, Date.now(), entryTabId);
          stateRef.current = insertTab(current, reopened);
          switchTo(entryTabId, "replace");
        }
        return;
      }
      const owner = findShowing(location, { excludeId: current.activeId, matchLists: false });
      if (owner) {
        event.stopImmediatePropagation();
        // A screen that replaced its own address, such as an overview that forwards to its only draft, would forward
        // again on every visit. Its tab goes back to the page before that screen, or to the screen without its query when
        // that page is unknown or another tab shows it by now.
        const forwarded = locationBeforePushRef.current === null && activeLocationRef.current === location;
        const forwardingState = window.history.state;
        if (forwarded) activeLocationRef.current = getActiveTab(current).location;
        switchTo(owner.id, "replace");
        const left = stateRef.current.tabs.find(tab => tab.id === current.activeId);
        if (forwarded && left && !left.guarded) {
          const previous = left.previousLocation;
          commit(updateTab(stateRef.current, left.id, {
            location: previous && !findShowing(previous, { excludeId: left.id, matchLists: false }) ? previous : locationPathname(left.location),
            previousLocation: undefined,
            retained: false,
            scrollTop: 0,
            historyState: forwardingState
          }));
        }
        return;
      }
      const nextPath = locationPathname(location);
      const origin = acceptedLocationRef.current;
      // Back can change only the query, such as whose settings a page shows. A screen that pushes such an address itself
      // has already decided that its changes may go.
      const leaves = locationBeforePushRef.current === null
        ? defaultLocationKey(location) !== defaultLocationKey(activeLocationRef.current)
        : nextPath !== locationPathname(unqualifyLocation(origin));
      if (leaves) {
        const destination = currentRelativeLocation();
        const decision = reviewStudioNavigation(origin, destination);
        if (decision !== true) {
          event.stopImmediatePropagation();
          const targetState = window.history.state;
          if (decision === false) {
            window.history.pushState(withHistoryTabId(null, current.activeId), "", origin);
            accept(origin);
            return;
          }
          // Keep the mounted editor and browser address together while the shared dialog is open.
          // Preserve the destination entry and its state so approval can finish the original traversal.
          const provisional = crypto.randomUUID();
          displacedEntries.current.set(provisional, { location: destination, state: targetState });
          window.history.replaceState(withHistoryTabId({ "elsa.studio.pendingTraversal": provisional }, current.activeId), "", origin);
          void decision.then(allowed => {
            if (version !== navigationVersion.current || stateRef.current.activeId !== current.activeId || acceptedLocationRef.current !== origin || currentRelativeLocation() !== origin) return;
            displacedEntries.current.delete(provisional);
            window.history.replaceState(withHistoryTabId(targetState, current.activeId), "", destination);
            if (!allowed) {
              window.history.pushState(withHistoryTabId(null, current.activeId), "", origin);
              accept(origin);
              return;
            }
            accept(location);
            if (isHomeRunDetailPath(nextPath)) recordHomeRunDetailOpened();
            window.dispatchEvent(new PopStateEvent("popstate", { state: window.history.state }));
          });
          return;
        }
      }
      if (!entryTabId) window.history.replaceState(withHistoryTabId(window.history.state, current.activeId), "", currentRelativeLocation());
      accept(location);
      if (isHomeRunDetailPath(nextPath)) recordHomeRunDetailOpened();
    };
    window.addEventListener("popstate", onPopState, { capture: true });
    return () => window.removeEventListener("popstate", onPopState, { capture: true });
  }, [accept, commit, findShowing, switchTo, writeAddress]);

  // Tabs are restored before routes are registered, so a deep link or the restored set can hold two tabs
  // for one resource. Fold them as soon as routes can name resources, before the duplicate mounts. This
  // runs again whenever routes change; that is safe because only unmounted tabs are ever dropped.
  useLayoutEffect(() => {
    const next = mergeDuplicateResources(stateRef.current, resourceKeyOf);
    if (next !== stateRef.current) commit(next);
  }, [commit, resourceKeyOf]);

  useEffect(() => {
    const onRequest = (event: Event) => {
      const detail = (event as CustomEvent<StudioWorkspaceTabRequest>).detail;
      if (!detail || typeof detail.path !== "string" || !detail.path.startsWith("/") || detail.path.startsWith("//")) return;
      event.preventDefault();
      open(detail.path, { activate: detail.activate });
    };
    window.addEventListener(studioWorkspaceTabRequestedEvent, onRequest);
    return () => window.removeEventListener(studioWorkspaceTabRequestedEvent, onRequest);
  }, [open]);

  // Background tabs have no live guards, so the shell speaks for them before the document goes away.
  useEffect(() => {
    const protect = (event: Event) => {
      if (stateRef.current.tabs.some(tab => tab.id !== stateRef.current.activeId && tab.guarded)) event.preventDefault();
    };
    const onNavigationRequested = (event: Event) => {
      if ((event as CustomEvent<StudioNavigationRequest>).detail.intent === "reload") protect(event);
    };
    window.addEventListener("beforeunload", protect);
    window.addEventListener(studioNavigationRequestedEvent, onNavigationRequested);
    return () => {
      window.removeEventListener("beforeunload", protect);
      window.removeEventListener(studioNavigationRequestedEvent, onNavigationRequested);
    };
  }, []);

  const persist = useCallback(() => {
    const current = stateRef.current;
    const active = getActiveTab(current);
    let snapshot = updateTab(current, active.id, { location: activeLocationRef.current, scrollTop: contentRef.current?.scrollTop ?? active.scrollTop });
    if (forgetTitlesRef.current) snapshot = { ...snapshot, tabs: snapshot.tabs.map(tab => ({ ...tab, title: undefined })) };
    writeWorkspace(JSON.parse(scopeKey) as WorkspaceScope, snapshot);
  }, [contentRef, scopeKey]);

  useEffect(() => {
    persist();
  }, [persist, state]);

  useEffect(() => {
    const onPageHide = () => persist();
    const onSessionEnded = () => {
      forgetTitlesRef.current = true;
      forgetWorkspaceTitles(JSON.parse(scopeKey) as WorkspaceScope);
    };
    window.addEventListener("pagehide", onPageHide);
    window.addEventListener(authSessionEndedEvent, onSessionEnded);
    return () => {
      window.removeEventListener("pagehide", onPageHide);
      window.removeEventListener(authSessionEndedEvent, onSessionEnded);
    };
  }, [persist, scopeKey]);

  // Put the shared content area at the scroll offset of the tab or page that just opened. A remounting
  // screen may still be loading, so retry for a few frames until its content is tall enough.
  const activePath = locationPathname(getActiveTab(state).location);
  useLayoutEffect(() => {
    const target = pendingScrollRef.current;
    const content = contentRef.current;
    if (target === null || !content) return;
    pendingScrollRef.current = null;
    content.scrollTop = target;
    if (target === 0 || content.scrollTop === target) return;
    let frames = 0;
    let handle = 0;
    const retry = () => {
      content.scrollTop = target;
      if (content.scrollTop !== target && ++frames < 30) handle = window.requestAnimationFrame(retry);
    };
    handle = window.requestAnimationFrame(retry);
    return () => window.cancelAnimationFrame(handle);
  }, [contentRef, state.activeId, activePath]);

  const isActive = useCallback((id: string) => stateRef.current.activeId === id, []);
  const holdWork = useCallback((id: string) => {
    const work = Symbol();
    // Screens report from insertion effects, where React allows no state updates.
    const mark = () => queueMicrotask(() => {
      const current = stateRef.current;
      const tab = current.tabs.find(candidate => candidate.id === id);
      const guarded = hasWork(id);
      if (!tab || id === current.activeId || Boolean(tab.guarded) === guarded) return;
      commit(updateTab(current, id, { guarded }));
      if (!guarded) notifyStudioNavigationGuardReleased();
    });
    heldWork.current.set(id, (heldWork.current.get(id) ?? new Set()).add(work));
    mark();
    return () => {
      const held = heldWork.current.get(id);
      if (!held?.delete(work)) return;
      if (held.size === 0) heldWork.current.delete(id);
      mark();
    };
  }, [commit, hasWork]);

  const activeTab = getActiveTab(state);
  return useMemo(() => ({
    state,
    activeTab,
    path: locationPathname(activeTab.location),
    notice,
    dismissNotice: () => setNotice(null),
    navigate,
    open,
    activate: (id: string) => switchTo(id),
    close,
    closeOthers,
    closeAll,
    setPinned: (id: string, pinned: boolean) => commit(setPinned(stateRef.current, id, pinned)),
    move: (id: string, toIndex: number) => commit(moveTab(stateRef.current, id, toIndex)),
    setTitle,
    isActive,
    holdWork,
    screenKeyOf
  }), [activeTab, close, closeAll, closeOthers, commit, holdWork, isActive, navigate, notice, open, screenKeyOf, setTitle, state, switchTo]);
}
