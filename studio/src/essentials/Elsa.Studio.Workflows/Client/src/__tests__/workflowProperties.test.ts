import { describe, expect, it } from "vitest";
import {
  createInput,
  createOutput,
  createVariable,
  defaultEditorFor,
  descriptorAlias,
  friendlyTypeLabel,
  generateUniqueName,
  isPersistenceMode,
  literalDefault,
  makeArgumentType,
  parseWorkflowInputDefault,
  readArgumentType,
  readIncidentStrategyReference,
  readStoredPersistenceMode,
  readStringField,
  readVariableDefault,
  variableDefaultFromEditor,
  readWorkflowInputDefault,
  shortenTypeName,
  updateInput,
  updateIncidentStrategyReference,
  updateOutput,
  updatePersistenceMode,
  updateVariable
} from "../workflowProperties";
import type { VariableDefinition, VariableTypeDescriptor, WorkflowInput } from "../workflowTypes";

describe("incident strategy options", () => {
  it("updates an exact strategy reference without losing unknown strategy-option fields", () => {
    const existing = {
      activationStrategyType: "Singleton",
      futureOption: { preserve: true },
      incidentStrategy: {
        alias: "Fault",
        version: "1",
        futureReferenceField: { preserve: true }
      }
    };

    const updated = updateIncidentStrategyReference(existing, {
      alias: "Acme.Operations.Review",
      version: "2026.07"
    });

    expect(readIncidentStrategyReference(updated)).toEqual({
      alias: "Acme.Operations.Review",
      version: "2026.07"
    });
    expect(updated).toMatchObject({
      activationStrategyType: "Singleton",
      futureOption: { preserve: true },
      incidentStrategy: {
        alias: "Acme.Operations.Review",
        version: "2026.07",
        futureReferenceField: { preserve: true }
      }
    });
  });
});

describe("persistence mode option", () => {
  it("recognizes only the exact mode names and keeps the raw stored value readable", () => {
    expect(isPersistenceMode(readStoredPersistenceMode({ persistenceMode: "Ephemeral" }))).toBe(true);
    expect(isPersistenceMode(readStoredPersistenceMode({ persistenceMode: "balanced" }))).toBe(false);
    expect(readStoredPersistenceMode({ persistenceMode: "Coalesced" })).toBe("Coalesced");
    expect(readStoredPersistenceMode({})).toBeNull();
    expect(readStoredPersistenceMode(null)).toBeNull();
  });

  it("sets a mode without losing sibling strategy options", () => {
    const existing = {
      futureOption: { preserve: true },
      incidentStrategy: { alias: "Fault", version: "1" },
      persistenceMode: "Durable"
    };

    expect(updatePersistenceMode(existing, "Ephemeral")).toEqual({
      futureOption: { preserve: true },
      incidentStrategy: { alias: "Fault", version: "1" },
      persistenceMode: "Ephemeral"
    });
  });

  it("removes the field for the host default instead of storing null", () => {
    const updated = updatePersistenceMode({ futureOption: 1, persistenceMode: "Balanced" }, null);

    expect(updated).toEqual({ futureOption: 1 });
    expect("persistenceMode" in updated).toBe(false);
  });
});

