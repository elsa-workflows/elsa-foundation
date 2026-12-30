import { createContext, useContext } from "react";
import type { VariableUses } from "./variableUses";

/**
 * What the editor of a graph does for the variables that a nearer editor declares. `scopeId` is their declaring
 * scope: the workflow sentinel or the container node's id. Without a provider, a rename or removal changes only the
 * declaration.
 */
export interface VariableScope {
  scopeId: string;
  /** Plans and applies the script follow-up of a committed rename (spec 1222 FR-022). Only a workflow has one. */
  onVariableRenamed?(scopeId: string, referenceKey: string, oldName: string, newName: string): void;
  uses: VariableUses;
}

export const VariableScopeContext = createContext<VariableScope | null>(null);

export function useVariableScope(): VariableScope | null {
  return useContext(VariableScopeContext);
}
