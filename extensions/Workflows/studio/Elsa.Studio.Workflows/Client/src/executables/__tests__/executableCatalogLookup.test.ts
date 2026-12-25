import { describe, expect, it } from "vitest";
import { buildExecutableActivityGraph, isGhostFact } from "../executableGraph";
import type { ActivityCatalogItem } from "../../workflow-model/workflowTypes";

const catalogItem = (overrides: Partial<ActivityCatalogItem> = {}): ActivityCatalogItem => ({
  activityVersionId: "httpendpoint-v1",
  activityTypeKey: "Elsa.HttpEndpoint",
  version: "1.1.0",
  category: "Http",
  displayName: "Http Endpoint",
  executionType: "Action",
  inputs: [],
  outputs: [],
  ...overrides
});

const endpointNode = (activityType: string) => ({
  executableNodeId: "endpoint",
  authoredActivityId: "endpoint",
  activityType,
  activityTypeVersion: "1.1.0"
});

describe("executable lookup by activity type and version", () => {
  it("resolves a node to the catalog row of its version", () => {
    const graph = buildExecutableActivityGraph(
      endpointNode("Elsa.HttpEndpoint") as never,
      [
        catalogItem({ activityVersionId: "httpendpoint-v2", version: "2.0.0" }),
        catalogItem()
      ]
    );

    expect(graph.root.activityVersionId).toBe("httpendpoint-v1");
    expect(graph.factsByNodeId.get("endpoint")?.catalogActivityVersionId).toBe("httpendpoint-v1");
    expect(isGhostFact(graph.factsByNodeId.get("endpoint"))).toBe(false);
  });

  it("keeps the node a ghost when the catalog has no matching key", () => {
    const graph = buildExecutableActivityGraph(
      endpointNode("Elsa.HttpEndpoint") as never,
      [catalogItem({ activityTypeKey: "Acme.OtherEndpoint" })]
    );

    expect(isGhostFact(graph.factsByNodeId.get("endpoint"))).toBe(true);
  });
});
