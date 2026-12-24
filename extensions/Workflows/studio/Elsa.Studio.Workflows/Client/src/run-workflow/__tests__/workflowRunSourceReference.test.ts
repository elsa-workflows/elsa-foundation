import { describe, expect, expectTypeOf, it } from "vitest";
import type { WorkflowExecutableReference } from "../../workflow-model/workflowTypes";
import { findPublishedRunReference } from "../useExecutableWorkflowRun";

describe("published executable run source selection", () => {
  it("models sourceKind as the only executable source discriminator", () => {
    expectTypeOf<WorkflowExecutableReference>().toHaveProperty("sourceKind");
    expectTypeOf<WorkflowExecutableReference>().not.toHaveProperty("sourceType");
  });

  it("falls back to source-reference ID order when publication dates are invalid", () => {
    const references = [reference("ref-z"), reference("ref-a")];

    expect(findPublishedRunReference(references)?.sourceReferenceId).toBe("ref-a");
  });
});

function reference(sourceReferenceId: string): WorkflowExecutableReference {
  return {
    sourceReferenceId,
    artifactId: "artifact-1",
    definitionId: "definition-1",
    definitionVersionId: "version-1",
    artifactVersion: "1.0.0",
    createdAt: "not-a-date",
    publishedAt: "also-not-a-date",
    scope: "Published"
  };
}
