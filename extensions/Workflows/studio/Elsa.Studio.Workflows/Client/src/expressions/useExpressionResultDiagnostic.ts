import { useEffect, useMemo, useState } from "react";
import { authSessionEndedEvent, type StudioExpressionResultCheck, type StudioExpressionResultDiagnostic, type StudioExpressionResultType } from "@elsa-workflows/studio-sdk";
import { readPortableExpressionDefinition } from "../activity-properties/activityProperties";
import { matchesParameterOffer, readActivityDataParameterSource, type ActivityDataShape, type ActivityDataTarget } from "./activityDataSelectionApi";
import type { ActivityDataSelectionHost } from "./activityDataSelection";

export function useExpressionResultDiagnostic(check: StudioExpressionResultCheck | undefined, source: string, syntax: string,
  descriptor: { typeName: string; collectionKind?: string | null }, ownerValue: unknown, target: ActivityDataTarget, host: ActivityDataSelectionHost | null) {
  const { nodeId, inputKey } = target;
  const { typeName, collectionKind } = descriptor;
  const { requestSources, ownerContext, documentRevision, baseRevision } = host ?? {};
  const assessment = useMemo(() => check && source.trim() ? {
    check, source, syntax, expectedType: { alias: typeName, collectionKind }, ownerValue,
    target: { nodeId, inputKey }, requestSources, ownerContext, documentRevision, baseRevision
  } : null, [baseRevision, check, collectionKind, documentRevision, inputKey, nodeId, ownerContext, ownerValue, requestSources, source, syntax, typeName]);
  const [checked, setChecked] = useState<{ assessment: NonNullable<typeof assessment>; diagnostic: StudioExpressionResultDiagnostic }>();
  useEffect(() => {
    if (!assessment) return;
    const controller = new AbortController();
    const abort = () => { controller.abort(); setChecked(undefined); };
    window.addEventListener(authSessionEndedEvent, abort);
    // A request uses the current draft snapshot. Wait until the author pauses before doing that work.
    const timer = window.setTimeout(async () => {
      if (controller.signal.aborted) return;
      const { check, expectedType, source } = assessment;
      try {
        const diagnostic = await check.check({
          source, expectedType,
          resolveParameterType: (name, memberPath) => resolveParameterType(assessment, name, memberPath, controller.signal)
        });
        if (!controller.signal.aborted && diagnostic) setChecked({ assessment, diagnostic });
      } catch {
        // A missing, stale, or refused fact is inconclusive.
      }
    }, 220);
    return () => {
      window.clearTimeout(timer);
      controller.abort();
      window.removeEventListener(authSessionEndedEvent, abort);
    };
  }, [assessment]);
  return checked && checked.assessment === assessment ? checked.diagnostic : undefined;
}

export async function resolveParameterType(assessment: {
  ownerValue: unknown; syntax: string; target: ActivityDataTarget;
  requestSources?: ActivityDataSelectionHost["requestSources"]; documentRevision?: string; baseRevision?: string;
}, name: string, memberPath: readonly string[], signal: AbortSignal): Promise<StudioExpressionResultType | undefined> {
  const { ownerValue, syntax, target, requestSources, documentRevision, baseRevision } = assessment;
  if (!requestSources || !target.nodeId || !baseRevision || signal.aborted) return;
  const definition = readPortableExpressionDefinition(ownerValue, syntax);
  if (!definition || !Object.hasOwn(definition.parameters, name)) return;
  const parameterSource = readActivityDataParameterSource(definition.parameters[name]);
  if (!parameterSource || (parameterSource.kind === "ActivityResult" && parameterSource.isOptional) ||
      (parameterSource.kind === "WorkflowRequest" && parameterSource.path != null)) return;
  const query = { expressionType: syntax, parameterSource, includeMemberShapes: true };
  let result = await requestSources(target, signal, 0, { ...query, memberPath });
  let walk: readonly string[] = [];
  // With member reads off the server refuses a member path (#4754). The whole value's shape still lists its members,
  // so read the member from that shape instead.
  if (memberPath.length > 0 && !signal.aborted && result.state === "invalid" &&
      result.findings?.some(finding => finding.type === "ActivityData/UnsupportedMemberBinding")) {
    result = await requestSources(target, signal, 0, { ...query, memberPath: [] });
    walk = memberPath;
  }
  if (signal.aborted || result.state !== "supported" || result.expressionType !== syntax || !result.expressionParametersEnabled ||
      result.documentRevision !== documentRevision || result.baseRevision !== baseRevision ||
      result.target?.target?.nodeId !== target.nodeId || result.target.target.inputKey !== target.inputKey ||
      result.target.isSensitive || result.target.isCredential || result.sources.length !== 1) return;
  const source = result.sources[0];
  let shape = source.shape;
  if (!matchesParameterOffer(parameterSource, walk.length ? [] : memberPath, source) || !shape) return;
  // As the server reads a member path: a required value cannot be null on success, so its members start from a
  // non-null parent; a member below a protected value stays protected; a nullable or optional parent makes the member
  // nullable or optional; and a member the shape does not list is inconclusive.
  let isNullable = walk.length && shape.presence === "required" ? false : shape.isNullable;
  let isOptional = shape.presence === "optional";
  for (const segment of walk) {
    if (shape.isSensitive || shape.isCredential) return;
    const member: ActivityDataShape | undefined = shape.members.find(candidate => candidate.serializedName === segment)?.shape;
    if (!member) return;
    shape = member;
    isNullable = isNullable === true || shape.isNullable === true ? true : isNullable === false && shape.isNullable === false ? false : null;
    isOptional ||= shape.presence === "optional";
  }
  if (isNullable !== false || isOptional || shape.isSensitive || shape.isCredential) return;
  // A whole output can have a declared type without a provider that describes its serialized members.
  if (shape.state !== "known" && !(memberPath.length === 0 && shape.state === "unknown" && shape.reasonCode === "NoMetadataOwner")) return;
  if (!shape.type || typeof shape.type.collectionKind !== "string") return;
  return { alias: shape.type.alias, collectionKind: shape.type.collectionKind };
}
