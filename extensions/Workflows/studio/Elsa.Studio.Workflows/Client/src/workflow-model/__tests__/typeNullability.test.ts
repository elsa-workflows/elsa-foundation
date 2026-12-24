import { describe, expect, it } from "vitest";
import { typeAllowsNull } from "../typeNullability";
import { parseActivityTestRunInputs } from "../../activity-definitions/activityDefinitionTestRuns";
import { canonicalizeAuthoredContract } from "../../activity-definitions/contract/activityContractAuthoring";
import type { ActivityInputContract } from "../../activity-definitions/activityDefinitionTypes";

describe("nullability", () => {
  it("lets every authored member be null and keeps what a .NET contract pins", () => {
    expect(typeAllowsNull({})).toBe(true);
    expect(typeAllowsNull({ supportsNull: true })).toBe(true);
    expect(typeAllowsNull({ supportsNull: false })).toBe(false);
  });

  it("accepts explicit null for a required member while refusing omission before defaults", () => {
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
