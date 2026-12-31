import { describe, expect, it } from "vitest";
import type { StudioActivityInputDescriptor } from "@elsa-workflows/studio-sdk";
import {
  acceptsOnlySecretReference,
  camelize,
  conflictsWithStructuredEditor,
  defaultCollectionItem,
  describeCollectionForInput,
  describeDictionaryForInput,
  describeDictionaryType,
  describeCollectionType,
  formatTypeName,
  getLiteralDefaultValue,
  isRepeaterOptOut,
  makeCollectionElementDescriptor,
  moveCollectionItem,
  planExpressionModeTransition,
  readWrappedInput,
  toLiteralCollection,
  writeInputValue,
  withLiteralValue,
  withSyntax
} from "../activityProperties";
import {
  readWorkflowInputExpressionArguments,
  withWorkflowInputExpressionArgument,
  withoutPortableExpressionParameter
} from "../../expressions/workflowInputArgumentBindings";
import { canonicalizeStateForWire, expandStateFromWire } from "../../workflow-model/activityInputWire";
import { clearSecretOnlyInput, isMaskedInput, planInputSyntaxTransition, showsMaskedValue } from "../maskedInput";
import { updateActivity } from "../../workflow-model/workflowAdapter";
import type { ActivityNode, WorkflowInput } from "../../workflow-model/workflowTypes";

const textDescriptor = {
  name: "Text",
  typeName: "System.String",
  displayName: "Text",
  uiHint: "singleline",
  isWrapped: true
};

