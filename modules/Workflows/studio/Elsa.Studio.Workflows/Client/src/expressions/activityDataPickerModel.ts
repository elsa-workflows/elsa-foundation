import type { StudioExpressionDescriptor } from "@elsa-workflows/studio-sdk";
import { readActivityDataParameterSource, type ActivityDataBinding, ActivityDataContextResult, ActivityDataShape, ActivityDataSourceFacts, ActivityDataType } from "./activityDataSelectionApi";
import { formatTypeName } from "../activity-properties/activityProperties";
import { describeOutput, describeReferenceFinding, describeUnavailableSource, type ActivityDataProducerDescription } from "./activityDataSelection";

/** Pure, currently unwired member-picker model (spec 1215, #4309 S2). No function constructs an authored binding. */
export type ActivityDataFamily = "results" | "inputs" | "request" | "variables" | "other";
type MemberKind = "ActivityResultMember" | "VariableMember" | "WorkflowRequestMember" | "InputMember";
export interface ActivityDataMemberReference {
  kind: MemberKind;
  memberPath: readonly string[];
  producerNodeId?: string;
  projectionKey?: string;
  isOptional?: boolean;
  referenceKey?: string;
  declaringScopeId?: string;
  memberKey?: string;
}
interface SourceIdentity {
  role: "ActivityResult" | "Input" | "WorkflowRequest" | "Variable";
  key: string;
  scope?: string;
  projection?: string;
}
export interface ActivityDataPickerLabels {
  describeActivity(nodeId: string): ActivityDataProducerDescription | null;
  describeScope?(scopeId: string): string | null;
  readOnly?: boolean;
  expressionType?: string;
  /** The host splits a binding's member path on '.' (see ActivityDataSelectionHost.plainMemberNames); not set for expression insertion. */
  plainMemberNames?: boolean;
}
export interface ActivityDataPickerOption {
  source: ActivityDataSourceFacts;
  /** The full name, such as "Http Endpoint › Route Data". */
  label: string;
  /** The name within its group, such as "Route Data". */
  name: string;
  /** Where the value comes from, for a group that mixes sources. */
  origin: string;
  disambiguation: string | null;
  shadowed: boolean;
  typeLabel: string | null;
  /** Whether the value can have parts to choose. Any other value is chosen as a whole at once. */
  hasParts: boolean;
  unavailableReason: string | null;
}

export const activityDataMemberDescriptors: readonly StudioExpressionDescriptor[] = [
  ["ActivityResultMember", "Activity output member"], ["VariableMember", "Variable member"],
  ["WorkflowRequestMember", "Request member"], ["InputMember", "Input member"]
].map(([type, displayName]) => ({ type: type!, displayName: displayName!, editingMode: "reference" }));

/** Bounds match ActivityDataMemberPath: UTF-16 units, not code points; punctuation and empty names are literal. */
export function isActivityDataMemberPath(value: unknown, allowWhole = false): value is string[] {
  return Array.isArray(value) && (allowWhole || value.length > 0) && value.length <= 64 &&
    Array.from(value).every(segment => typeof segment === "string") && value.reduce((size, segment) => size + segment.length, 0) <= 4096;
}
/** The guidance a host that splits member paths on '.' gives for a member it cannot name; the engine says the same at publish. */
export const plainMemberNameGuidance = "This host can't name a member that contains a dot or is empty. Read the whole value and select the member in an expression.";
/** Whether a host that splits member paths on '.' can name this member segment. */
export function isPlainMemberName(segment: string) {
  return segment !== "" && !segment.includes(".");
}
export function appendActivityDataMember(path: readonly string[], segment: string): string[] | null {
  const next = [...path, segment];
  return isActivityDataMemberPath(path, true) && isActivityDataMemberPath(next) ? next : null;
}
export function parentActivityDataMemberPath(path: readonly string[]): string[] | null {
  return isActivityDataMemberPath(path, true) ? path.slice(0, -1) : null;
}
export function activityDataBreadcrumbs(path: readonly string[]) {
  if (!isActivityDataMemberPath(path, true)) return [];
  return [{ key: "[]", label: "Whole value", memberPath: [] as string[] }, ...path.map((segment, index) => {
    const memberPath = path.slice(0, index + 1);
    return { key: JSON.stringify(memberPath), label: memberLabel(segment), memberPath };
  })];
}

