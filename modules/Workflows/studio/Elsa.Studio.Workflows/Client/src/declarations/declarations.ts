import { isJsonTypeName } from "../workflow-model/jsonType";
import {
  createInput,
  createOutput,
  createVariable,
  numberTextError,
  parseWorkflowInputDefault,
  readArgumentType,
  readStringField,
  readVariableDefault,
  readWorkflowInputDefault,
  referenceKeyKeys,
  shortenTypeName,
  updateInput,
  updateOutput,
  updateVariable,
  variableNameKeys
} from "../workflow-model/workflowProperties";
import type { ArgumentType, CollectionKind, VariableDefinition, WorkflowInput, WorkflowOutput } from "../workflow-model/workflowTypes";
import { collectionDefaultTokens, collectionItemError, collectionItemText } from "./defaultTokens";
import type { DeclarationOptions } from "./useDeclarationOptions";

export type DeclarationNoun = "variable" | "input" | "output";
/** A variable, input or output as the draft holds it, with fields that Studio doesn't know. */
export type Declaration = Record<string, unknown>;

export const collectionKindLabels: Record<CollectionKind, string> = { Single: "One value", List: "List", Array: "Array", HashSet: "Set" };

export function createDeclaration(noun: DeclarationNoun, alias: string | undefined): Declaration {
  const create = { variable: createVariable, input: createInput, output: createOutput }[noun];
  return { ...create({ name: "", alias }) };
}

export function updateDeclaration(noun: DeclarationNoun, item: Declaration, patch: Declaration): Declaration {
  switch (noun) {
    case "variable": return updateVariable(item as VariableDefinition, patch);
    case "input": return updateInput(item as WorkflowInput, patch);
    case "output": return updateOutput(item as WorkflowOutput, patch);
  }
}

export const readName = (item: Declaration) => readStringField(item, variableNameKeys);

export const readKey = (item: Declaration) => readStringField(item, referenceKeyKeys);

export const isCollection = (type: ArgumentType) => type.collectionKind !== "Single";

export function describeType({ alias, collectionKind }: ArgumentType, { types }: DeclarationOptions) {
  const known = types?.find(type => type.value === alias)?.label;
  const name = known ?? (alias ? `${shortenTypeName(alias)}${types ? " (unresolved)" : ""}` : "No type");
  return collectionKind === "Single" ? name : `${collectionKindLabels[collectionKind]} of ${name}`;
}

/** The control for one value of the type, also for each item of a collection. */
export function valueEditor(type: ArgumentType, options: DeclarationOptions) {
  return isCollection(type) && isJsonTypeName(type.alias) ? "json" : options.editorFor(type.alias);
}

/** Null when there is no default, which is not the same as an empty text. */
function readDefaultText(noun: DeclarationNoun, item: Declaration, editor: string): string | null {
  if (noun === "output") return null;
  if (noun === "input") return item.defaultValue === undefined ? null : readWorkflowInputDefault(item.defaultValue, editor);
  const { default: value } = item as VariableDefinition;
  return value?.value == null ? null : readVariableDefault(value, editor);
}

export function summarizeDefault(noun: DeclarationNoun, item: Declaration, options: DeclarationOptions): string | null {
  const type = readArgumentType(item);
  const editor = valueEditor(type, options);
  const text = readDefaultText(noun, item, isCollection(type) ? "" : editor);
  if (text === null) return null;
  const items = isCollection(type) ? collectionDefaultTokens(text) : null;
  if (items) return items.length === 0 ? "Empty" : items.length > 2 ? `${items.length} items` : items.map(token => collectionItemText(token, editor)).join(", ");
  if (editor === "checkbox") return text.toLowerCase() === "true" ? "True" : text.toLowerCase() === "false" ? "False" : text;
  return text === "" ? "Empty text" : text;
}

/** The patch that gives a declaration another type. It drops a default that is no value of that type. */
export function changeType(noun: DeclarationNoun, item: Declaration, next: ArgumentType, options: DeclarationOptions): { patch: Declaration; defaultCleared: boolean } {
  const current = readArgumentType(item);
  const editor = valueEditor(current, options);
  const text = readDefaultText(noun, item, isCollection(current) ? "" : editor);
  // A default that is null or an expression can only be judged by the server.
  if (text === null || !isWritten(noun, item) || (current.alias === next.alias && isCollection(current) === isCollection(next))) return { patch: { type: next }, defaultCleared: false };
  if (!defaultFits(noun, text, current, editor, next, valueEditor(next, options)))
    return { patch: { type: next, ...(noun === "input" ? { defaultValue: undefined, defaultSyntax: undefined } : { default: null }) }, defaultCleared: true };
  const patch = noun === "input" && !isCollection(next)
    ? { type: next, defaultValue: parseWorkflowInputDefault({ type: next } as WorkflowInput, text, valueEditor(next, options)).value }
    : { type: next };
  return { patch, defaultCleared: false };
}

function isWritten(noun: DeclarationNoun, item: Declaration) {
  const syntax = noun === "input" ? item.defaultSyntax : (item as VariableDefinition).default?.expressionType;
  return item.defaultValue !== null && (!syntax || syntax === "Literal" || syntax === "Object");
}

function defaultFits(noun: DeclarationNoun, text: string, current: ArgumentType, currentEditor: string, next: ArgumentType, nextEditor: string) {
  if (isCollection(current) !== isCollection(next)) return false;
  // Only the server knows the text formats of other types, such as a duration.
  const known = next.alias === "String" || (nextEditor !== "text" && nextEditor !== "none");
  if (isCollection(next)) return known && (collectionDefaultTokens(text)?.every(token => collectionItemError(token, nextEditor, next.alias) === null) ?? false);
  // JSON text and plain text are stored in different ways.
  if ((currentEditor === "json") !== (nextEditor === "json")) return false;
  // A variable keeps the text of its number, so the number doesn't have to be one that JavaScript can hold.
  if (noun === "variable" && nextEditor === "number") return !numberTextError(next.alias, text);
  return known && !parseWorkflowInputDefault({ type: next } as WorkflowInput, text, nextEditor).error;
}