describe("variable shape construction", () => {
  it("creates a canonical VariableDefinition with a generated reference key and the expected keys", () => {
    const variable = createVariable({ name: "IsValid" });

    expect(Object.keys(variable).sort()).toEqual(
      ["default", "name", "referenceKey", "storageDriverType", "type"].sort()
    );
    expect(variable.referenceKey).toBeTypeOf("string");
    expect(variable.referenceKey.length).toBeGreaterThan(0);
    expect(variable.name).toBe("IsValid");
    expect(variable.type).toEqual({ alias: "String", collectionKind: "Single" });
    expect(variable.storageDriverType).toBeNull();
    expect(variable.default).toBeNull();
  });

  it("uses the supplied alias for an explicit type", () => {
    const variable = createVariable({ name: "Count", alias: "Int32" });
    expect(variable.type).toEqual({ alias: "Int32", collectionKind: "Single" });
  });

  it("builds an argument type, defaulting the collection kind to Single", () => {
    expect(makeArgumentType("Boolean")).toEqual({ alias: "Boolean", collectionKind: "Single" });
    expect(makeArgumentType("String", "List")).toEqual({ alias: "String", collectionKind: "List" });
    expect(makeArgumentType("")).toEqual({ alias: "String", collectionKind: "Single" });
  });

  it("reads a stored argument type tolerantly", () => {
    expect(readArgumentType({ type: { alias: "Guid", collectionKind: "HashSet" } })).toEqual({ alias: "Guid", collectionKind: "HashSet" });
    expect(readArgumentType({ type: { alias: "String", collectionKind: "single" } })).toEqual({ alias: "String", collectionKind: "Single" });
    expect(readArgumentType({ type: { alias: "String", collectionKind: "array" } })).toEqual({ alias: "String", collectionKind: "Array" });
    expect(readArgumentType({ type: "String" })).toEqual({ alias: "String", collectionKind: "Single" });
    expect(readArgumentType({ type: { alias: "X", collectionKind: "Nope" } })).toEqual({ alias: "X", collectionKind: "Single" });
    expect(readArgumentType({})).toEqual({ alias: "", collectionKind: "Single" });
  });

  it("gives each created variable a unique reference key", () => {
    expect(createVariable({ name: "a" }).referenceKey).not.toBe(createVariable({ name: "b" }).referenceKey);
  });

  it("wraps and reads a literal default value", () => {
    expect(literalDefault("")).toBeNull();
    expect(literalDefault("False")).toEqual({ value: "False", expressionType: "Literal" });
    expect(readVariableDefault({ value: "False", expressionType: "Literal" })).toBe("False");
    expect(readVariableDefault(null)).toBe("");
  });

  it("shows text saved under another syntax as a JSON string in the JSON editor (#3190)", () => {
    expect(readVariableDefault({ value: "hello", expressionType: "Literal" }, "json")).toBe('"hello"');
    expect(readVariableDefault({ value: '{"a":1}', expressionType: "Literal" }, "json")).toBe('"{\\"a\\":1}"');
    expect(readVariableDefault({ value: '{"a":1}', expressionType: "Object" }, "json")).toBe('{"a":1}');
    expect(readVariableDefault({ value: { a: 1 }, expressionType: "Literal" }, "json")).toBe('{"a":1}');
    expect(readVariableDefault({ value: "hello", expressionType: "Literal" }, "text")).toBe("hello");
  });

  it("saves JSON editor text under the Object syntax and clears a whitespace-only default (#3190)", () => {
    expect(variableDefaultFromEditor('{"a":1}', "json")).toEqual({ value: '{"a":1}', expressionType: "Object" });
    expect(variableDefaultFromEditor("", "json")).toBeNull();
    expect(variableDefaultFromEditor(" \n  ", "json")).toBeNull();
    expect(variableDefaultFromEditor(" text ", "text")).toEqual({ value: " text ", expressionType: "Literal" });
    expect(variableDefaultFromEditor("", "text")).toBeNull();
  });

  it("parses typed literal workflow defaults without rounding or losing empty and false values", () => {
    const numberInput = { ...createInput({ name: "Max", alias: "Int32" }), isRequired: true };
    const booleanInput = createInput({ name: "Enabled", alias: "Boolean" });
    const stringInput = createInput({ name: "Name" });
    const collectionInput = { ...createInput({ name: "Values", alias: "Int32" }), type: { alias: "Int32", collectionKind: "Array" as const } };

    expect(parseWorkflowInputDefault(numberInput, "10", "number")).toEqual({ value: 10 });
    expect(parseWorkflowInputDefault(booleanInput, "false", "checkbox")).toEqual({ value: false });
    expect(parseWorkflowInputDefault(stringInput, "", "text")).toEqual({ value: "" });
    expect(parseWorkflowInputDefault(collectionInput, "[0, 10]", "json")).toEqual({ value: [0, 10] });
    expect(parseWorkflowInputDefault({ ...numberInput, type: { alias: "Int64", collectionKind: "Single" } }, "9007199254740993", "number").error)
      .toContain("safe range");
    expect(parseWorkflowInputDefault(collectionInput, "{invalid", "json").error).toBe("Invalid JSON.");
    expect(readWorkflowInputDefault(false)).toBe("false");
    expect(readWorkflowInputDefault(null)).toBe("null");
  });

  it("round-trips every stored JSON default through the JSON editor (#3190)", () => {
    const objectInput = { ...createInput({ name: "Order", alias: "Object" }), isNullable: true };
    for (const stored of ["text", "", "{\"a\":1}", 42, true, null, { a: [1, "x"] }, ["x"]]) {
      const draft = readWorkflowInputDefault(stored, "json");
      expect(parseWorkflowInputDefault(objectInput, draft, "json")).toEqual({ value: stored });
    }
    expect(readWorkflowInputDefault("text", "json")).toBe('"text"');
    expect(readWorkflowInputDefault("text", "text")).toBe("text");
  });

  it("stores a storage driver as a bare alias string", () => {
    expect(createVariable({ name: "V", storageDriver: "Elsa.Memory.MemoryStorageDriver" }).storageDriverType).toBe(
      "Elsa.Memory.MemoryStorageDriver"
    );
    expect(createVariable({ name: "V", storageDriver: "" }).storageDriverType).toBeNull();
  });

  it("matches the canonical backend shape once fully edited", () => {
    let variable = createVariable({ name: "IsValid", alias: "Boolean" });
    variable = updateVariable(variable, { default: literalDefault("False") });

    expect(variable).toMatchObject({
      name: "IsValid",
      type: { alias: "Boolean", collectionKind: "Single" },
      default: { value: "False", expressionType: "Literal" }
    });
    expect(typeof variable.referenceKey).toBe("string");
  });

  it("preserves unknown fields when editing an existing variable", () => {
    const existing = {
      referenceKey: "abc",
      name: "Old",
      type: makeArgumentType("Boolean"),
      storageDriverType: null,
      default: null,
      // Field the editor does not know about — must survive the round-trip.
      customMetadata: { tag: "keep-me" }
    } as unknown as VariableDefinition;

    const updated = updateVariable(existing, { name: "New" });

    expect(updated.name).toBe("New");
    expect(updated.referenceKey).toBe("abc");
    expect(updated.customMetadata).toEqual({ tag: "keep-me" });
  });
});