export function readActivityDataMemberReference(binding: ActivityDataBinding): ActivityDataMemberReference | null {
  const value = record(binding.value);
  if (!value || Object.prototype.hasOwnProperty.call(value, "path") || !isActivityDataMemberPath(value.memberPath)) return null;
  const memberPath = [...value.memberPath];
  switch (binding.expressionType) {
    case "ActivityResultMember":
      return text(value.producerNodeId) && text(value.projectionKey) && value.producerScopeId == null &&
        (value.isOptional === undefined || typeof value.isOptional === "boolean")
        ? { kind: binding.expressionType, producerNodeId: value.producerNodeId, projectionKey: value.projectionKey, isOptional: value.isOptional === true, memberPath } : null;
    case "VariableMember":
      return text(value.referenceKey) && text(value.declaringScopeId)
        ? { kind: binding.expressionType, referenceKey: value.referenceKey, declaringScopeId: value.declaringScopeId, memberPath } : null;
    case "WorkflowRequestMember":
      return text(value.memberKey) ? { kind: binding.expressionType, memberKey: value.memberKey, memberPath } : null;
    case "InputMember":
      return text(value.referenceKey) ? { kind: binding.expressionType, referenceKey: value.referenceKey, memberPath } : null;
    default: return null;
  }
}

export interface ActivityDataPickerGroup {
  key: string;
  label: string;
  options: ActivityDataPickerOption[];
}

/**
 * Group order is presentation; order within each group is the server's, including nearest-scope-first variables.
 * Values with the type of the input come first, because they need no conversion.
 */
export function groupActivityDataSources(result: ActivityDataContextResult, labels: ActivityDataPickerLabels): ActivityDataPickerGroup[] {
  if (!current(result, labels)) return [];
  const families: { family: ActivityDataFamily; label: string; options: ActivityDataPickerOption[] }[] = [
    { family: "results", label: "Activity outputs", options: [] }, { family: "inputs", label: "Workflow inputs", options: [] },
    { family: "request", label: "Request members", options: [] }, { family: "variables", label: "Variables", options: [] },
    { family: "other", label: "Unavailable sources", options: [] }
  ];
  const nearest = new Map<string, string>();
  for (const source of result.sources) {
    if (protectedShape(source.shape) || isEmptyResult(source)) continue;
    const identity = sourceFactIdentity(source, labels);
    const family = familyOf(source, identity);
    const scope = identity?.scope;
    const option: ActivityDataPickerOption = {
      source, label: sourceLabel(source, labels), name: sourceName(source, labels), origin: sourceOrigin(source, family, labels), disambiguation: null,
      shadowed: family === "variables" && !!scope && nearest.has(source.displayName) && nearest.get(source.displayName) !== scope,
      typeLabel: activityDataTypeLabel(source.type), hasParts: hasActivityDataParts(source.shape), unavailableReason: sourceReason(result, source, labels)
    };
    if (family === "variables" && scope && !nearest.has(source.displayName)) nearest.set(source.displayName, scope);
    families.find(group => group.family === family)!.options.push(option);
  }
  for (const family of families) for (const option of family.options) {
    const duplicate = family.options.some(other => other !== option && other.label === option.label);
    const identity = sourceFactIdentity(option.source, labels);
    if (duplicate || identity?.role === "ActivityResult" && labels.describeActivity(identity.key)?.sharesLabel) {
      const sameScope = family.options.some(other => other !== option && other.label === option.label &&
        sourceFactIdentity(other.source, labels)?.scope === identity?.scope);
      const sameScopeLabel = identity?.scope && family.options.some(other => {
        const otherScope = sourceFactIdentity(other.source, labels)?.scope;
        return other !== option && other.label === option.label && otherScope && otherScope !== identity.scope &&
          scopeLabel(otherScope, labels) === scopeLabel(identity.scope!, labels);
      });
      option.disambiguation = identity?.scope
        ? `${scopeLabel(identity.scope, labels)}${sameScopeLabel ? ` (${identity.scope})` : ""}${sameScope ? ` · ${identity.key}` : ""}` : identity?.key ?? option.source.id;
    }
    if (family.options.some(other => other !== option && other.source.id === option.source.id))
      option.unavailableReason = "This source identity is ambiguous.";
  }
  const sameType: ActivityDataPickerGroup = { key: "same-type", label: "Same type as this input", options: [] };
  const groups = new Map<string, ActivityDataPickerGroup>();
  for (const { family, label, options } of families) for (const option of options) {
    if (!labels.expressionType && !option.unavailableReason && isSameActivityDataType(option.source.type, result.target?.type)) {
      sameType.options.push(option);
      continue;
    }
    const producer = family === "results" ? option.source.activityResultSource?.producerNodeId : undefined;
    const key = producer ? `${family}:${producer}` : family;
    const group = groups.get(key) ?? { key, label: producer ? withDisambiguation(option.origin, option) : label, options: [] };
    group.options.push(option);
    groups.set(key, group);
  }
  return [sameType, ...groups.values()].filter(group => group.options.length > 0);
}

