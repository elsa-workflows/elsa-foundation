import { describe, expect, it } from "vitest";
import type { ArgumentType, CollectionKind } from "../../workflow-model/workflowTypes";
import { changeType, describeType, summarizeDefault, type Declaration } from "../declarations";
import { options } from "./declarationHarness";

const host = options({ String: "text", Boolean: "checkbox", Int32: "number", Int64: "number", Decimal: "number", DateOnly: "date", TimeSpan: "text", JsonElement: "json" });
const type = (alias: string, collectionKind: CollectionKind = "Single"): ArgumentType => ({ alias, collectionKind });
const variable = (of: ArgumentType, value?: string): Declaration => ({ name: "x", type: of, default: value === undefined ? null : { value, expressionType: "Literal" } });

describe("changing the type of a variable", () => {
  it.each([
    ["a number to text", type("Int32"), "3", type("String")],
    ["text that reads as a number", type("String"), "3", type("Int32")],
    ["a list to a set of the same type", type("String", "List"), '["a"]', type("String", "HashSet")],
    ["a number that JavaScript can't hold", type("Int64"), "9223372036854775807", type("Decimal")],
    ["items that fit the other type", type("Int32", "List"), "[1]", type("Int32", "Array")]
  ])("keeps the default: %s", (_, from, value, to) => {
    expect(changeType("variable", variable(from, value), to, host)).toEqual({ patch: { type: to }, defaultCleared: false });
  });

  it.each([
    ["text to a number", type("String"), "hello", type("Int32")],
    ["a fraction to an integer", type("Decimal"), "1.5", type("Int32")],
    ["fractions to integers in a list", type("Decimal", "List"), "[1.5]", type("Int32", "List")],
    ["a number to a Boolean", type("Int32"), "3", type("Boolean")],
    ["text to a type whose format only the server knows", type("String"), "hello", type("TimeSpan")],
    ["one value to a list", type("String"), "hello", type("String", "List")],
    ["a list to one value", type("String", "List"), '["a"]', type("String")],
    ["text items to Boolean items", type("String", "List"), '["true"]', type("Boolean", "List")],
    ["JSON to text", type("JsonElement"), "{}", type("String")]
  ])("clears the default: %s", (_, from, value, to) => {
    expect(changeType("variable", variable(from, value), to, host)).toEqual({ patch: { type: to, default: null }, defaultCleared: true });
  });

  it.each([{ defaultValue: null }, { defaultValue: "5", defaultSyntax: "JavaScript" }])("leaves a default that only the server can judge: %o", value => {
    expect(changeType("input", { name: "x", type: type("String"), ...value }, type("Int32"), host)).toEqual({ patch: { type: type("Int32") }, defaultCleared: false });
  });

  it("reports nothing when there was no default", () => {
    expect(changeType("variable", variable(type("String")), type("Int32"), host).defaultCleared).toBe(false);
  });

  it("stores an input's default as a value of the new type", () => {
    const input = { name: "x", type: type("String"), defaultValue: "3", defaultSyntax: "Literal" };
    expect(changeType("input", input, type("Int32"), host).patch).toEqual({ type: type("Int32"), defaultValue: 3 });
  });
});

describe("the list", () => {
  it("names a collection and its type together, and marks a type that the host doesn't know", () => {
    expect(describeType(type("String", "HashSet"), host)).toBe("Set of String");
    expect(describeType(type("Acme.Order"), host)).toBe("Order (unresolved)");
  });

  it.each([
    [type("Boolean"), undefined, null],
    [type("Boolean"), "false", "False"],
    [type("String"), "hello", "hello"],
    [type("String", "List"), '["a","b"]', "a, b"],
    [type("String", "List"), '["a","b","c"]', "3 items"],
    [type("String", "List"), "[]", "Empty"]
  ])("sums up the default of %j %s as %s", (of, value, expected) => {
    expect(summarizeDefault("variable", variable(of, value), host)).toBe(expected);
  });

  it("tells an empty text from no default for an input", () => {
    expect(summarizeDefault("input", { type: type("String"), defaultValue: "" }, host)).toBe("Empty text");
    expect(summarizeDefault("input", { type: type("String") }, host)).toBeNull();
  });
});