describe("input shape construction", () => {
  it("creates a canonical input with a reference key and no default/read-only leftovers", () => {
    const input = createInput({ name: "OrderId" });
    expect(input).toMatchObject({
      name: "OrderId",
      type: { alias: "String", collectionKind: "Single" },
      displayName: "OrderId",
      description: "",
      category: "",
      uiHint: "singleline",
      storageDriverType: null,
      isRequired: false,
      isNullable: false
    });
    expect(input.referenceKey).toBeTypeOf("string");
    expect(input.referenceKey.length).toBeGreaterThan(0);
    // Defaults are absent until an author enables one; Elsa-3 read-only and collection fields are unsupported.
    expect("defaultValue" in input).toBe(false);
    expect("defaultSyntax" in input).toBe(false);
    expect("isReadOnly" in input).toBe(false);
    expect("isArray" in input).toBe(false);
  });

  it("preserves unknown fields when editing an input", () => {
    const existing = { ...createInput({ name: "OrderId" }), legacyFlag: true } as never;
    const updated = updateInput(existing, { isRequired: true });
    expect(updated.isRequired).toBe(true);
    expect((updated as Record<string, unknown>).legacyFlag).toBe(true);
  });

  it("updates the default display name when the input is renamed", () => {
    const existing = { ...createInput({ name: "Input1" }), customMetadata: { preserve: true } };

    const updated = updateInput(existing, { name: "Max" });

    expect(updated).toMatchObject({
      name: "Max",
      displayName: "Max",
      referenceKey: existing.referenceKey,
      type: existing.type,
      customMetadata: { preserve: true }
    });
  });

  it("preserves a custom display name when the input is renamed", () => {
    const existing = { ...createInput({ name: "Input1" }), displayName: "Maximum" };

    expect(updateInput(existing, { name: "Max" }).displayName).toBe("Maximum");
  });

  it("uses an explicitly patched display name when renaming", () => {
    const existing = createInput({ name: "Input1" });

    expect(updateInput(existing, { name: "Max", displayName: "Maximum value" })).toMatchObject({
      name: "Max",
      displayName: "Maximum value"
    });
  });

  it.each(["", undefined])("fills an empty or missing display name from the renamed input name", displayName => {
    const existing = { ...createInput({ name: "Input1" }), displayName } as WorkflowInput;

    expect(updateInput(existing, { name: "Max" }).displayName).toBe("Max");
  });

  it("does not change display-name metadata for a non-name edit", () => {
    const existing = { ...createInput({ name: "Input1" }), displayName: "" };

    expect(updateInput(existing, { isRequired: true }).displayName).toBe("");
  });
});