/** The name of an activity or a value, with what tells it apart from another one with the same name. */
export function withDisambiguation(name: string, option: Pick<ActivityDataPickerOption, "disambiguation">) {
  return option.disambiguation ? `${name} · ${option.disambiguation}` : name;
}

/** The supplied shape describes the focused path, not a root type locally treated as a leaf contract. */
export function activityDataMemberBrowser(result: ActivityDataContextResult, sourceId: string,
  path: readonly string[], labels: ActivityDataPickerLabels) {
  const candidates = result.sources.filter(source => source.id === sourceId);
  const source = candidates.length === 1 ? candidates[0] : undefined;
  const shape = source?.shape;
  const identity = source ? sourceFactIdentity(source, labels) : null;
  const value = record(source?.binding?.value);
  const returnedPath = labels.expressionType ? source?.parameterPath ?? [] : source?.binding ? readActivityDataMemberReference(source.binding)?.memberPath ?? [] : [];
  // Expression insertion offers whole values only where the server does not enable member reads (owner decision, 17 Nov).
  const navigable = !labels.expressionType || result.memberReadsEnabled === true;
  const unsupported = !labels.expressionType && (identity?.role === "ActivityResult" && value?.producerScopeId != null ||
    identity?.role === "WorkflowRequest" && value?.path != null);
  const reason = !current(result, labels) ? "This input cannot select data here."
    : (labels.expressionType ? result.expressionParametersEnabled !== true : result.memberReadsEnabled !== true) ? (labels.expressionType ? "This server does not support expression data insertion." : "Member selection is not enabled on this server.")
    : !navigable && path.length > 0 ? "Member selection is not enabled on this server."
    : !isActivityDataMemberPath(path, true) ? "The member path exceeds the supported bounds."
    : !source ? "This source is no longer available unambiguously."
    : JSON.stringify(returnedPath) !== JSON.stringify(path) ? "Load the current member path before browsing it."
    : protectedShape(shape) ? "This source is protected."
    : sourceReason(result, source, labels) ?? (unsupported ? "This source does not support member selection." : null);
  const container = shape?.kind !== "scalar" && shape?.kind !== "collection";
  const allowLiteral = !reason && navigable && container && (shape?.kind === "map" || shape?.state !== "known");
  const members = reason || !container || !navigable ? [] : (shape?.members ?? []).flatMap(member => {
    const memberPath = appendActivityDataMember(path, member.serializedName);
    const unavailableReason = labels.plainMemberNames && !isPlainMemberName(member.serializedName) ? plainMemberNameGuidance : null;
    return memberPath && !protectedShape(member.shape)
      ? [{ ...member, memberPath, key: JSON.stringify(memberPath), hasParts: hasActivityDataParts(member.shape), unavailableReason }] : [];
  });
  return { members, allowLiteral, reason, state: reason ? "unavailable" : shape?.state ?? "unknown",
    information: reason ?? (!navigable ? null : shape?.kind === "collection" ? "Collections are selected as a whole; indexing and fan-out are not supported."
      : shape?.kind === "scalar" ? "This value has no object members."
      : allowLiteral ? "Type the name of a member. Upper and lower case matter."
      : shape?.state === "known" ? null : "The member shape is not known."),
    typeLabel: reason ? null : activityDataTypeLabel(shape?.type),
    typeKnowledge: !reason && identity?.role === "ActivityResult" && shape?.state === "known" && shape.type ? "known" : "deferred"
  };
}

export function describeActivityDataMember(binding: ActivityDataBinding, sources: ActivityDataSourceFacts[],
  labels: ActivityDataPickerLabels, selectedShape?: ActivityDataShape | null) {
  const member = readActivityDataMemberReference(binding);
  const identity = sourceIdentity(binding);
  if (!member || !identity) return null;
  const source = sources.find(candidate => !protectedShape(candidate.shape) && sameIdentity(identity, sourceIdentity(candidate.binding)));
  let label = referenceSourceLabel(source, identity, labels);
  if (identity.role === "ActivityResult" && labels.describeActivity(identity.key)?.sharesLabel || sources.some(candidate => {
    const other = sourceIdentity(candidate.binding);
    return other && !sameIdentity(identity, other) && referenceSourceLabel(candidate, other, labels) === label;
  })) label += ` · ${identity.scope ? `${identity.scope}:` : ""}${identity.key}${identity.projection ? `:${identity.projection}` : ""}`;
  const typeLabel = identity.role === "ActivityResult" && selectedShape?.state === "known" && !protectedShape(selectedShape) ? activityDataTypeLabel(selectedShape.type) : null;
  return { member, sourceLabel: label, text: [label, ...member.memberPath.map(memberLabel)].join(" › "), typeLabel,
    typeKnowledge: typeLabel ? "known" : "deferred" };
}

