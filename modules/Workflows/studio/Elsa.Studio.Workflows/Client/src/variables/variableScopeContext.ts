import { createContext, useContext } from "react";

/**
 * What the editor of a workflow does for the variables that a nearer editor declares. `scopeId` is their declaring
 * scope: the workflow sentinel or the container node's id. Without a provider, a rename or removal changes only the
 * declaration.
 */
export interface VariableScope {
  scopeId: string;
  /** Plans and applies the script follow-up of a committed rename (spec 1222 FR-022). */
  onVariableRenamed(scopeId: string, referenceKey: string, oldName: string, newName: string): void;
  /** Names the places that need the variable, as the draft is when this is called. */
  findUses(scopeId: string, referenceKey: string, name: string): Promise<string[]>;
}

export const VariableScopeContext = createContext<VariableScope | null>(null);

export function useVariableScope(): VariableScope | null {
  return useContext(VariableScopeContext);
}
