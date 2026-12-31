import { describe, expect, it } from "vitest";
import {
  errorType,
  parseValidationErrorPath
} from "../validationDiagnostics";

describe("parseValidationErrorPath", () => {
  it("parses an activity input path", () => {
    expect(parseValidationErrorPath("node-1/inputs/Text")).toEqual({
      nodeId: "node-1",
      isWorkflowScope: false,
      bag: "inputs",
      referenceKey: "Text"
    });
  });

  it("parses Evaluate Decision input and pin paths used by the canvas footer", () => {
    expect(parseValidationErrorPath("eval-1/inputs/Inputs")).toEqual({
      nodeId: "eval-1",
      isWorkflowScope: false,
      bag: "inputs",
      referenceKey: "Inputs"
    });
    expect(parseValidationErrorPath("eval-1/inputs/Decision")).toEqual({
      nodeId: "eval-1",
      isWorkflowScope: false,
      bag: "inputs",
      referenceKey: "Decision"
    });
    expect(parseValidationErrorPath("eval-1/Inputs")).toMatchObject({ bag: null, referenceKey: null });
  });

  it("parses a workflow variable path", () => {
    expect(parseValidationErrorPath("$workflow/variables/Count")).toEqual({
      nodeId: null,
      isWorkflowScope: true,
      bag: "variables",
      referenceKey: "Count"
    });
  });

  it("parses a bare node path", () => {
    expect(parseValidationErrorPath("node-1")).toEqual({
      nodeId: "node-1",
      isWorkflowScope: false,
      bag: null,
      referenceKey: null
    });
  });

  it("tolerates empty / undefined input", () => {
    expect(parseValidationErrorPath(undefined).nodeId).toBeNull();
    expect(parseValidationErrorPath("").referenceKey).toBeNull();
  });
});

describe("unresolved-variable classification", () => {
  it("reads the type from `type`, falling back to `code`", () => {
    expect(errorType({ type: "X" })).toBe("X");
    expect(errorType({ code: "Y" })).toBe("Y");
    expect(errorType({})).toBe("");
  });
});