export function describeActivityDataMemberFinding(finding: { type: string | null; message?: string | null }) {
  switch (finding.type) {
    case "ActivityData/UnsupportedMemberBinding": return "This server cannot use this member reference.";
    case "ActivityData/InvalidSource": return "This source does not support member selection.";
    case "ActivityData/InvalidMemberPath": return "Use at most 64 exact member names and 4096 characters in total.";
    case "ActivityData/SourceRestricted": return "This input does not accept this source.";
    case "ActivityData/SelectedMemberContractUnknown": return "The member type cannot be established for this conversion.";
    default: return describeReferenceFinding({ type: finding.type ?? "", message: "" }) ?? "This source cannot be used here.";
  }
}

export function activityDataTypeLabel(type: ActivityDataType | null | undefined): string | null {
  if (!type?.alias) return null;
  const name = formatTypeName(type.alias);
  switch (type.collectionKind) {
    case "Single": return name;
    case "Array": return `${name}[]`;
    case "List": return `List<${name}>`;
    case "HashSet": return `HashSet<${name}>`;
    case "Dictionary": return `Dictionary<String, ${name}>`;
    default: return `${name} (collection kind unknown)`;
  }
}

const typesWithoutParts = new Set(["Boolean", "Byte", "SByte", "Int16", "UInt16", "Int32", "UInt32", "Int64", "UInt64", "Single", "Double",
  "Decimal", "Char", "String", "Guid", "Uri", "DateTime", "DateTimeOffset", "DateOnly", "TimeOnly", "TimeSpan"]);

/** The server describes the shape of activity outputs only. For other values the declared type tells whether they can have parts. */
function hasActivityDataParts(shape: ActivityDataShape | null | undefined) {
  if (shape?.kind === "scalar" || shape?.kind === "collection") return false;
  const type = shape?.type;
  return shape?.state === "known" || !type || (type.collectionKind === "Single" ? !typesWithoutParts.has(formatTypeName(type.alias)) : type.collectionKind === "Dictionary");
}

/** An activity without a result, such as Write Line, completes with the engine's empty value. There is nothing to use in it. */
function isEmptyResult(source: ActivityDataSourceFacts) { return source.activityResultSource != null && source.type?.alias === "Elsa.Activities.ActivityUnit"; }

function sourceIdentity(binding: ActivityDataBinding | null): SourceIdentity | null {
  if (!binding) return null;
  const value = record(binding.value);
  if (!value || binding.expressionType.endsWith("Member") && !readActivityDataMemberReference(binding)) return null;
  switch (binding.expressionType) {
    case "ActivityResult": case "ActivityResultMember":
      return text(value.producerNodeId) && text(value.projectionKey) ? { role: "ActivityResult", key: value.producerNodeId, projection: value.projectionKey } : null;
    case "Variable": case "VariableMember":
      return text(value.referenceKey) && text(value.declaringScopeId) ? { role: "Variable", key: value.referenceKey, scope: value.declaringScopeId } : null;
    case "Input": case "InputMember": return text(value.referenceKey) ? { role: "Input", key: value.referenceKey } : null;
    case "WorkflowRequest": case "WorkflowRequestMember": return text(value.memberKey) ? { role: "WorkflowRequest", key: value.memberKey } : null;
    default: return null;
  }
}
function familyOf(source: ActivityDataSourceFacts, identity: SourceIdentity | null): ActivityDataFamily {
  if (identity?.role === "ActivityResult" || source.activityResultSource) return "results";
  if (identity?.role === "Variable") return "variables";
  if (identity?.role === "Input") return "inputs";
  // These are server family prefixes, not parsed source keys: a workflow input is also a WorkflowRequest binding.
  if (identity?.role === "WorkflowRequest" && source.id.startsWith("input:")) return "inputs";
  if (identity?.role === "WorkflowRequest" && source.id.startsWith("request:")) return "request";
  return "other";
}
export function isSameActivityDataType(source: ActivityDataType | null | undefined, target: ActivityDataType | null | undefined) {
  return !!source && !!target && source.alias === target.alias && source.collectionKind === target.collectionKind;
}
function sourceName(source: ActivityDataSourceFacts, labels: ActivityDataPickerLabels) {
  const identity = source.activityResultSource;
  return identity ? describeOutput(identity.projectionKey, labels.describeActivity(identity.producerNodeId)) : source.displayName;
}
function sourceOrigin(source: ActivityDataSourceFacts, family: ActivityDataFamily, labels: ActivityDataPickerLabels) {
  const identity = source.activityResultSource;
  if (identity) return labels.describeActivity(identity.producerNodeId)?.label ?? identity.producerNodeId;
  return family === "inputs" ? "Workflow input" : family === "request" ? "Request" : family === "variables" ? "Variable" : "";
}
function sourceLabel(source: ActivityDataSourceFacts, labels: ActivityDataPickerLabels) {
  const name = sourceName(source, labels);
  return source.activityResultSource ? `${sourceOrigin(source, "results", labels)} › ${name}` : name;
}
function referenceSourceLabel(source: ActivityDataSourceFacts | undefined, identity: SourceIdentity, labels: ActivityDataPickerLabels) {
  const label = source ? sourceLabel(source, labels) : identity.role === "ActivityResult"
    ? `${labels.describeActivity(identity.key)?.label ?? identity.key} › ${describeOutput(identity.projection!, labels.describeActivity(identity.key))}` : identity.key;
  return identity.role === "Variable" ? `${label} (${scopeLabel(identity.scope!, labels)})` : label;
}

