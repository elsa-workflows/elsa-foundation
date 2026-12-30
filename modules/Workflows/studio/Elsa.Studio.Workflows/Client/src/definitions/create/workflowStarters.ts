import type { ActivityCatalogItem, ActivityNode } from "../../workflow-model/workflowTypes";
import { compareSemVer, parseSemVer } from "../../shared/semver";
import { createActivityNode, sequenceStructureKind } from "../../workflow-model/workflowAdapter";
import { flowchartStructureKind } from "../../workflow-model/flowchartStartNode";
import { createNodeId, getCompositionKind, getCreateRootActivity } from "../../editor/editorHelpers";
import type { CreateWorkflowKind } from "../../editor/editorTypes";

interface StarterStep {
  activityType: string;
  activityName: string;
  inputs: Record<string, { expressionType: string; value: unknown }>;
}

/** A built-in example to start a workflow from. Its steps run one after another, so it fits a flowchart and a sequence. */
export interface WorkflowStarter {
  /** Stored when an administrator hides the starter, so it never changes. */
  id: string;
  name: string;
  description: string;
  hint: string;
  steps: readonly StarterStep[];
}

const literal = (value: unknown) => ({ expressionType: "Literal", value });
const writeLine = (text: string): StarterStep => ({ activityType: "Elsa.WriteLine", activityName: "Write Line", inputs: { text: literal(text) } });

export const workflowStarters: readonly WorkflowStarter[] = [
  {
    id: "hello-world",
    name: "Hello world",
    description: "Writes two lines of text to the console.",
    hint: "Writes two lines to the server's console. Use Test run to try it, without publishing.",
    steps: [writeLine("Hello World!"), writeLine("Your first workflow just ran.")]
  },
  {
    id: "http",
    name: "HTTP request and response",
    description: "An HTTP endpoint followed by an HTTP response.",
    hint: "POST /hello returns 200 with JSON. Publish it, then use Send HTTP test request to try it.",
    steps: [
      {
        activityType: "Elsa.HttpEndpoint",
        activityName: "HTTP Endpoint",
        inputs: {
          Path: literal("/hello"),
          SupportedMethods: { expressionType: "Object", value: '["POST"]' },
          CanStartWorkflow: literal(true)
        }
      },
      {
        activityType: "Elsa.WriteHttpResponse",
        activityName: "Write HTTP Response",
        inputs: {
          Body: literal('{"message":"Hello from Elsa"}'),
          ContentType: literal("application/json"),
          StatusCode: literal(200)
        }
      }
    ]
  }
];

/** The containers that can hold a starter's steps. */
export const starterRootKinds: readonly CreateWorkflowKind[] = ["flowchart", "sequence"];

export function getStarterRoot(selectedVersionId: string | null, catalog: ActivityCatalogItem[]) {
  const root = getCreateRootActivity(selectedVersionId, catalog);
  return starterRootKinds.some(kind => kind === getCompositionKind(root)) ? root : undefined;
}

/** Why a starter can't be used on this server, or undefined when all its activities are available. */
export function getStarterAvailabilityReason(starter: WorkflowStarter, catalog: ActivityCatalogItem[]) {
  const missing = new Map(starter.steps.filter(step => !findLatestActivity(step.activityType, catalog)).map(step => [step.activityType, step.activityName]));
  if (missing.size === 0) return undefined;

  const reasons = [...missing].map(([type, name]) => {
    const matches = catalog.filter(activity => activity.activityTypeKey === type);
    const suppliedReason = matches.find(activity => activity.availabilityReason?.trim())?.availabilityReason?.trim();
    if (suppliedReason) return `${name}: ${suppliedReason}`;
    return matches.length > 0 ? `${name} is listed but unavailable in the activity catalog.` : `${name} is not present in the activity catalog.`;
  });
  return `${starter.name} is unavailable. ${reasons.join(" ")}`;
}

export function createStarterState(starter: WorkflowStarter, rootActivityVersionId: string | null, catalog: ActivityCatalogItem[]) {
  const root = getStarterRoot(rootActivityVersionId, catalog);
  if (!root) throw new Error(`The ${starter.name} starter needs a flowchart or a sequence on this server.`);
  const activities = starter.steps.map(step => createStep(step, catalog));
  return {
    variables: [],
    inputs: [],
    outputs: [],
    rootActivity: {
      ...createActivityNode(root, createNodeId(root)),
      structure: getCompositionKind(root) === "sequence"
        ? { kind: sequenceStructureKind, schemaVersion: "1.0.0", payload: { activities } }
        : { kind: flowchartStructureKind, schemaVersion: "1.0.0", payload: createFlowchart(activities) }
    }
  };
}

function createStep(step: StarterStep, catalog: ActivityCatalogItem[]): ActivityNode {
  const activity = findLatestActivity(step.activityType, catalog);
  if (!activity) throw new Error(`${step.activityName} is not available on this server.`);
  return {
    ...createActivityNode(activity, createNodeId(activity)),
    inputs: Object.entries(step.inputs).map(([referenceKey, value]) => ({ referenceKey, value })),
    outputs: []
  };
}

function createFlowchart(activities: ActivityNode[]) {
  return {
    activities,
    connections: activities.slice(1).map((target, index) => ({
      id: `${activities[index].nodeId}-${target.nodeId}`,
      source: { nodeId: activities[index].nodeId, port: "Done" },
      target: { nodeId: target.nodeId }
    })),
    startNodeId: activities[0].nodeId,
    nodeMetadata: {},
    connectionMetadata: {}
  };
}

function findLatestActivity(type: string, catalog: ActivityCatalogItem[]) {
  const matching = catalog.filter(activity => activity.activityTypeKey === type && activity.available !== false);
  const versioned = matching.flatMap(activity => {
    const version = parseSemVer(activity.version);
    return version ? [{ activity, version }] : [];
  });
  if (!versioned.length) return matching[0];
  return versioned.reduce((latest, candidate) => compareSemVer(candidate.version, latest.version) > 0 ? candidate : latest).activity;
}
