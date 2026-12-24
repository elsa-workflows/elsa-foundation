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

function object(alias: string, members: Record<string, ActivityDataShape>, overrides: Partial<ActivityDataShape> = {}) {
  return shape(alias, { kind: "object", members: Object.entries(members).map(([serializedName, member]) => ({ serializedName, displayName: serializedName, shape: member })), ...overrides });
}

function orderShape(overrides: Partial<ActivityDataShape> = {}, total: Partial<ActivityDataShape> = {}, customer: Partial<ActivityDataShape> = {}) {
  return object("Order", { customer: object("Customer", { name: shape("String") }, customer), total: shape("Double", total) }, overrides);
}

/** With `focused`, member reads are on and the server answers the member path; without it, the server refuses it (#4754). */
function resolve(wholeShape: ActivityDataShape, memberPath: readonly string[], focused?: ActivityDataShape) {
  const supported = (path: readonly string[], answer: ActivityDataShape): ActivityDataContextResult => ({
    state: "supported", code: null, documentRevision: "doc", baseRevision: "base", memberReadsEnabled: !!focused,
    expressionParametersEnabled: true, expressionType: "JavaScript", hasMoreSources: false,
    target: { displayName: "Text", target, type: { alias: "String", collectionKind: "Single" }, constraint: null },
    sources: [{ id: "activity:producer:$result", displayName: "Order", binding: null, reasonCode: null, availability: null,
      activityResultSource: null, parameterSource: order, parameterPath: path, type: answer.type, shape: answer }]
  });
  const requestSources = vi.fn(async (_target: ActivityDataTarget, _signal: AbortSignal, _skip: number, query?: ActivityDataSourceQuery): Promise<ActivityDataContextResult> => {
    const path = query?.memberPath ?? [];
    if (!path.length) return supported(path, wholeShape);
    if (focused) return supported(path, focused);
    return { state: "invalid", code: null, documentRevision: "doc", baseRevision: "base", target: null, sources: [], hasMoreSources: false, memberReadsEnabled: false,
      findings: [{ path: "consumer/inputs/text", type: "ActivityData/UnsupportedMemberBinding", message: "Member reads are off on this server." }] };
  });
  const ownerValue = {
    language: "JavaScript", source: `args.order${memberPath.map(segment => `.${segment}`).join("")}`, resultType: { alias: "String" },
    parameters: { order }, options: {}, capabilityProfile: "default"
  };
  const assessment = { ownerValue, syntax: "JavaScript", target, requestSources, documentRevision: "doc", baseRevision: "base" };
  return { requestSources, type: resolveParameterType(assessment, "order", memberPath, new AbortController().signal) };
}

const query = (memberPath: readonly string[]) => ({ expressionType: "JavaScript", parameterSource: { ...order, isOptional: false }, memberPath, includeMemberShapes: true });

describe("Expression result parameter types", () => {
  it("with member reads on, uses the server's answer for the member path", async () => {
    const { requestSources, type } = resolve(object("Order", {}), ["total"], shape("Double"));
    expect(await type).toEqual({ alias: "Double", collectionKind: "Single" });
    expect(requestSources.mock.calls.map(call => call[3])).toEqual([query(["total"])]);
  });

  it("with member reads off, reads a hand-written member's type from the whole value", async () => {
    const { requestSources, type } = resolve(orderShape(), ["total"]);
    expect(await type).toEqual({ alias: "Double", collectionKind: "Single" });
    expect(requestSources.mock.calls.map(call => call[3])).toEqual([query(["total"]), query([])]);
  });

  it("with member reads off, walks a nested member", async () => {
    expect(await resolve(orderShape(), ["customer", "name"]).type).toEqual({ alias: "String", collectionKind: "Single" });
  });

  it("keeps the whole value's own type with one request", async () => {
    const { requestSources, type } = resolve(orderShape(), []);
    expect(await type).toEqual({ alias: "Order", collectionKind: "Single" });
    expect(requestSources).toHaveBeenCalledTimes(1);
  });

  it("keeps a nullable answer nullable when nothing is walked", async () => {
    expect(await resolve(orderShape({ isNullable: true }), []).type).toBeUndefined();
    expect(await resolve(object("Order", {}), ["note"], shape("String", { isNullable: true })).type).toBeUndefined();
  });

  it("with member reads off, starts a required whole value's members from a non-null parent, as the server does", async () => {
    expect(await resolve(orderShape({ isNullable: true }), ["total"]).type).toEqual({ alias: "Double", collectionKind: "Single" });
  });

  it("with member reads on, makes no second request when the server refuses the path for another reason", async () => {
    const requestSources = vi.fn(async (): Promise<ActivityDataContextResult> => ({ state: "invalid", code: null, documentRevision: "doc", baseRevision: "base",
      target: null, sources: [], hasMoreSources: false, memberReadsEnabled: true,
      findings: [{ path: "consumer/inputs/text", type: "ActivityData/UnknownMember", message: "Unknown member." }] }));
    const ownerValue = { language: "JavaScript", source: "args.order.missing", resultType: { alias: "String" }, parameters: { order }, options: {}, capabilityProfile: "default" };
    const type = await resolveParameterType({ ownerValue, syntax: "JavaScript", target, requestSources, documentRevision: "doc", baseRevision: "base" },
      "order", ["missing"], new AbortController().signal);
    expect(type).toBeUndefined();
    expect(requestSources).toHaveBeenCalledTimes(1);
  });

  it.each([
    ["a protected parent", orderShape({ isSensitive: true }), ["total"]],
    ["a credential parent", orderShape({ isCredential: true }), ["total"]],
    ["a credential member", orderShape({}, { isCredential: true }), ["total"]],
    ["a nullable member", orderShape({}, { isNullable: true }), ["total"]],
    ["an optional member", orderShape({}, { presence: "optional" }), ["total"]],
    ["a member the shape does not list", orderShape(), ["missing"]],
    ["a truncated member", orderShape({}, { state: "truncated" }), ["total"]],
    ["a member of a nullable parent", orderShape({}, {}, { isNullable: true }), ["customer", "name"]],
    ["a member of an optional parent", orderShape({}, {}, { presence: "optional" }), ["customer", "name"]],
    ["a member of a nullable whole value of unknown presence", orderShape({ isNullable: true, presence: "unknown" }), ["total"]],
    ["a member of an optional whole value", orderShape({ presence: "optional" }), ["total"]]
  ] as const)("with member reads off, is inconclusive for %s", async (_case, wholeShape, memberPath) => {
    expect(await resolve(wholeShape, memberPath).type).toBeUndefined();
  });
});
