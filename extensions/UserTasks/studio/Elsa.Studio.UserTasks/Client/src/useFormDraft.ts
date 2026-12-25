import { useCallback, useRef, useState } from "react";
import { useStudioWorkspaceRetainedEffect, type ElsaStudioModuleApi } from "@elsa-workflows/studio-sdk";
import { discardFormDraft, isConflict, message, publishForm, saveFormDraft, type FormDefinition, type TaskForm } from "./taskApi";

const autosaveDelayMs = 1200;
const same = (left: TaskForm, right: TaskForm) => JSON.stringify(left) === JSON.stringify(right);

export const currentForm = (definition: FormDefinition) => (definition.draft?.form ?? definition.latestPublished?.form)!;

/**
 * Holds the edits to an opened form and writes them to the server. Every write names the revision that the one before
 * it returned, so they run one after the other.
 */
export function useFormDraft(api: ElsaStudioModuleApi, opened: FormDefinition, autosave: boolean) {
  const id = opened.id;
  const [definition, setDefinition] = useState(opened);
  const [form, setForm] = useState(() => currentForm(opened));
  const [saved, setSaved] = useState(form);
  const [saving, setSaving] = useState(false);
  const [failure, setFailure] = useState<{ message: string; conflict: boolean } | null>(null);
  const latest = useRef({ form, saved, revision: opened.revision });
  const lastWrite = useRef<Promise<unknown>>(Promise.resolve());

  const change = useCallback((update: Partial<TaskForm>) => {
    latest.current.form = { ...latest.current.form, ...update };
    setForm(latest.current.form);
    // The user undid the edit that could not be saved.
    if (same(latest.current.form, latest.current.saved)) setFailure(current => current?.conflict ? current : null);
  }, []);

  const write = useCallback(<T>(operation: () => Promise<T>) => {
    const result = lastWrite.current.then(operation).catch(cause => {
      if (isConflict(cause)) setFailure({ message: message(cause), conflict: true });
      throw cause;
    });
    lastWrite.current = result.catch(() => undefined);
    return result;
  }, []);
  const accept = useCallback((next: FormDefinition, sent: TaskForm) => {
    latest.current.saved = sent;
    latest.current.revision = next.revision;
    setSaved(sent);
    setDefinition(next);
    setFailure(null);
  }, []);

  /** Returns whether the server now holds every edit. */
  const save = useCallback((): Promise<boolean> => write(async () => {
    while (!same(latest.current.form, latest.current.saved)) {
      const sent = latest.current.form;
      setSaving(true);
      try {
        accept(await saveFormDraft(api, id, sent, latest.current.revision), sent);
      } catch (cause) {
        // The user undid the edit in the meantime, so nothing is left to save.
        if (!isConflict(cause) && same(latest.current.form, latest.current.saved)) continue;
        setFailure({ message: message(cause), conflict: isConflict(cause) });
        return false;
      } finally {
        setSaving(false);
      }
    }
    return true;
  }), [accept, api, id, write]);

  const publish = () => write(async () => {
    const { form: sent, revision } = latest.current;
    const latestPublished = await publishForm(api, id, sent, revision);
    // Brings in the version number that the server gave it.
    change(latestPublished.form);
    accept({ tenantId: latestPublished.tenantId, id, latestPublished, draft: null, revision: revision + 1 }, latest.current.form);
  });
  const discard = () => write(() => discardFormDraft(api, id, latest.current.revision));

  const dirty = !same(form, saved);
  const saveSoon = autosave && dirty && !failure;
  // Also saves an edit made just before the user went to another tab.
  useStudioWorkspaceRetainedEffect(() => {
    if (!saveSoon) return;
    const timer = window.setTimeout(() => void save(), autosaveDelayMs);
    return () => window.clearTimeout(timer);
  }, [form, save, saveSoon]);

  return { definition, form, change, dirty, saving, saveSoon, failure, save, publish, discard };
}