describe("output shape construction", () => {
  it("creates a canonical output with a reference key and the smaller field set", () => {
    const output = createOutput({ name: "Result", alias: "Boolean" });
    expect(JSON.parse(JSON.stringify(output)).isNullable).toBe(false);
    expect(output).toMatchObject({
      name: "Result",
      type: { alias: "Boolean", collectionKind: "Single" },
      displayName: "Result",
      description: "",
      category: ""
    });
    expect(output.referenceKey).toBeTypeOf("string");
    expect(output.referenceKey.length).toBeGreaterThan(0);
  });

  it("preserves unknown fields when editing an output", () => {
    const existing = { ...createOutput({ name: "Result" }), extra: 1 } as never;
    const updated = updateOutput(existing, { name: "Renamed" });
    expect(updated.name).toBe("Renamed");
    expect((updated as Record<string, unknown>).extra).toBe(1);
  });
});

describe("descriptor helpers", () => {
  const descriptors: VariableTypeDescriptor[] = [
    { alias: "Boolean", displayName: "Boolean", category: "Primitives", defaultEditor: "checkbox" },
    { alias: "DateTime", displayName: "Date/Time", category: "Primitives", defaultEditor: "date" },
    { alias: "Int32", displayName: "Integer", category: "Primitives", defaultEditor: "" },
    // Legacy wire data may omit `alias`; descriptorAlias falls back to typeName.
    { typeName: "Legacy.Type", displayName: "Legacy" } as VariableTypeDescriptor
  ];

  it("resolves the default editor hint for an alias, falling back to text", () => {
    expect(defaultEditorFor("Boolean", descriptors)).toBe("checkbox");
    expect(defaultEditorFor("DateTime", descriptors)).toBe("date");
    expect(defaultEditorFor("Int32", descriptors)).toBe("text");
    expect(defaultEditorFor("Unknown", descriptors)).toBe("text");
    expect(defaultEditorFor("Boolean", null)).toBe("text");
  });

  it("reads a descriptor's alias, tolerating legacy typeName", () => {
    expect(descriptorAlias(descriptors[0])).toBe("Boolean");
    expect(descriptorAlias(descriptors[3])).toBe("Legacy.Type");
  });
});

describe("name generation", () => {
  it("returns the first free indexed name", () => {
    expect(generateUniqueName("Variable", [])).toBe("Variable1");
    expect(generateUniqueName("Variable", ["Variable1", "Variable2"])).toBe("Variable3");
    expect(generateUniqueName("Variable", ["Variable1", "Variable3"])).toBe("Variable2");
  });
});

describe("display + field helpers", () => {
  it("shortens .NET type names", () => {
    expect(shortenTypeName("System.Collections.Generic.List`1, mscorlib")).toBe("List");
    expect(shortenTypeName("System.String")).toBe("String");
  });

  it("prefers an already-friendly display name", () => {
    expect(friendlyTypeLabel("Boolean", "System.Boolean")).toBe("Boolean");
    expect(friendlyTypeLabel(undefined, "System.Boolean")).toBe("Boolean");
    expect(friendlyTypeLabel("System.Int32", "System.Int32")).toBe("Int32");
  });

  it("reads string fields across casings", () => {
    expect(readStringField({ TypeName: "Boolean" }, ["typeName", "TypeName"])).toBe("Boolean");
    expect(readStringField({ value: 12 }, ["value"])).toBe("12");
    expect(readStringField({}, ["missing"])).toBe("");
  });
});