describe("activity property values", () => {
  it("exposes a selected workflow input as an explicit JavaScript argument and can remove it", () => {
    const inputDefinition = withWorkflowInputExpressionArgument(
      {
        language: "JavaScript",
        source: "`Started Order ID: ${args.OrderId}`",
        resultType: { alias: "String", collectionKind: "Single" },
        parameters: { Existing: { kind: "Literal", value: "preserve me" } },
        options: { mode: "strict" },
        capabilityProfile: "binding-readonly-v1"
      },
      "JavaScript",
      textDescriptor,
      { referenceKey: "input-order", name: "OrderId", displayName: "Order ID" } as WorkflowInput
    );

    expect(inputDefinition).toMatchObject({
      language: "JavaScript",
      source: "`Started Order ID: ${args.OrderId}`",
      resultType: { alias: "String", collectionKind: "Single" },
      parameters: {
        Existing: { kind: "Literal", value: "preserve me" },
        OrderId: { kind: "WorkflowRequest", memberKey: "OrderId" }
      },
      options: { mode: "strict" },
      capabilityProfile: "binding-readonly-v1"
    });
    expect(readWorkflowInputExpressionArguments(inputDefinition, "JavaScript")).toEqual([
      { argumentName: "OrderId", memberKey: "OrderId" }
    ]);
    expect(withoutPortableExpressionParameter(inputDefinition, "JavaScript", "OrderId")?.parameters).toEqual({
      Existing: { kind: "Literal", value: "preserve me" }
    });
  });

  it("binds an activity input by stable key while retaining its JavaScript argument name", () => {
    const definition = withWorkflowInputExpressionArgument("args.A + args.B", "JavaScript", { ...textDescriptor, typeName: "Double" },
      { referenceKey: "a", name: "A", displayName: "A" } as WorkflowInput, "referenceKey");
    expect(definition).toMatchObject({ source: "args.A + args.B", resultType: { alias: "Double" }, parameters: { A: { kind: "WorkflowRequest", memberKey: "a" } } });
  });

  it.each([
    ["System.String", "String"],
    ["Contoso.Sales.Order, Contoso.Contracts", "Contoso.Sales.Order"],
    ["system.string", "system.string"]
  ])("keeps the portable result type alias canonical for descriptor type %s", (typeName, expectedAlias) => {
    const definition = withWorkflowInputExpressionArgument(
      "args.OrderId",
      "JavaScript",
      { ...textDescriptor, typeName } as StudioActivityInputDescriptor,
      { referenceKey: "input-order", name: "OrderId", displayName: "Order ID" } as WorkflowInput
    );

    expect(definition?.resultType.alias).toBe(expectedAlias);
  });

  it("removes assembly qualifiers from generic arguments in the portable result type alias", () => {
    const definition = withWorkflowInputExpressionArgument(
      "args.Orders",
      "JavaScript",
      {
        ...textDescriptor,
        typeName: "System.Collections.Generic.List`1[[System.String, System.Private.CoreLib, Version=8.0.0.0, Culture=neutral, PublicKeyToken=7cec85d7bea7798e]], System.Private.CoreLib, Version=8.0.0.0, Culture=neutral, PublicKeyToken=7cec85d7bea7798e"
      } as StudioActivityInputDescriptor,
      { referenceKey: "input-orders", name: "Orders", displayName: "Orders" } as WorkflowInput
    );

    expect(definition?.resultType.alias).toBe("System.Collections.Generic.List`1[[System.String]]");
    expect(definition?.resultType.alias).not.toContain("System.Private.CoreLib");
  });

  it("preserves separators between nested generic arguments while removing their assembly qualifiers", () => {
    const definition = withWorkflowInputExpressionArgument(
      "args.Orders",
      "JavaScript",
      {
        ...textDescriptor,
        typeName: "System.Collections.Generic.List`1[[System.Collections.Generic.Dictionary`2[[System.String, System.Private.CoreLib],[System.Int32, System.Private.CoreLib]], System.Private.CoreLib]], System.Private.CoreLib"
      } as StudioActivityInputDescriptor,
      { referenceKey: "input-orders", name: "Orders", displayName: "Orders" } as WorkflowInput
    );

    expect(definition?.resultType.alias).toBe("System.Collections.Generic.List`1[[System.Collections.Generic.Dictionary`2[[System.String],[System.Int32]]]]");
    expect(definition?.resultType.alias).not.toContain("System.Private.CoreLib");
  });

  it("refuses to replace a JavaScript argument already bound to another source", () => {
    const definition = {
      language: "JavaScript",
      source: "args.OrderId",
      resultType: { alias: "String", collectionKind: "Single" },
      parameters: { OrderId: { kind: "Literal", value: "manual" } },
      options: {},
      capabilityProfile: "binding-readonly-v1"
    };

    expect(withWorkflowInputExpressionArgument(
      definition,
      "JavaScript",
      textDescriptor,
      { referenceKey: "input-order", name: "OrderId", displayName: "Order ID" } as WorkflowInput
    )).toBeNull();
  });

  it.each(["constructor", "toString", "__proto__"])("binds an argument named %s without confusing it with an object prototype", name => {
    const definition = withWorkflowInputExpressionArgument(
      "args[\"input\"]",
      "JavaScript",
      textDescriptor,
      { referenceKey: "input-prototype-name", name, displayName: name } as WorkflowInput
    );

    expect(definition).not.toBeNull();
    expect(Object.prototype.hasOwnProperty.call(definition!.parameters, name)).toBe(true);
    expect(definition!.parameters[name]).toEqual({ kind: "WorkflowRequest", memberKey: name });
  });

  it("does not convert a malformed object-valued expression into a string binding", () => {
    const malformed = { language: "JavaScript", source: "args.OrderId", parameters: {} };
    expect(withWorkflowInputExpressionArgument(
      malformed,
      "JavaScript",
      textDescriptor,
      { referenceKey: "input-order", name: "OrderId", displayName: "Order ID" } as WorkflowInput
    )).toBeNull();
  });

  it("reads missing wrapped inputs as empty literal values with the descriptor type", () => {
    expect(readWrappedInput(activity("write"), textDescriptor)).toEqual({
      typeName: "System.String",
      expression: { type: "Literal", value: "" }
    });
  });

  it("reads older naked values as literal wrapped values", () => {
    expect(readWrappedInput({ ...activity("write"), text: "Hello" }, textDescriptor)).toEqual({
      typeName: "System.String",
      expression: { type: "Literal", value: "Hello" }
    });
  });

  it("writes naked inputs without expression envelopes", () => {
    const descriptor = { ...textDescriptor, isWrapped: false };
    const updated = writeInputValue(activity("write"), descriptor, "Raw text");

    expect(updated.text).toBe("Raw text");
  });

  it("updates literal value and syntax while preserving the wrapped shape", () => {
    const value = readWrappedInput(activity("write"), textDescriptor);
    expect(withSyntax(withLiteralValue(value, "Hello"), "JavaScript")).toEqual({
      typeName: "System.String",
      expression: { type: "JavaScript", value: "Hello" }
    });
  });

  it("camelizes descriptor property names", () => {
    expect(camelize("Text")).toBe("text");
    expect(camelize("URL")).toBe("uRL");
  });

  it("keys authored values by the descriptor's referenceKey verbatim, not the display name", () => {
    const descriptor = { ...textDescriptor, name: "CustomerId", referenceKey: "customer-id" };
    const updated = writeInputValue(activity("write"), descriptor, { typeName: "System.String", expression: { type: "Literal", value: "42" } });

    expect(updated["customer-id"]).toEqual({ typeName: "System.String", expression: { type: "Literal", value: "42" } });
    expect("customerId" in updated).toBe(false);
    expect(readWrappedInput(updated, descriptor).expression.value).toBe("42");
  });

  it("stores a WriteLine-style lowercase referenceKey under that exact key", () => {
    const descriptor = { ...textDescriptor, referenceKey: "text" };
    const updated = writeInputValue(activity("write"), descriptor, { typeName: "System.String", expression: { type: "Literal", value: "Hello" } });

    expect(updated.text).toEqual({ typeName: "System.String", expression: { type: "Literal", value: "Hello" } });
    expect("Text" in updated).toBe(false);
  });

  it("falls back to the camelized display name when the descriptor has no referenceKey", () => {
    const updated = writeInputValue(activity("write"), { ...textDescriptor, referenceKey: "  " }, "Raw");
    expect("text" in updated).toBe(true);
  });

  it("updates nested activities without mutating unrelated branches", () => {
    const left = activity("left");
    const target = activity("target");
    const root = sequenceRoot([left, sequenceRoot([target], "nested")]);

    const updated = updateActivity(root, "target", node => ({ ...node, text: "Updated" }));
    const nestedActivities = ((updated.structure?.payload.activities as ActivityNode[])[1].structure?.payload.activities ?? []) as ActivityNode[];

    expect(nestedActivities[0].text).toBe("Updated");
    expect((updated.structure?.payload.activities as ActivityNode[])[0]).toBe(left);
    expect(root).not.toBe(updated);
  });
});

