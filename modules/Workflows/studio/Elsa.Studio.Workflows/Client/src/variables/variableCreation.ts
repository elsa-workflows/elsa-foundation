import { createContext, useContext } from "react";
import type { DeclarationOptions } from "../declarations/useDeclarationOptions";
import { isArgumentTypeCompatible } from "../expressions/workflowReferenceAuthoring";
import { isJsonTypeName } from "../workflow-model/jsonType";
import type { ArgumentType, VariableDefinition } from "../workflow-model/workflowTypes";

/** Lets a step declare the variable it needs. Without a provider, a step only offers what exists. */
export interface VariableCreation {
  options: DeclarationOptions;
  /** The names that are taken in the scope that gets the variable. */
  names: string[];
  /** Declares the variable for the whole workflow or activity, in one undo step with what the step changes next. */
  add(variable: VariableDefinition): void;
}

export const VariableCreationContext = createContext<VariableCreation | null>(null);

export function useVariableCreation(): VariableCreation | null {
  return useContext(VariableCreationContext);
}

/** The value that a step reads from a variable or writes to it. */
export interface VariableValue {
  typeName: string;
  collectionKind?: string | null;
  /** The rule by which the server accepts a variable of the type here. */
  fits(type: ArgumentType): boolean;
}

/** The type for a new variable that holds the value. Null when this host has none, or when its types are not known. */
export function variableTypeFor(value: VariableValue | undefined, { types, collectionKindsFor }: DeclarationOptions): ArgumentType | null {
  const all = (types ?? []).flatMap(({ value: alias }) => collectionKindsFor(alias).map(collectionKind => ({ alias, collectionKind })));
  if (!value) return all.find(type => type.alias === "String" && type.collectionKind === "Single") ?? all[0] ?? null;
  const kind = (value.collectionKind ?? "Single").toLowerCase();
  const sameKind = all.filter(type => type.collectionKind.toLowerCase() === kind && value.fits(type));
  // Every type fits a JSON value, but only JSON holds all of it.
  return sameKind.find(type => isJsonTypeName(type.alias) === isJsonTypeName(value.typeName)) ?? sameKind[0] ?? null;
}

/** For places where the server converts between a variable and the value. */
export const convertibleValue = (typeName: string, collectionKind?: string | null): VariableValue =>
  ({ typeName, collectionKind, fits: type => isArgumentTypeCompatible(type, typeName, collectionKind) });