function sourceFactIdentity(source: ActivityDataSourceFacts, labels: ActivityDataPickerLabels): SourceIdentity | null {
  if (!labels.expressionType) return sourceIdentity(source.binding);
  const parameter = readActivityDataParameterSource(source.parameterSource);
  switch (parameter?.kind) {
    case "ActivityResult": return { role: "ActivityResult", key: parameter.producerNodeId, projection: parameter.projectionKey };
    case "Variable": return { role: "Variable", key: parameter.variableKey, scope: parameter.declaringScopeNodeId };
    case "WorkflowRequest": return { role: "WorkflowRequest", key: parameter.memberKey };
    default: return null;
  }
}
function sourceReason(result: ActivityDataContextResult, source: ActivityDataSourceFacts, labels?: ActivityDataPickerLabels): string | null {
  if (labels?.expressionType) return result.expressionParametersEnabled === true && result.expressionType === labels.expressionType && source.parameterSource
    ? null : source.activityResultSource ? describeUnavailableSource(source.reasonCode, source.activityResultSource.projectionKey) : "This source is not offered as an expression parameter.";
  const identity = sourceIdentity(source.binding);
  if (!source.binding) return source.activityResultSource ? describeUnavailableSource(source.reasonCode, source.activityResultSource.projectionKey)
    : "This source cannot be selected for this input.";
  if (!identity || familyOf(source, identity) === "other") return "This source type is not supported by this version of Studio.";
  if (identity.role === "ActivityResult" && source.activityResultSource &&
    (identity.key !== source.activityResultSource.producerNodeId || identity.projection !== source.activityResultSource.projectionKey))
    return "The source identity is inconsistent.";
  // The server-published binding admits the read; conditional availability/reasons can describe an optional read.
  if (source.binding.expressionType.endsWith("Member") && result.memberReadsEnabled !== true) return "Member selection is not enabled on this server.";
  const allowed = result.target?.constraint?.allowedExpressionTypes;
  return allowed && !allowed.some(role => role.toLowerCase() === identity.role.toLowerCase()) ? "This input does not accept this source." : null;
}
function current(result: ActivityDataContextResult, labels: ActivityDataPickerLabels) {
  return (result.state === "supported" || result.state === "empty") && !!result.target && !labels.readOnly &&
    (labels.expressionType ? result.expressionParametersEnabled === true && result.expressionType === labels.expressionType : result.target.isSensitive !== true) && result.target.isCredential !== true;
}
function protectedShape(shape: ActivityDataShape | null | undefined) { return shape?.isSensitive === true || shape?.isCredential === true; }
function sameIdentity(a: SourceIdentity, b: SourceIdentity | null) { return !!b && a.role === b.role && a.key === b.key && a.scope === b.scope && a.projection === b.projection; }
function scopeLabel(scope: string, labels: ActivityDataPickerLabels) { return labels.describeScope?.(scope) || (scope === "workflow" ? "Workflow" : scope === "activity-graph" ? "Activity graph" : scope); }
function memberLabel(segment: string) { return /^[A-Za-z_$][A-Za-z0-9_$]*$/.test(segment) ? segment : JSON.stringify(segment); }
function text(value: unknown): value is string { return typeof value === "string" && value.length > 0; }
function record(value: unknown): Record<string, unknown> | null { return value && typeof value === "object" && !Array.isArray(value) ? value as Record<string, unknown> : null; }