describe("expression mode transitions", () => {
  const plan = (
    source: "literal" | "text" | "structured" | "reference",
    target: "literal" | "text" | "structured" | "reference",
    value: unknown,
    typeName = "System.String"
  ) => planExpressionModeTransition(source, target, typeName, value, "target-default");

  it.each([
    [null],
    [undefined],
    [""],
    [[]],
    [{}],
    [Object.create(null)]
  ])("initializes an empty value from the target default without confirmation (%s)", value => {
    expect(plan("reference", "structured", value)).toEqual({
      requiresConfirmation: false,
      nextValue: "target-default"
    });
  });

  it.each([
    [false],
    [0],
    [" "],
    [["value"]],
    [{ referenceKey: "key" }],
    [new Date(0)]
  ])("does not treat a meaningful or non-plain value as empty (%s)", value => {
    expect(plan("reference", "structured", value)).toEqual({
      requiresConfirmation: true,
      nextValue: "target-default"
    });
  });

  // The Object editor holds JSON text: an unset Arguments presents its `{}` default as "{}" (#5373).
  it.each([["{}"], ["[]"], [" { } "]])("treats empty Object JSON text %j as empty when leaving the Object editor", value => {
    expect(plan("structured", "text", value)).toEqual({ requiresConfirmation: false, nextValue: "target-default" });
    expect(plan("structured", "literal", value)).toEqual({ requiresConfirmation: false, nextValue: "target-default" });
  });

  it.each([['{"a":1}'], ["[0]"], ["{"]])("still asks before discarding Object JSON text %j", value => {
    expect(plan("structured", "text", value).requiresConfirmation).toBe(true);
  });

  it("does not treat empty JSON text as empty outside the Object editor", () => {
    expect(plan("text", "literal", "{}", "System.Int32").requiresConfirmation).toBe(true);
  });

  it("preserves text between text syntaxes", () => {
    expect(plan("text", "text", "order.total + 1")).toEqual({
      requiresConfirmation: false,
      nextValue: "order.total + 1"
    });
  });

  it.each([
    [""],
    ["line one\nline two"],
    ["not valid in the target language ("]
  ])("carries the exact text value between text syntaxes (%s)", value => {
    expect(plan("text", "text", value)).toEqual({
      requiresConfirmation: false,
      nextValue: value
    });
  });

  it.each([
    [false, "false"],
    [0, "0"],
    [42, "42"],
    ["hello", "hello"]
  ])("preserves primitive Literal %s as visible text", (value, expected) => {
    expect(plan("literal", "text", value, "System.Object")).toEqual({
      requiresConfirmation: false,
      nextValue: expected
    });
  });

  it("preserves text when returning to a string Literal", () => {
    expect(plan("text", "literal", "hello", "System.String")).toEqual({
      requiresConfirmation: false,
      nextValue: "hello"
    });
  });

  it("requires confirmation when returning text to a non-string Literal", () => {
    expect(plan("text", "literal", "1 + 1", "System.Int32")).toEqual({
      requiresConfirmation: true,
      nextValue: "target-default"
    });
  });

  it.each([
    ["literal", "structured"],
    ["literal", "reference"],
    ["text", "structured"],
    ["text", "reference"],
    ["structured", "literal"],
    ["structured", "text"],
    ["structured", "structured"],
    ["structured", "reference"],
    ["reference", "literal"],
    ["reference", "text"],
    ["reference", "structured"],
    ["reference", "reference"]
  ] as const)("requires confirmation for a non-empty %s to %s transition", (source, target) => {
    expect(plan(source, target, { existing: true })).toEqual({
      requiresConfirmation: true,
      nextValue: "target-default"
    });
  });
});

describe("masked inputs", () => {
  type Mode = "literal" | "text" | "structured" | "reference";
  const stored = "stored-value-words";
  const sensitive = { isSensitive: true };

  it.each([
    ["a password hint", true, { uiHint: "password" }],
    ["a password hint in another casing", true, { uiHint: "Password" }],
    ["a sensitive declaration", true, sensitive],
    ["a secret-only declaration", true, { isCredential: true }],
    ["no hint or declaration", false, { isSensitive: false, isCredential: false }]
  ] as Array<[string, boolean, Partial<StudioActivityInputDescriptor>]>)("treats an input with %s as masked: %s", (_label, masked, declared) => {
    expect(isMaskedInput({ ...textDescriptor, ...declared })).toBe(masked);
  });

  it.each([
    ["a masked literal into a text syntax from the target's default, asking first", sensitive, "literal", "text", stored, { requiresConfirmation: true, nextValue: "target-default" }],
    ["an empty masked literal into a text syntax without asking", sensitive, "literal", "text", "", { requiresConfirmation: false, nextValue: "target-default" }],
    ["an ordinary literal into a text syntax by carrying it", {}, "literal", "text", stored, { requiresConfirmation: false, nextValue: stored }],
    ["a masked literal between literal syntaxes by carrying it", sensitive, "literal", "literal", stored, { requiresConfirmation: false, nextValue: stored }],
    ["masked source between text syntaxes by carrying it", sensitive, "text", "text", stored, { requiresConfirmation: false, nextValue: stored }],
    ["masked source into Literal by carrying it", sensitive, "text", "literal", stored, { requiresConfirmation: false, nextValue: stored }],
    ["a masked literal into Object from the target's default, asking first", sensitive, "literal", "structured", stored, { requiresConfirmation: true, nextValue: "target-default" }],
    ["a masked Object value into Literal from the target's default, asking first", sensitive, "structured", "literal", { token: stored }, { requiresConfirmation: true, nextValue: "target-default" }],
    ["a masked Object value, as JSON text from the wire, into a text syntax from the target's default, asking first", sensitive, "structured", "text", `{"token":"${stored}"}`, { requiresConfirmation: true, nextValue: "target-default" }],
    ["an empty masked Object value into a text syntax without asking", sensitive, "structured", "text", {}, { requiresConfirmation: false, nextValue: "target-default" }],
    ["a masked Object value into a reference from the target's default, asking first", sensitive, "structured", "reference", `{"token":"${stored}"}`, { requiresConfirmation: true, nextValue: "target-default" }],
    ["masked source into Object from the target's default, asking first", sensitive, "text", "structured", stored, { requiresConfirmation: true, nextValue: "target-default" }]
  ] as Array<[string, Partial<StudioActivityInputDescriptor>, Mode, Mode, unknown, object]>)("plans %s", (_label, declared, source, target, value, expected) => {
    expect(planInputSyntaxTransition({ ...textDescriptor, ...declared }, source, target, value, "target-default")).toEqual(expected);
  });

  // An allow-list: a mode added later, like one without a descriptor, masks what it stores.
  it.each([
    ["text", true],
    ["reference", true],
    ["literal", false],
    ["structured", false],
    [undefined, false],
    // An editing mode added after this was written.
    ["tabular" as Mode, false]
  ] as Array<[Mode | undefined, boolean]>)("shows a masked input's stored value under the %s editing mode: %s", (mode, shown) => {
    expect(showsMaskedValue(mode)).toBe(shown);
  });
});

