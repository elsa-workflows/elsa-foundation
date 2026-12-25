import { describe, expect, it } from "vitest";
import { parseTaskFormSource, serializeTaskFormSource, validateTaskFields } from "../formDesignerModel";
import type { TaskForm } from "../taskApi";

describe("task form model", () => {
  it("reports empty and duplicate keys, invalid choices, and inverted numeric bounds", () => {
    const errors = validateTaskFields([
      { key: " ", label: "Missing key", kind: "choice", choices: ["", "A", "A"], required: false, readOnly: false },
      { key: "amount", label: "Amount", kind: "number", minimum: 10, maximum: 1, required: false, readOnly: false },
      { key: "amount", label: "Duplicate key", kind: "text", required: false, readOnly: false }
    ]);
    expect(errors[0]).toEqual(expect.arrayContaining(["Field key is required.", "Choice values cannot be blank.", "Choice values must be unique."]));
    expect(errors[1]).toContain("Minimum cannot exceed maximum.");
    expect(errors[1]).toContain("Field keys must be unique.");
    expect(errors[2]).toContain("Field keys must be unique.");
  });

  it("round-trips form JSON while keeping identity and system-owned fields immutable", () => {
    const form: TaskForm = {
      id: "contact", version: "4", name: "Contact", description: "For new suppliers.", provider: "elsa.basic-forms/1",
      fields: [
        { key: "email", label: "Email", kind: "text", required: true, readOnly: false, help: "Work address", maxLength: 80 },
        { key: "accepted", label: "Accept terms", kind: "boolean", required: true, readOnly: false, mustBeTrue: true, presentation: { display: "radio", trueLabel: "I agree", falseLabel: "I do not agree", unansweredLabel: "No answer" } }
      ]
    };
    const source = serializeTaskFormSource(form);
    expect(parseTaskFormSource(source, form)).toEqual(form);

    const changed = { ...form, name: "Contact updated", description: "For returning suppliers.", fields: [{ ...form.fields[0], label: "Email address" }] };
    expect(parseTaskFormSource(JSON.stringify(changed), form)).toEqual(changed);
    const optionalNulls = { ...form, fields: [{ ...form.fields[1], controlId: null, configuration: null, help: null, minimum: null, presentation: { display: "radio", trueLabel: "Agree", falseLabel: null, unansweredLabel: null } }] };
    expect(parseTaskFormSource(JSON.stringify(optionalNulls), form).fields[0].presentation).toEqual({ display: "radio", trueLabel: "Agree" });
    expect(() => parseTaskFormSource(JSON.stringify({ ...form, id: "other" }), form)).toThrow("identifier cannot be changed");
    expect(() => parseTaskFormSource(JSON.stringify({ ...form, version: "5" }), form)).toThrow("system-managed");
    expect(() => parseTaskFormSource(JSON.stringify({ ...form, provider: "other" }), form)).toThrow("system-managed");
    expect(() => parseTaskFormSource(JSON.stringify({ ...form, fields: [{ ...form.fields[1], presentation: { display: "checkbox", trueLabel: 42 } }] }), form)).toThrow("trueLabel must be a string");
    expect(() => parseTaskFormSource(JSON.stringify({ ...form, fields: [{ ...form.fields[0], presentation: { display: "radio" } }] }), form)).toThrow("supported by this field type");
    expect(() => parseTaskFormSource(JSON.stringify({ ...form, fields: [{ ...form.fields[0], mustBeTrue: true }] }), form)).toThrow("only supported for Boolean");
  });

  it("rejects malformed, unsafe, oversized, and wrongly typed source", () => {
    const form: TaskForm = { id: "contact", version: "1", name: "Contact", provider: "elsa.basic-forms/1", fields: [] };
    expect(() => parseTaskFormSource("{", form)).toThrow("valid JSON");
    expect(() => parseTaskFormSource("[]", form)).toThrow("form object");
    expect(() => parseTaskFormSource(JSON.stringify({ ...form, unexpected: true }), form)).toThrow("Unsupported property");
    expect(() => parseTaskFormSource(JSON.stringify({ ...form, fields: [{ key: "x", label: "X", kind: "text", required: "yes", readOnly: false }] }), form)).toThrow("must be booleans");
    expect(() => parseTaskFormSource(JSON.stringify({ ...form, fields: Array.from({ length: 101 }, (_, index) => ({ key: `field${index}`, label: "Field", kind: "text", required: false, readOnly: false })) }), form)).toThrow("at most 100");
  });
});
