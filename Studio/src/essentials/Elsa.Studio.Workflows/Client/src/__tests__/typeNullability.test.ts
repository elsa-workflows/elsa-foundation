import { describe, expect, it } from "vitest";
import { typeAllowsNull } from "../typeNullability";
import { parseActivityTestRunInputs } from "../activityDefinitionTestRuns";
import { canonicalizeAuthoredContract } from "../activityContractAuthoring";
import type { ActivityInputContract } from "../activityDefinitionTypes";

describe("authored nullability", () => {
  it.each([
    ["String", "Single"], ["Elsa.Any", "Single"], ["Int32", "Single"], ["Boolean", "Single"], ["DateTime", "Single"],
    ["Guid", "Single"], ["Int32", "Array"], ["System.Text.Json.JsonElement", "Single"], ["Acme.Order", "Single"]
  ])("accepts null for an authored %s %s member", (alias, collectionKind) => {
    expect(typeAllowsNull({ alias: alias as string, collectionKind: collectionKind as string })).toBe(true);
  });

  it("ignores the type catalog and preserves pinned CLR annotations", () => {
    const types = [{ alias: "Int32", supportsNull: false }];
    expect(typeAllowsNull({ alias: "Int32", collectionKind: "Single" }, types)).toBe(true);
    expect(typeAllowsNull({ alias: "String", collectionKind: "Single", supportsNull: false }, types)).toBe(false);
  });

  it("accepts explicit null for a required nullable member while refusing omission before defaults", () => {
    const input: ActivityInputContract = { referenceKey: "value", name: "value", type: { alias: "String", collectionKind: "Single" },
      isRequired: true, default: { syntax: "Literal", value: "fallback" }, storageDriverKey: "elsa.json", durability: "Required" };
    expect(parseActivityTestRunInputs([input], { value: { presence: "Null", draft: "" } }).inputs.value).toEqual({ state: "Present", value: null });
    expect(parseActivityTestRunInputs([input], {}).errors.value).toContain("required");
  });

  it("drops retired authoring fields and read metadata while preserving unknown content", () => {
    const contract = canonicalizeAuthoredContract({ inputs: [{ isNullable: true, IsNullable: true,
      type: { alias: "String", collectionKind: "Single", supportsNull: false, future: "kept" }, future: { kept: true } }], outputs: [] });
    expect(contract.inputs[0]).toEqual({ type: { alias: "String", collectionKind: "Single", future: "kept" }, future: { kept: true } });
  });
});