describe("formatTypeName", () => {
  it("shortens namespaced and nested type names", () => {
    expect(formatTypeName("System.String")).toBe("String");
    expect(formatTypeName("MyApp.Outer+Inner")).toBe("Inner");
  });

  it("strips the assembly-qualified tail instead of leaking its fragments", () => {
    // The naive "text after the last dot" returned "0, Culture=neutral, PublicKeyToken=…" here.
    expect(formatTypeName("System.String, System.Private.CoreLib, Version=8.0.0.0, Culture=neutral, PublicKeyToken=7cec85d7bea7798e"))
      .toBe("String");
  });

  it("rebuilds generics as friendly labels", () => {
    expect(formatTypeName("System.Collections.Generic.ICollection`1[[System.String, System.Private.CoreLib]], System.Private.CoreLib"))
      .toBe("ICollection<String>");
    expect(formatTypeName("System.Collections.Generic.ICollection`1[System.Int32]")).toBe("ICollection<Int32>");
    expect(formatTypeName("System.Collections.Generic.Dictionary`2[[System.String, mscorlib],[System.Int32, mscorlib]]"))
      .toBe("Dictionary<String, Int32>");
  });

  it("renders arrays, including arrays of generics", () => {
    expect(formatTypeName("System.Int32[]")).toBe("Int32[]");
    expect(formatTypeName("System.Int32[][], mscorlib")).toBe("Int32[][]");
    expect(formatTypeName("System.Collections.Generic.List`1[[System.Int32, mscorlib]][], mscorlib"))
      .toBe("List<Int32>[]");
  });

  it("handles bare arity and falls back to the raw value when unparseable", () => {
    expect(formatTypeName("System.Collections.Generic.ICollection`1")).toBe("ICollection");
    expect(formatTypeName("")).toBe("");
  });
});

describe("collection literal authoring", () => {
  it("recognizes generic collection types and recovers the element type", () => {
    expect(describeCollectionType("System.Collections.Generic.List`1[[System.String, mscorlib]], mscorlib"))
      .toEqual({ elementTypeName: "System.String" });
    expect(describeCollectionType("System.Collections.Generic.ICollection`1[System.Int32]"))
      .toEqual({ elementTypeName: "System.Int32" });
  });

  it("recognizes a collection without recoverable element args (bare arity)", () => {
    expect(describeCollectionType("System.Collections.Generic.ICollection`1"))
      .toEqual({ elementTypeName: null });
  });

  it("recognizes array types", () => {
    expect(describeCollectionType("System.String[]")).toEqual({ elementTypeName: "System.String" });
    expect(describeCollectionType("System.Int32[], mscorlib")).toEqual({ elementTypeName: "System.Int32" });
  });

  it("returns null for non-collection and dictionary types", () => {
    expect(describeCollectionType("System.String")).toBeNull();
    expect(describeCollectionType("")).toBeNull();
    expect(describeCollectionType("System.Collections.Generic.IDictionary`2[System.String,System.Int32]")).toBeNull();
  });

  it("treats json/code hints and an explicit flag as repeater opt-outs", () => {
    expect(isRepeaterOptOut({ name: "X", typeName: "List`1", uiHint: "json" })).toBe(true);
    expect(isRepeaterOptOut({ name: "X", typeName: "List`1", uiHint: "code" })).toBe(true);
    expect(isRepeaterOptOut({ name: "X", typeName: "List`1", uiSpecifications: { repeater: false } })).toBe(true);
    expect(isRepeaterOptOut({ name: "X", typeName: "List`1" })).toBe(false);
    expect(isRepeaterOptOut({ name: "X", typeName: "List`1", uiHint: "multiline" })).toBe(false);
  });

  it("coerces stored values into item arrays without guessing delimiters", () => {
    expect(toLiteralCollection(["a", "b"])).toEqual(["a", "b"]);
    expect(toLiteralCollection(null)).toEqual([]);
    expect(toLiteralCollection("")).toEqual([]);
    expect(toLiteralCollection('["a","b"]')).toEqual(["a", "b"]);
    // Legacy comma string is preserved as one item rather than silently split.
    expect(toLiteralCollection("Hello World, Goodbye")).toEqual(["Hello World, Goodbye"]);
  });

  it("types new item defaults from the element type", () => {
    expect(defaultCollectionItem("System.Boolean")).toBe(false);
    expect(defaultCollectionItem("System.String")).toBe("");
    expect(defaultCollectionItem(null)).toBe("");
  });

  it("builds an unwrapped element descriptor with the element type", () => {
    const element = makeCollectionElementDescriptor(
      { name: "Lines", typeName: "ICollection`1", uiHint: "singleline", description: "All lines" },
      "System.String"
    );
    expect(element).toMatchObject({ name: "Lines", typeName: "System.String", isWrapped: false, description: null });
    expect(makeCollectionElementDescriptor({ name: "X", typeName: "ICollection`1" }, null).typeName).toBe("System.String");
  });

  it("moves items immutably and ignores out-of-range moves", () => {
    const items = ["a", "b", "c"];
    expect(moveCollectionItem(items, 0, 1)).toEqual(["b", "a", "c"]);
    expect(moveCollectionItem(items, 2, 0)).toEqual(["c", "a", "b"]);
    expect(moveCollectionItem(items, 0, 0)).toBe(items);
    expect(moveCollectionItem(items, 0, 5)).toBe(items);
    expect(items).toEqual(["a", "b", "c"]);
  });
});

