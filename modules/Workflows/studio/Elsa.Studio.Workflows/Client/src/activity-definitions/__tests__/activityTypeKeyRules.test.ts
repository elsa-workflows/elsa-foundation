import { describe, expect, it } from "vitest";
import type { ActivityTypeKeyRules } from "../activityDefinitionTypes";
import { generateActivityTypeKey, validateActivityTypeKey } from "../activityTypeKeyRules";

const defaultPattern = "^elsa\\.user(?:\\.[a-z0-9]+(?:-[a-z0-9]+)*)+$";

describe("Activity Type Key rules", () => {
  it.each([
    ["Calculate Total", "elsa.user.calculate-total"],
    ["  Café: créer & payer (v2) ", "elsa.user.cafe-creer-payer-v2"],
    ["計算", "elsa.user.activity"],
    ["total ".repeat(40), `elsa.user.total${"-total".repeat(13)}-to`]
  ])("generates the key the server gives %j", (displayName, expected) => {
    const key = generateActivityTypeKey(displayName, keyRules());

    expect(key).toBe(expected);
    expect(validateActivityTypeKey(key, keyRules())).toBeNull();
  });

  it("generates nothing without a display name", () => {
    expect(generateActivityTypeKey("  ", keyRules())).toBe("");
  });

  it("accepts a valid key after applying the server normalization", () => {
    expect(validateActivityTypeKey(" ELSA.USER.Team-Name.Activity-Name ", keyRules())).toBeNull();
  });

  it("accepts an empty key, which the dialog replaces with the generated one", () => {
    expect(validateActivityTypeKey("  ", keyRules())).toBeNull();
  });

  it("reports a prefix mismatch", () => {
    expect(validateActivityTypeKey("elsa.custom.greeter", keyRules())).toBe("Start with elsa.user. and use lowercase letters, digits and single hyphens, with dots between segments.");
  });

  it("checks maximum length before the prefix and pattern", () => {
    expect(validateActivityTypeKey("x".repeat(97), keyRules())).toBe("Use at most 96 characters.");
  });

  it("rejects invalid segment characters after normalization", () => {
    const rules = keyRules();

    expect(validateActivityTypeKey("ELSA.USER.Team_Name.Greeter", rules)).toBe("Start with elsa.user. and use lowercase letters, digits and single hyphens, with dots between segments.");
    expect(validateActivityTypeKey("ELSA.USER.Team-Name.Greeter", rules)).toBeNull();
  });

  it("names a custom pattern and fails open when a pattern cannot be parsed", () => {
    expect(validateActivityTypeKey("elsa.user.greeter", keyRules({ pattern: "^elsa\\.user\\.acme-" }))).toBe("Start with elsa.user. and match ^elsa\\.user\\.acme-");
    expect(validateActivityTypeKey("elsa.user.greeter", keyRules({ pattern: "[" }))).toBeNull();
  });
});

function keyRules(overrides: Partial<ActivityTypeKeyRules> = {}): ActivityTypeKeyRules {
  return {
    serverGenerated: true,
    allowsPreCreationOverride: true,
    immutable: true,
    prefix: "elsa.user",
    pattern: defaultPattern,
    maximumLength: 96,
    collisionScope: "tenantId + activityTypeKey",
    ...overrides
  };
}