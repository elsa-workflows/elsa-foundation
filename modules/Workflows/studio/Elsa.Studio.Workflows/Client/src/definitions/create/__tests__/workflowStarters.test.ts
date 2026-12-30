import { describe, expect, it } from "vitest";
import { canonicalizeStateForWire } from "../../../workflow-model/activityInputWire";
import type { ActivityCatalogItem, ActivityNode, WorkflowDefinitionState } from "../../../workflow-model/workflowTypes";
import { flowchartActivity as flowchart, sequenceActivity as sequence, writeLine } from "../../../__tests__/fixtures";
import { getCreateInitialState } from "../createWorkflowInitialDocument";
import { createStarterState, getStarterAvailabilityReason, workflowStarters } from "../workflowStarters";

const authorable = (activity: ActivityCatalogItem) => ({ ...activity, authoringTemplate: { nodeId: "template", activityVersionId: activity.activityVersionId, inputs: [], outputs: [] } });
const flowchartActivity = authorable(flowchart);
const sequenceActivity = authorable(sequence);
const text = { ...writeLine, activityVersionId: "current-write-line", activityTypeKey: "Elsa.WriteLine" };
const endpoint = { ...writeLine, activityVersionId: "current-http-endpoint", activityTypeKey: "Elsa.HttpEndpoint" };
const response = { ...writeLine, activityVersionId: "current-http-response", activityTypeKey: "Elsa.WriteHttpResponse" };
const catalog = [flowchartActivity, sequenceActivity, text, endpoint, response];
const http = workflowStarters.find(starter => starter.id === "http")!;

function author(starter: string, root: { activityVersionId: string } | null) {
  const state = getCreateInitialState({ name: "Hello", description: "", rootActivityVersionId: root?.activityVersionId ?? null, starter }, catalog);
  const rootActivity = canonicalizeStateForWire(state as WorkflowDefinitionState).rootActivity!;
  const payload = rootActivity.structure!.payload as {
    activities: ActivityNode[]; startNodeId?: string; connections?: { source: { nodeId: string; port: string }; target: { nodeId: string } }[];
  };
  return { rootActivity, payload, versions: payload.activities.map(activity => activity.activityVersionId) };
}
const inputs = (activity: ActivityNode) => Object.fromEntries((activity.inputs as { referenceKey: string; value: { value: unknown } }[]).map(input => [input.referenceKey, input.value.value]));

describe("built-in workflow starters", () => {
  it.each([
    ["hello-world", [text.activityVersionId, text.activityVersionId]],
    ["http", [endpoint.activityVersionId, response.activityVersionId]]
  ])("authors %s as a flowchart by default, with its steps connected from the start", (starter, versions) => {
    const authored = author(starter, null);
    const [first, second] = authored.payload.activities;
    expect(authored.rootActivity.activityVersionId).toBe(flowchartActivity.activityVersionId);
    expect(authored.versions).toEqual(versions);
    expect(authored.payload.startNodeId).toBe(first.nodeId);
    expect(authored.payload.connections).toEqual([expect.objectContaining({ source: { nodeId: first.nodeId, port: "Done" }, target: { nodeId: second.nodeId } })]);
  });

  it.each([
    ["hello-world", [text.activityVersionId, text.activityVersionId]],
    ["http", [endpoint.activityVersionId, response.activityVersionId]]
  ])("authors %s as a sequence with the same steps in order", (starter, versions) => {
    const authored = author(starter, sequenceActivity);
    expect(authored.rootActivity.activityVersionId).toBe(sequenceActivity.activityVersionId);
    expect(authored.versions).toEqual(versions);
    expect(authored.payload.connections).toBeUndefined();
  });

  it("authors an endpoint that starts the workflow and answers with JSON", () => {
    const [request, reply] = author("http", null).payload.activities;
    expect(inputs(request)).toEqual({ CanStartWorkflow: true, Path: "/hello", SupportedMethods: '["POST"]' });
    expect(inputs(reply)).toEqual({ StatusCode: 200, ContentType: "application/json", Body: '{"message":"Hello from Elsa"}' });
  });

  it("names the activities that this server doesn't offer", () => {
    expect(getStarterAvailabilityReason(http, catalog)).toBeUndefined();
    const incomplete = [flowchartActivity, { ...endpoint, available: false, availabilityReason: "Switched off." }];
    expect(getStarterAvailabilityReason(http, incomplete)).toBe(
      "HTTP request and response is unavailable. HTTP Endpoint: Switched off. Write HTTP Response is not present in the activity catalog.");
    expect(() => createStarterState(http, null, incomplete)).toThrow("HTTP Endpoint is not available on this server.");
    expect(() => createStarterState(http, null, [endpoint, response])).toThrow("needs a flowchart or a sequence");
  });

  it.each([
    ["1.0.9", "1.0.10"],
    ["1.2.0-rc.1", "1.2.0"]
  ])("uses the highest available version: %s before %s", (lower, higher) => {
    const versions = [
      { ...endpoint, activityVersionId: "higher", version: higher },
      { ...endpoint, activityVersionId: "lower", version: lower },
      { ...endpoint, activityVersionId: "unavailable", version: "9.0.0", available: false }
    ];
    const state = createStarterState(http, null, [flowchartActivity, response, ...versions]);
    expect((state.rootActivity.structure!.payload as { activities: ActivityNode[] }).activities[0].activityVersionId).toBe("higher");
  });

  it("gives every activity its own node id, also in the next workflow", () => {
    const ids = [author("hello-world", null), author("hello-world", null)].flatMap(({ rootActivity, payload }) => [rootActivity.nodeId, ...payload.activities.map(activity => activity.nodeId)]);
    expect(new Set(ids).size).toBe(ids.length);
  });
});