describe("dictionary literal authoring", () => {
  it.each([
    "System.Collections.Generic.IDictionary`2[System.String,System.Int32]",
    "System.Collections.Generic.IReadOnlyDictionary`2[System.String,System.Int32]",
    "System.Collections.Generic.Dictionary`2[[System.String, mscorlib],[System.Int32, mscorlib]], mscorlib",
    "System.Collections.Generic.SortedDictionary`2[System.String,System.Int32]",
    "System.Collections.Concurrent.ConcurrentDictionary`2[System.String,System.Int32]",
    "System.Collections.Immutable.ImmutableDictionary`2[System.String,System.Int32]",
    "System.Collections.Immutable.ImmutableSortedDictionary`2[System.String,System.Int32]"
  ])("recognizes the supported string-keyed family %s", typeName => {
    expect(describeDictionaryType(typeName)).toEqual({ valueTypeName: "System.Int32" });
  });

  it("preserves a nested assembly-qualified value type", () => {
    expect(describeDictionaryType(
      "System.Collections.Generic.Dictionary`2[[System.String, System.Private.CoreLib],[System.Collections.Generic.List`1[[System.Int32, System.Private.CoreLib]], System.Private.CoreLib]], System.Private.CoreLib"
    )).toEqual({ valueTypeName: "System.Collections.Generic.List`1[[System.Int32, System.Private.CoreLib]]" });
  });

  it.each([
    "System.Collections.Generic.Dictionary`2[System.Int32,System.String]",
    "System.Collections.Generic.KeyValuePair`2[System.String,System.Int32]",
    "Company.Dictionary`2[System.String,System.Int32]",
    "System.Collections.Generic.Dictionary`2",
    "System.Collections.Generic.List`1[System.String]"
  ])("rejects unsupported or indeterminate type %s", typeName => {
    expect(describeDictionaryType(typeName)).toBeNull();
  });

  it("uses an empty object as the default dictionary value", () => {
    expect(getLiteralDefaultValue({
      name: "Headers",
      typeName: "System.Collections.Generic.IDictionary`2[System.String,System.String]"
    })).toEqual({});
  });

  // Under #945 the typeName is the element alias, so a typeName-only parse would hand back a scalar ""
  // and switching an element-alias collection into Literal mode would start it as text, not a list.
  it("uses the descriptor's collectionKind, not its typeName, for element-alias defaults", () => {
    expect(getLiteralDefaultValue({ name: "SupportedMethods", typeName: "System.String", collectionKind: "List" })).toEqual([]);
    expect(getLiteralDefaultValue({ name: "Headers", typeName: "System.String", collectionKind: "Dictionary" })).toEqual({});
    expect(getLiteralDefaultValue({ name: "Path", typeName: "System.String", collectionKind: "Single" })).toBe("");
    expect(getLiteralDefaultValue({ name: "Payload", typeName: "System.Text.Json.JsonElement?", collectionKind: "single" })).toBeNull();
  });
});

