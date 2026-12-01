import { describe, expect, it, vi } from "vitest";
import type { ActivityDataContextResult, ActivityDataParameterSource, ActivityDataShape, ActivityDataSourceQuery, ActivityDataTarget } from "../api/activityDataSelection";
import { resolveParameterType } from "../useExpressionResultDiagnostic";

const target: ActivityDataTarget = { nodeId: "consumer", inputKey: "text" };
const order: ActivityDataParameterSource = { kind: "ActivityResult", producerNodeId: "producer", projectionKey: "$result" };

function shape(alias: string, overrides: Partial<ActivityDataShape> = {}): ActivityDataShape {
  return {
    state: "known", kind: "scalar", type: { alias, collectionKind: "Single" }, sourceContractRevision: null, profileRevision: null,
    metadataRevision: null, isNullable: false, presence: "required", representation: null, isSensitive: false, isCredential: false,
    reasonCode: null, members: [], element: null, mapValue: null, ...overrides
  };
}

function orderShape(overrides: Partial<ActivityDataShape> = {}, total: Partial<ActivityDataShape> = {}) {
  return shape("Order", { kind: "object", members: [{ serializedName: "total", displayName: "Total", shape: shape("Double", total) }], ...overrides });
}

// The server answers only the whole value: with member reads off it refuses a member path (#4754).
function resolve(wholeShape: ActivityDataShape, memberPath: readonly string[]) {
  const requestSources = vi.fn(async (_target: ActivityDataTarget, _signal: AbortSignal, _skip: number, query?: ActivityDataSourceQuery): Promise<ActivityDataContextResult> =>
    (query?.memberPath?.length ?? 0) > 0
      ? { state: "invalid", code: null, documentRevision: "doc", baseRevision: "base", target: null, sources: [], hasMoreSources: false, memberReadsEnabled: false,
        findings: [{ path: "consumer/inputs/text", type: "ActivityData/UnsupportedMemberBinding", message: "Member reads are off on this server." }] }
      : { state: "supported", code: null, documentRevision: "doc", baseRevision: "base", memberReadsEnabled: false,
        expressionParametersEnabled: true, expressionType: "JavaScript", hasMoreSources: false,
        target: { displayName: "Text", target, type: { alias: "String", collectionKind: "Single" }, constraint: null },
        sources: [{ id: "activity:producer:$result", displayName: "Order", binding: null, reasonCode: null, availability: null,
          activityResultSource: null, parameterSource: order, parameterPath: [], type: wholeShape.type, shape: wholeShape }] });
  const ownerValue = {
    language: "JavaScript", source: `args.order${memberPath.map(segment => `.${segment}`).join("")}`, resultType: { alias: "String" },
    parameters: { order }, options: {}, capabilityProfile: "default"
  };
  const assessment = { ownerValue, syntax: "JavaScript", target, requestSources, documentRevision: "doc", baseRevision: "base" };
  return { requestSources, type: resolveParameterType(assessment, "order", memberPath, new AbortController().signal) };
}

describe("Expression result parameter types", () => {
  it("reads a hand-written member's type from the whole value without asking for a member path", async () => {
    const { requestSources, type } = resolve(orderShape(), ["total"]);
    expect(await type).toEqual({ alias: "Double", collectionKind: "Single" });
    expect(requestSources).toHaveBeenCalledTimes(1);
    expect(requestSources.mock.calls[0][3]).toEqual({ expressionType: "JavaScript", parameterSource: { ...order, isOptional: false }, memberPath: [], includeMemberShapes: true });
  });

  it("keeps the whole value's own type", async () => {
    expect(await resolve(orderShape(), []).type).toEqual({ alias: "Order", collectionKind: "Single" });
  });

  it.each([
    ["a protected parent", orderShape({ isSensitive: true })],
    ["a credential member", orderShape({}, { isCredential: true })],
    ["a nullable member", orderShape({}, { isNullable: true })],
    ["an optional member", orderShape({}, { presence: "optional" })],
    ["a member the shape does not list", orderShape({ members: [] })],
    ["a truncated member", orderShape({}, { state: "truncated" })]
  ])("is inconclusive for %s", async (_case, wholeShape) => {
    expect(await resolve(wholeShape, ["total"]).type).toBeUndefined();
  });
});
