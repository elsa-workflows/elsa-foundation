import { describe, expect, it } from "vitest";
import { workflowInstanceListQuery } from "../runtimeApi";

describe("workflow instance list client", () => {
  it("constructs the complete operational filter and cursor query", () => {
    const query = workflowInstanceListQuery({
      status: "Faulted",
      runKind: "PublishedRun",
      definitionId: "definition/1",
      workflowExecutionId: "execution 1",
      artifactId: "artifact+1",
      correlationId: "correlation&1",
      from: "2026-07-01T10:00:00.000Z",
      to: "2026-07-02T10:00:00.000Z",
      incidentHealth: "blocking",
      take: 50,
      cursor: "opaque/cursor+value="
    });

    expect(Object.fromEntries(new URLSearchParams(query))).toEqual({
      status: "Faulted",
      runKind: "PublishedRun",
      definitionId: "definition/1",
      workflowExecutionId: "execution 1",
      artifactId: "artifact+1",
      correlationId: "correlation&1",
      from: "2026-07-01T10:00:00.000Z",
      to: "2026-07-02T10:00:00.000Z",
      incidentHealth: "blocking",
      take: "50",
      cursor: "opaque/cursor+value="
    });
  });
});