describe("descriptor-aware collection/dictionary detection (collectionKind, #945)", () => {
  const input = (overrides: Partial<StudioActivityInputDescriptor>): StudioActivityInputDescriptor =>
    ({ name: "X", typeName: "System.Int32", ...overrides });

  it("treats a collectionKind of List/Array/HashSet as a collection with the element-alias typeName", () => {
    for (const kind of ["List", "Array", "HashSet"] as const) {
      expect(describeCollectionForInput(input({ typeName: "System.Int32", collectionKind: kind })))
        .toEqual({ elementTypeName: "System.Int32" });
      expect(describeDictionaryForInput(input({ typeName: "System.Int32", collectionKind: kind }))).toBeNull();
    }
  });

  it("still parses a full collection type name when the backend sends one alongside the kind", () => {
    expect(describeCollectionForInput(input({ typeName: "System.String[]", collectionKind: "Array" })))
      .toEqual({ elementTypeName: "System.String" });
  });

  it("treats a collectionKind of Dictionary as a dictionary, defaulting the value type to the alias", () => {
    expect(describeDictionaryForInput(input({ typeName: "System.Int32", collectionKind: "Dictionary" })))
      .toEqual({ valueTypeName: "System.Int32" });
    expect(describeCollectionForInput(input({ typeName: "System.Int32", collectionKind: "Dictionary" }))).toBeNull();
  });

  it("does not treat a Single collectionKind as a collection or dictionary", () => {
    expect(describeCollectionForInput(input({ typeName: "System.Int32", collectionKind: "Single" }))).toBeNull();
    expect(describeDictionaryForInput(input({ typeName: "System.Int32", collectionKind: "Single" }))).toBeNull();
  });

  it("falls back to typeName parsing when collectionKind is absent (older backends)", () => {
    expect(describeCollectionForInput(input({ typeName: "System.Collections.Generic.List`1[System.String]" })))
      .toEqual({ elementTypeName: "System.String" });
    expect(describeDictionaryForInput(input({ typeName: "System.Collections.Generic.IDictionary`2[System.String,System.Int32]" })))
      .toEqual({ valueTypeName: "System.Int32" });
    expect(describeCollectionForInput(input({ typeName: "System.Int32" }))).toBeNull();
  });
});

// A list input can arrive as an "Object" expression holding JSON text (drafts saved before structured Literals
// stayed typed on the wire, Object-authored templates, imports). Read as-is, the syntax picker would say "Object"
// and the checklist would be replaced by the raw JSON summary. Reading restores the Literal syntax for the inputs
// where Literal and Object describe the identical value.
describe("Object-to-Literal demotion on read", () => {
  const listInput: StudioActivityInputDescriptor = {
    name: "SupportedMethods",
    referenceKey: "supportedMethods",
    typeName: "System.String",
    collectionKind: "List",
    isWrapped: true
  };
  const objectExpression = (value: unknown) => ({
    ...activity("http"),
    supportedMethods: { typeName: "", expression: { type: "Object", value } }
  });

  it("restores Literal and parses the JSON array the wire round-trip left behind", () => {
    expect(readWrappedInput(objectExpression('["GET","POST"]'), listInput).expression)
      .toEqual({ type: "Literal", value: ["GET", "POST"] });
  });

  it("restores Literal for an already-structured value that never reached the wire", () => {
    expect(readWrappedInput(objectExpression(["GET"]), listInput).expression)
      .toEqual({ type: "Literal", value: ["GET"] });
  });

  it("restores Literal for a dictionary input's JSON object", () => {
    const dictionaryInput = { ...listInput, collectionKind: "Dictionary" } as StudioActivityInputDescriptor;
    expect(readWrappedInput(objectExpression('{"a":1}'), dictionaryInput).expression)
      .toEqual({ type: "Literal", value: { a: 1 } });
  });

  // A shape that disagrees with the descriptor would be silently rewritten by the Literal editor the
  // moment the row rendered — `toLiteralCollection({})` yields `[{}]`, and the dictionary editor
  // flattens an array to `{}`. Opening and saving a workflow must never alter an authored value.
  it("keeps a collection input's non-array Object value as Object", () => {
    expect(readWrappedInput(objectExpression('{"a":1}'), listInput).expression)
      .toEqual({ type: "Object", value: '{"a":1}' });
  });

  it("keeps a dictionary input's array Object value as Object", () => {
    const dictionaryInput = { ...listInput, collectionKind: "Dictionary" } as StudioActivityInputDescriptor;
    expect(readWrappedInput(objectExpression("[]"), dictionaryInput).expression)
      .toEqual({ type: "Object", value: "[]" });
  });

  it("reports a shape conflict through the JSON string an Object value carries", () => {
    expect(conflictsWithStructuredEditor("dictionary", "[]")).toBe(true);
    expect(conflictsWithStructuredEditor("dictionary", [])).toBe(true);
    expect(conflictsWithStructuredEditor("collection", '{"a":1}')).toBe(true);
    expect(conflictsWithStructuredEditor("collection", { a: 1 })).toBe(true);
  });

  // Half-typed JSON has no confirmable shape, so the structured editors must not touch it — the
  // repeater would otherwise wrap the broken text into a one-item list on sight.
  it("reports a conflict for JSON-looking text that does not parse", () => {
    for (const value of ['["GET"', "{", '{"a":', "[1,2,"]) {
      expect(conflictsWithStructuredEditor("collection", value)).toBe(true);
      expect(conflictsWithStructuredEditor("dictionary", value)).toBe(true);
    }
  });

  it("reports no conflict for matching shapes, scalars, or absent values", () => {
    expect(conflictsWithStructuredEditor("collection", '["GET"]')).toBe(false);
    expect(conflictsWithStructuredEditor("dictionary", '{"a":1}')).toBe(false);
    // Scalars and empties keep the editors' long-standing coercions (a bare string becomes one row).
    for (const value of ["", null, undefined, "GET", 42]) {
      expect(conflictsWithStructuredEditor("collection", value)).toBe(false);
      expect(conflictsWithStructuredEditor("dictionary", value)).toBe(false);
    }
  });

  it("leaves an unparsable value as Object so it stays repairable in the JSON editor", () => {
    expect(readWrappedInput(objectExpression('["GET"'), listInput).expression)
      .toEqual({ type: "Object", value: '["GET"' });
  });

  it("leaves a scalar input's Object expression untouched", () => {
    const scalarInput = { ...listInput, collectionKind: "Single" } as StudioActivityInputDescriptor;
    expect(readWrappedInput(objectExpression('["GET"]'), scalarInput).expression)
      .toEqual({ type: "Object", value: '["GET"]' });
  });

  it("keeps Object for a repeater opt-out, the persistent raw-JSON affordance", () => {
    const jsonInput = { ...listInput, uiHint: "json" } as StudioActivityInputDescriptor;
    expect(readWrappedInput(objectExpression('["GET"]'), jsonInput).expression)
      .toEqual({ type: "Object", value: '["GET"]' });
  });

  it("does not disturb computed expressions, whose values are strings", () => {
    const node = { ...activity("http"), supportedMethods: { typeName: "", expression: { type: "JavaScript", value: "getVerbs()" } } };
    expect(readWrappedInput(node, listInput).expression).toEqual({ type: "JavaScript", value: "getVerbs()" });
  });
});

