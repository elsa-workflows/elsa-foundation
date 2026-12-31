import { createContext, useContext, useMemo, useState, useSyncExternalStore } from "react";
import type { StudioActivityInputDescriptor } from "@elsa-workflows/studio-sdk";
import { canonicalizeStateForWire } from "../workflow-model/activityInputWire";
import { findActivityNode, type ActivityCatalogLookup } from "../workflow-model/workflowAdapter";
import type { ActivityNode, ValidationError } from "../workflow-model/workflowTypes";
import { stableJson } from "../shared/stableJson";
import { UNSAVED_INPUT_TYPE } from "../validation/validationDiagnostics";
import { getInputPropertyName } from "./activityProperties";

interface InputDraft {
  nodeId: string;
  property: string;
  referenceKey: string;
  label: string;
  /** The stored input that the draft belongs to. After another change to it, such as Undo, the draft is out of date. */
  stored: string;
  content: unknown;
}

/**
 * What authors typed in the inputs of activities that can't be saved yet, such as invalid JSON. An editor page keeps it
 * while it is open, because the property panel comes and goes with the selected activity and tab.
 */
export class InputDrafts {
  readonly #drafts = new Map<string, InputDraft>();
  readonly #listeners = new Set<() => void>();
  #snapshot: readonly InputDraft[] = [];

  read<Content>(activity: unknown, input: StudioActivityInputDescriptor): Content | null {
    const draft = this.#drafts.get(draftKey(activity, input));
    return draft && draft.stored === storedInput(activity, draft.property) ? draft.content as Content : null;
  }

  write(activity: unknown, input: StudioActivityInputDescriptor, content: unknown) {
    const property = getInputPropertyName(input);
    const key = draftKey(activity, input);
    const stored = storedInput(activity, property);
    const known = this.#drafts.get(key)?.stored === stored;
    this.#drafts.set(key, { nodeId: nodeIdOf(activity), property, referenceKey: input.referenceKey?.trim() || input.name,
      label: input.displayName || input.name, stored, content });
    // The page only needs to know which inputs have a draft, not every key press.
    if (!known) this.#publish();
  }

  clear(activity: unknown, input: StudioActivityInputDescriptor) {
    if (this.#drafts.delete(draftKey(activity, input))) this.#publish();
  }

  readonly subscribe = (listener: () => void) => {
    this.#listeners.add(listener);
    return () => { this.#listeners.delete(listener); };
  };

  readonly getSnapshot = () => this.#snapshot;

  #publish() {
    this.#snapshot = [...this.#drafts.values()];
    for (const listener of this.#listeners) listener();
  }
}

const InputDraftsContext = createContext<InputDrafts | null>(null);
export const InputDraftsProvider = InputDraftsContext.Provider;

/** The drafts of the page around the editor. Without a page that keeps them, they live as long as the editor. */
export function useInputDrafts() {
  const [own] = useState(() => new InputDrafts());
  return useContext(InputDraftsContext) ?? own;
}

/** One error for each input of the workflow that holds something that can't be saved yet. */
export function useUnsavedInputErrors(drafts: InputDrafts, root: ActivityNode | null | undefined, catalog: ActivityCatalogLookup): ValidationError[] {
  const unsaved = useSyncExternalStore(drafts.subscribe, drafts.getSnapshot);
  return useMemo(() => unsaved.flatMap(({ nodeId, property, referenceKey, label, stored }) => {
    const node = findActivityNode(root, nodeId, catalog);
    return node && storedInput(node, property) === stored
      ? [{ type: UNSAVED_INPUT_TYPE, message: `The changes to ${label} can't be saved yet.`, path: `${nodeId}/inputs/${referenceKey}` }] : [];
  }), [catalog, root, unsaved]);
}

function draftKey(activity: unknown, input: StudioActivityInputDescriptor) {
  return `${nodeIdOf(activity)}\u001f${getInputPropertyName(input)}`;
}

function nodeIdOf(activity: unknown) {
  const { nodeId, id } = (activity ?? {}) as { nodeId?: unknown; id?: unknown };
  return String(nodeId ?? id ?? "activity");
}

/** The input as it is saved. Saving turns some values into JSON text, which is not a change by the author. */
function storedInput(activity: unknown, property: string) {
  const value = (activity as Record<string, unknown> | null | undefined)?.[property] ?? null;
  return stableJson(canonicalizeStateForWire({ rootActivity: {
    nodeId: "", activityVersionId: "", inputs: [], outputs: [], structure: null, [property]: value
  } }).rootActivity);
}
