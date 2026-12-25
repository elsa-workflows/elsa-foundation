import { describe, expect, it } from "vitest";
import { buildInputInspectionRows } from "../inputInspectionRows";
import type { ActivityExecutionInspectionValueSnapshot, WorkflowExecutableInputBinding } from "../../../workflow-model/workflowTypes";

describe("buildInputInspectionRows", () => {
  it("joins declarations, authored source, compiled behavior, and evidence only by ReferenceKey", () => {
    const rows = buildInputInspectionRows({
      declarations: [{ referenceKey: "message-key", name: "Message", displayName: "Message", typeName: "System.String" }],
      authoredSources: [{ executableNodeId: "node-1", inputKey: "message-key", expressionType: "JavaScript", value: "variables.message" }],
      compiledBindings: [{ inputKey: "message-key", inputName: "Message", source: "Expression", expression: { language: "JavaScript", expression: "variables.message" } }],
      evaluations: [evidence({ inputKey: "message-key", name: "Renamed" })]
    });

    expect(rows).toHaveLength(1);
    expect(rows[0]).toMatchObject({
      rowKey: "message-key",
      inputKey: "message-key",
      name: "Message",
      declaredType: "System.String",
      states: []
    });
    expect(rows[0]?.authoredSource?.value).toBe("variables.message");
    expect(rows[0]?.latestEvaluation?.name).toBe("Renamed");
  });

  it("orders the records of repeated attempts by capture time", () => {
    const rows = buildInputInspectionRows({
      evaluations: [
        evidence({ evidenceId: "second", capturedAt: "2026-07-16T10:02:00Z" }),
        evidence({ evidenceId: "first", capturedAt: "2026-07-16T10:01:00Z" })
      ]
    });

    expect(rows[0]?.evaluations.map(item => item.evidenceId)).toEqual(["first", "second"]);
    expect(rows[0]?.latestEvaluation?.evidenceId).toBe("second");
  });

  it("keeps duplicate and one-sided records visible and reports protected source independently", () => {
    const duplicate: WorkflowExecutableInputBinding = { inputKey: "secret-key", inputName: "Secret", source: "Reference", reference: { id: "safe-reference" } };
    const rows = buildInputInspectionRows({
      declarations: [{ referenceKey: "secret-key", name: "Secret", typeName: "System.String" }],
      compiledBindings: [duplicate, { ...duplicate, reference: { id: "other-reference" } }],
      authoredSourceAccess: "unavailable"
    });

    expect(rows).toHaveLength(2);
    expect(rows[0]?.states).toEqual(expect.arrayContaining(["compiledOnly", "sourceUnavailable", "unavailable", "duplicateKey"]));
    expect(rows[1]?.rowKey).toBe("secret-key:duplicate:1");
    expect(rows[1]?.states).toContain("duplicateKey");
  });

  it("preserves unknown structured binding discriminators without consulting legacy summary", () => {
    const rows = buildInputInspectionRows({
      compiledBindings: [{
        inputKey: "future-key",
        inputName: "Future",
        source: "FutureBinding",
        futureBinding: { discriminator: "opaque", value: 42 },
        summary: "must never be parsed"
      }]
    });

    expect(rows[0]?.compiledBinding?.futureBinding).toEqual({ discriminator: "opaque", value: 42 });
    expect(rows[0]?.states).toEqual(expect.arrayContaining(["missingDeclaration", "compiledOnly", "noEvaluation"]));
  });

  it.each(["redacted", "unavailable"] as const)("reports %s records without a declaration", accessState => {
    const rows = buildInputInspectionRows({ evaluations: [evidence({ accessState })] });

    expect(rows[0]?.states).toEqual(expect.arrayContaining(["orphanEvidence", accessState]));
  });

  it("uses the Runtime type descriptor ID when the host supplies only kind and id", () => {
    const rows = buildInputInspectionRows({
      evaluations: [evidence({ type: { kind: "alias", id: "Int32", schema: null } })]
    });

    expect(rows[0]?.declaredType).toBe("Int32");
  });
});

function evidence(overrides: Partial<ActivityExecutionInspectionValueSnapshot> = {}): ActivityExecutionInspectionValueSnapshot {
  return {
    evidenceId: "evidence-1",
    name: "Value",
    subject: "ActivityInput",
    inputKey: "value-key",
    captureMode: "Payload",
    type: { typeName: "System.String" },
    capturedAt: "2026-07-16T10:00:00Z",
    captureReason: "Captured.",
    isSensitive: false,
    accessState: "resolutionAvailable",
    metadata: {},
    ...overrides
  };
}