// Migrated and imported drafts carry a JSON-typed scalar (HTTP Body) as a Literal object. A scalar's Literal editors are
// text fields, which would show "[object Object]", so it is presented as the Object (JSON) expression instead.
describe("structured Literal on a scalar input on read", () => {
  const bodyInput: StudioActivityInputDescriptor = {
    name: "Body",
    referenceKey: "body",
    typeName: "System.Text.Json.JsonElement",
    isWrapped: true
  };
  const literalExpression = (value: unknown) => ({
    ...activity("http"),
    body: { typeName: "", expression: { type: "Literal", value } }
  });

  it("presents a Literal object as Object JSON text", () => {
    expect(readWrappedInput(literalExpression({ message: "Hello", count: 2 }), bodyInput).expression)
      .toEqual({ type: "Object", value: '{\n  "message": "Hello",\n  "count": 2\n}' });
  });

  it("presents a Literal array as Object JSON text", () => {
    expect(readWrappedInput(literalExpression([1, true]), bodyInput).expression)
      .toEqual({ type: "Object", value: "[\n  1,\n  true\n]" });
  });

  it("leaves scalar Literal values alone", () => {
    for (const value of ["Hello", 5, true, null]) {
      expect(readWrappedInput(literalExpression(value), bodyInput).expression).toEqual({ type: "Literal", value });
    }
  });

  it("leaves a collection input's Literal list to the repeater", () => {
    const listInput = { ...bodyInput, typeName: "System.String", collectionKind: "List" } as StudioActivityInputDescriptor;
    expect(readWrappedInput(literalExpression(["GET"]), listInput).expression).toEqual({ type: "Literal", value: ["GET"] });
  });

  it("leaves a dictionary input's Literal object to the dictionary editor", () => {
    const dictionaryInput = { ...bodyInput, typeName: "System.String", collectionKind: "Dictionary" } as StudioActivityInputDescriptor;
    expect(readWrappedInput(literalExpression({ a: "1" }), dictionaryInput).expression).toEqual({ type: "Literal", value: { a: "1" } });
  });
});

// An unset input reads its descriptor default. Run JavaScript Arguments is a JsonElement defaulting to `{}`, which the
// scalar text field showed as "[object Object]" (#5373); it is presented as Object JSON like a stored Literal object.
describe("structured default on an unset scalar input", () => {
  const argumentsInput: StudioActivityInputDescriptor = {
    name: "Arguments",
    referenceKey: "Arguments",
    typeName: "System.Text.Json.JsonElement",
    isWrapped: true,
    defaultSyntax: "Literal",
    defaultValue: {}
  };

  it("presents an empty object default as Object JSON text", () => {
    expect(readWrappedInput(activity("script"), argumentsInput).expression).toEqual({ type: "Object", value: "{}" });
  });

  it("presents an object default with members as readable JSON keeping value types", () => {
    const input = { ...argumentsInput, defaultValue: { name: "Ada", count: 2, active: true, tags: ["a"], none: null } };
    const expression = readWrappedInput(activity("script"), input).expression;
    expect(expression.type).toBe("Object");
    expect(JSON.parse(expression.value as string)).toEqual({ name: "Ada", count: 2, active: true, tags: ["a"], none: null });
  });

  it("stays Object after an edit in the Object editor, holding the parsed JSON", () => {
    const edited = withLiteralValue(readWrappedInput(activity("script"), argumentsInput), { customer: { id: 7 } });
    expect(edited.expression).toEqual({ type: "Object", value: { customer: { id: 7 } } });
  });

  it("leaves scalar, list and dictionary defaults alone", () => {
    expect(readWrappedInput(activity("script"), { ...argumentsInput, typeName: "System.String", defaultValue: "hi" }).expression)
      .toEqual({ type: "Literal", value: "hi" });
    expect(readWrappedInput(activity("script"), { ...argumentsInput, typeName: "System.String", collectionKind: "List", defaultValue: ["GET"] } as StudioActivityInputDescriptor).expression)
      .toEqual({ type: "Literal", value: ["GET"] });
    expect(readWrappedInput(activity("script"), { ...argumentsInput, typeName: "System.String", collectionKind: "Dictionary", defaultValue: { a: "1" } } as StudioActivityInputDescriptor).expression)
      .toEqual({ type: "Literal", value: { a: "1" } });
  });
});

