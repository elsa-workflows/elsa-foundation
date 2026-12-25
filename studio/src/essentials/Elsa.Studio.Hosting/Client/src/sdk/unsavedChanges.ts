import { useCallback, useEffect, useInsertionEffect, useLayoutEffect, useRef } from "react";
import { notifyStudioNavigationGuardReleased, studioNavigationRequestedEvent, type StudioDialogApi, type StudioNavigationRequest } from ".";
import { useStudioWorkspaceRetainedEffect, useStudioWorkspaceTab } from "./workspaceTabs";

export interface StudioUnsavedChangesOptions {
  /** The screen holds changes that were not saved. Leaving asks first. */
  dirty: boolean;
  /** A save is in progress. Leaving waits until it ends. */
  saving?: boolean;
  /**
   * For a screen that saves by itself: leaving saves what is left, and asks only when this returns false. Leave it out
   * while the screen holds edits that it doesn't cover.
   */
  save?(): Promise<boolean>;
  dialogs: Pick<StudioDialogApi, "confirm">;
  /** Lower-case name of what is being edited, such as "secret". */
  subject: string;
}

/**
 * Protects unsaved changes when the user leaves the screen: through navigation, by closing its workspace tab or by
 * closing the browser. A screen's own way out, such as a breadcrumb or Cancel, only has to navigate.
 *
 * Returns a function that ends the protection for good. Call it after a save that itself leaves the screen, such as
 * creating an item: the form still holds the values then.
 */
export function useStudioUnsavedChanges({ dirty, saving = false, save, dialogs, subject }: StudioUnsavedChangesOptions) {
  const state = useRef({ dirty, saving, save, dialogs, subject });
  state.current = { dirty, saving, save, dialogs, subject };
  const released = useRef(false);
  const guarded = dirty || saving;
  const tab = useStudioWorkspaceTab();
  const inTab = tab !== null;
  const releaseTab = useRef<(() => void) | undefined>(undefined);
  // An insertion effect also runs while the tab is in the background, so a save that ends there clears its mark.
  useInsertionEffect(() => {
    if (!guarded || released.current) return;
    releaseTab.current = tab?.holdWork();
    return () => releaseTab.current?.();
  }, [guarded]);
  // Declared before the release below, so that a removed screen is no longer listening when the host asks again.
  useLayoutEffect(() => {
    if (!guarded) return;
    const held = () => !released.current && (state.current.dirty || state.current.saving);
    let mounted = true;
    const guard = (event: Event) => {
      if (!held()) return;
      const { intent, confirmWith } = (event as CustomEvent<StudioNavigationRequest>).detail;
      if (intent === "probe" && inTab) return;
      if (state.current.saving && !state.current.save || intent === "probe" || !confirmWith) {
        event.preventDefault();
        return;
      }
      confirmWith(async () => {
        const { save } = state.current;
        // The user can start an edit that the save doesn't cover while it runs.
        if (save && await save() && state.current.save) return true;
        return await state.current.dialogs.confirm({
          title: "Discard unsaved changes?", message: `Your changes to this ${state.current.subject} will be lost.`,
          confirmLabel: "Discard changes", cancelLabel: "Keep editing", tone: "danger"
        }) && mounted && !state.current.saving;
      });
    };
    const unload = (event: Event) => { if (held()) event.preventDefault(); };
    window.addEventListener(studioNavigationRequestedEvent, guard);
    window.addEventListener("beforeunload", unload);
    return () => {
      mounted = false;
      window.removeEventListener(studioNavigationRequestedEvent, guard);
      window.removeEventListener("beforeunload", unload);
    };
  }, [guarded, inTab]);
  useEffect(() => { if (!guarded) notifyStudioNavigationGuardReleased(); }, [guarded]);
  // A screen in a background tab still holds its changes, so only its removal releases them.
  useStudioWorkspaceRetainedEffect(() => notifyStudioNavigationGuardReleased, []);
  return useCallback(() => {
    released.current = true;
    releaseTab.current?.();
    notifyStudioNavigationGuardReleased();
  }, []);
}