describe("secret-only input values", () => {
  const secretOnly: StudioActivityInputDescriptor = {
    name: "Authorization",
    referenceKey: "authorization",
    typeName: "System.String",
    isWrapped: true,
    isSensitive: true,
    isCredential: true,
    defaultSyntax: "Literal"
  };
  const nodeWith = (value: unknown): ActivityNode => ({ ...activity("http"), ...(value === undefined ? {} : { authorization: value }) });
  const wire = (node: ActivityNode) => canonicalizeStateForWire({ rootActivity: node } as never).rootActivity!;

  it("recognizes only an explicit secret-only declaration", () => {
    expect(acceptsOnlySecretReference(secretOnly)).toBe(true);
    expect(acceptsOnlySecretReference({ ...secretOnly, isCredential: false })).toBe(false);
    expect(acceptsOnlySecretReference({ ...secretOnly, isCredential: null })).toBe(false);
    expect(acceptsOnlySecretReference({ ...secretOnly, isCredential: undefined, isSensitive: true })).toBe(false);
  });

  it("defaults an unauthored input to the Secret syntax ahead of the descriptor's default syntax", () => {
    expect(readWrappedInput(nodeWith(undefined), secretOnly)).toEqual({
      typeName: "System.String",
      expression: { type: "Secret", value: null }
    });
    expect(readWrappedInput(nodeWith(undefined), { ...secretOnly, isCredential: false }).expression.type).toBe("Literal");
  });

  it("reads a value authored under another syntax as an empty Secret without exposing it, keeping the binding's extras", () => {
    const stored = {
      typeName: "System.String",
      expression: { type: "Literal", value: "plain-old-words" },
      argumentExtras: { isSensitive: true }
    };

    const read = readWrappedInput(nodeWith(stored), secretOnly);

    expect(read.expression).toEqual({ type: "Secret", value: null });
    expect(read.argumentExtras).toEqual({ isSensitive: true });
    expect(JSON.stringify(read)).not.toContain("plain-old-words");
  });

  it("keeps an authored Secret Reference", () => {
    const reference = { name: "tokens", typeName: "text" };

    expect(readWrappedInput(nodeWith({ typeName: "System.String", expression: { type: "Secret", value: reference } }), secretOnly).expression)
      .toEqual({ type: "Secret", value: reference });
  });

  it("leaves reading an input that is not secret-only unchanged", () => {
    const plain = { ...secretOnly, isCredential: false, isSensitive: true };

    expect(readWrappedInput(nodeWith({ typeName: "System.String", expression: { type: "Literal", value: "hello" } }), plain).expression)
      .toEqual({ type: "Literal", value: "hello" });
  });

  it("serializes a picked reference as a Secret binding that keeps the binding's extras, and an input without a binding as unbound", () => {
    const stored = nodeWith({
      typeName: "System.String",
      expression: { type: "Literal", value: "plain-old-words" },
      argumentExtras: { isSensitive: true }
    });
    const picked = writeInputValue(stored, secretOnly, withLiteralValue(readWrappedInput(stored, secretOnly), { name: "tokens" }));

    expect(wire(picked).inputs).toEqual([
      { isSensitive: true, referenceKey: "authorization", value: { value: '{"name":"tokens"}', expressionType: "Secret" } }
    ]);

    const unbound = clearSecretOnlyInput(picked, secretOnly, null)!;
    expect(unbound).not.toHaveProperty("authorization");
    expect(wire(unbound).inputs).toEqual([]);
  });

  it("unbinds a secret-only input only when it is cleared", () => {
    const bound = nodeWith({ typeName: "System.String", expression: { type: "Secret", value: { name: "tokens" } } });

    expect(clearSecretOnlyInput(bound, secretOnly, null)).toEqual(activity("http"));
    expect(clearSecretOnlyInput(bound, secretOnly, "")).toEqual(activity("http"));
    expect(clearSecretOnlyInput(bound, secretOnly, { name: "tokens" })).toBeNull();
    expect(clearSecretOnlyInput(bound, { ...secretOnly, isCredential: false }, null)).toBeNull();
  });

  it("round-trips a Secret binding through the wire", () => {
    const state = { rootActivity: { ...activity("http"), inputs: [{ referenceKey: "authorization", value: { value: { name: "tokens" }, expressionType: "Secret" } }] } };

    const expanded = expandStateFromWire(state as never).rootActivity!;

    expect(readWrappedInput(expanded, secretOnly).expression).toEqual({ type: "Secret", value: { name: "tokens" } });
  });
});

function activity(nodeId: string): ActivityNode {
  return {
    nodeId,
    activityVersionId: `${nodeId}-version`,
    inputs: [],
    outputs: [],
    structure: null
  };
}

function sequenceRoot(activities: ActivityNode[], nodeId = "root"): ActivityNode {
  return {
    nodeId,
    activityVersionId: `${nodeId}-sequence-version`,
    inputs: [],
    outputs: [],
    structure: {
      kind: "elsa.sequence.structure",
      schemaVersion: "1.0.0",
      payload: { activities }
    }
  };
}
