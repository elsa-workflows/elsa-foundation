import { expect, type Page, type TestInfo } from "@playwright/test";
import { executeWorkflow } from "./executeWorkflow.mjs";
import { runStatus } from "./runStatus";

type Capture = (page: Page, info: TestInfo, name: string) => Promise<void>;
type Node = Record<string, unknown> & { nodeId: string };
type Execution = { activityExecutionId: string; authoredActivityId: string; status?: string };
// Teardown runs in the spec's afterEach with its own budget; each request is bounded so a stuck call cannot hold it up.
const cleanupRequestTimeout = 15_000;

/**
 * The variable lifecycle in Studio (#4735, spec 1221 "On an engine host") on the real composed host, with no fixture
 * responses. A step reads `count` and waits on an event while another branch writes `count`; the event's payload then
 * writes `count` on that stale read: a lost-update warning (Default) and a refusal (Fault). The journey inspects both in
 * the run view, with the value `count` ends up with. The lost-update mode is not authored in the designer: the Fault run
 * sets it on the node through the design API, as an engineer would.
 * The engine keeps no write history and no overwritten value, so the write history, the commit journal, the comparison
 * of runs and the run's lost-update count are not shown here until #6826 brings them. Recording a run's variable changes
 * (#7225) is a separate choice that these workflows do not make.
 */
export async function variableLifecycleJourney(page: Page, info: TestInfo, capture: Capture, registerCleanup: (cleanup: () => Promise<void>) => void) {
  const base = process.env.ELSA_WORKBENCH_URL!;
  expect(base, "Owned Workbench URL").toBeTruthy();
  async function api<T>(path: string, method = "GET", data?: unknown, timeout?: number): Promise<T> {
    const response = await page.request.fetch(`${base}${path}`, { method, data, timeout });
    const text = await response.text();
    expect(response.ok(), `${method} ${path}: ${response.status()} ${text}`).toBe(true);
    return text ? JSON.parse(text) as T : undefined as T;
  }
  await api("/_elsa/identity/login", "POST", { username: "admin", password: "Password123!" });
  async function version(key: string) {
    const result = await api<{ items: { definition: { activityTypeKey: string; headVersionId: string } }[] }>(`/design/activities/definitions?search=${encodeURIComponent(key)}`);
    const entry = result.items.find(item => item.definition.activityTypeKey === key);
    expect(entry, key).toBeTruthy(); return entry!.definition.headVersionId;
  }
  const [flowchart, writeLine, event, publishEvent, sequence] = await Promise.all([
    version("Elsa.Flowchart"),
    version("Elsa.WriteLine"),
    version("Elsa.Event"),
    version("Elsa.PublishEvent"),
    version("Elsa.Sequence")
  ]);

  const definitions: string[] = [];
  // Registered before the first interaction: the spec's afterEach runs it even when this journey times out.
  registerCleanup(async () => {
    // Each deletion runs even when another fails; the failures are reported together.
    const failures: unknown[] = [];
    for (const id of definitions) {
      try { await api(`/design/workflows/definitions/${id}`, "DELETE", undefined, cleanupRequestTimeout); }
      catch (error) { failures.push(error); }
    }
    if (failures.length) throw new AggregateError(failures, "Could not delete every seeded variable-lifecycle definition");
  });

  const literal = (referenceKey: string, value: unknown) => ({ referenceKey, value: { expressionType: "Literal", value } });
  const connection = (from: string, to: string) => ({ id: `${from}-${to}`, source: { nodeId: from, port: "Done" }, target: { nodeId: to } });
  const stamp = `${info.project.name}-${crypto.randomUUID().slice(0, 8)}`;

  async function start(versionId: string) {
    const published = await api<{ artifactId: string; sourceReferenceId: string }>(`/publishing/workflows/${versionId}/publish`, "POST", {});
    const run = await executeWorkflow<{ workflowExecutionId: string }>(
      (path, data) => page.request.fetch(`${base}${path}`, { method: "POST", data }),
      `/runtime/workflows/executables/${published.artifactId}/execute`,
      { sourceReferenceId: published.sourceReferenceId });
    return run.workflowExecutionId;
  }
  const settles = (runId: string, status: string) =>
    expect.poll(() => runStatus(path => page.request.fetch(`${base}${path}`), runId), { timeout: 30_000 }).toBe(status);

  /** Delivers an event the way a workflow author does: a second workflow publishes it. */
  async function publish(eventName: string, payload: unknown) {
    const publisher = await api<{ definition: { id: string }; version: { id: string } }>("/design/workflows/definitions/submit", "POST", {
      name: `Publish ${eventName}`,
      state: { variables: [], inputs: [], outputs: [], rootActivity: {
        nodeId: "root", activityVersionId: sequence, inputs: [], outputs: [],
        structure: { kind: "elsa.sequence.structure", schemaVersion: "1.0.0", payload: { variables: [], activities: [
          { nodeId: "publish", activityVersionId: publishEvent, inputs: [literal("EventName", eventName), literal("Payload", payload)], outputs: [] }
        ] } }
      } }
    });
    definitions.push(publisher.definition.id);
    await settles(await start(publisher.version.id), "Completed");
  }

  async function seed(mode: "Default" | "Fault") {
    const eventName = `variable-lifecycle-${mode}-${stamp}`;
    const wait: Node = {
      nodeId: "wait-for-total", activityVersionId: event,
      inputs: [
        // Reads count, so the step holds count at version 0 for as long as it waits; the name itself stays the same.
        { referenceKey: "EventName", value: { expressionType: "JavaScript", value: `'${eventName}' + (getVariable('count') > 1000 ? '-over' : '')` } },
        literal("CanStartWorkflow", false)
      ],
      outputs: [{ referenceKey: "Payload", value: { expressionType: "Variable", value: { referenceKey: "count", declaringScopeId: "workflow" } } }],
      ...(mode === "Fault" ? { lostUpdateMode: 1 } : {})
    };
    const submitted = await api<{ definition: { id: string }; version: { id: string }; draftId: string }>("/design/workflows/definitions/submit", "POST", {
      name: `Variable lifecycle ${mode} ${stamp}`,
      state: {
        variables: [{ referenceKey: "count", name: "count", type: { alias: "Object", collectionKind: "Single" }, default: { expressionType: "Literal", value: 0 } }],
        inputs: [], outputs: [],
        rootActivity: {
          nodeId: "flow", activityVersionId: flowchart, inputs: [], outputs: [],
          structure: {
            kind: "elsa.flowchart.structure", schemaVersion: "1.0.0",
            payload: {
              activities: [
                { nodeId: "start", activityVersionId: writeLine, inputs: [literal("text", "start")], outputs: [] },
                wait,
                { nodeId: "pad", activityVersionId: writeLine, inputs: [literal("text", "other branch")], outputs: [] },
                {
                  nodeId: "set-count", activityVersionId: "elsa.intrinsic.set@1",
                  intrinsic: { kind: "Set", valueType: { alias: "Elsa.Any", collectionKind: "Single" }, variable: { referenceKey: "count", declaringScopeId: "workflow" } },
                  // Reads count at version 0 and writes 7 on it before anyone else has written.
                  inputs: [{ referenceKey: "value", value: { expressionType: "JavaScript", value: "getVariable('count') + 7" } }], outputs: []
                }
              ],
              connections: [connection("start", "wait-for-total"), connection("start", "pad"), connection("pad", "set-count")],
              startNodeId: "start", nodeMetadata: {}, connectionMetadata: {}
            }
          }
        }
      }
    });
    definitions.push(submitted.definition.id);
    const runId = await start(submitted.version.id);
    const instance = `/runtime/workflows/instances/${runId}`;
    // The executions read 404 until the run's first turn commits, and expect.poll stops at a callback that throws.
    const executions = async () => {
      const response = await page.request.fetch(`${base}${instance}/activity-executions`);
      if (response.status() === 404) return [];
      expect(response.ok(), `GET ${instance}/activity-executions: ${response.status()} ${await response.text()}`).toBe(true);
      return (await response.json() as { items: { execution: Execution; status?: string }[] })
        .items.map(item => ({ ...item.execution, status: item.status ?? item.execution.status }));
    };
    // The step waits for its event and the other branch has committed count = 7.
    let step = "";
    let otherStep = "";
    await expect.poll(async () => {
      const all = await executions();
      const waiting = all.find(item => item.authoredActivityId === "wait-for-total");
      step = waiting?.activityExecutionId ?? "";
      otherStep = all.find(item => item.authoredActivityId === "set-count")?.activityExecutionId ?? "";
      return { waiting: waiting?.status, written: all.find(item => item.authoredActivityId === "set-count")?.status };
    }, { timeout: 30_000, message: "The step waits and the other branch writes count" }).toEqual({ waiting: "Running", written: "Completed" });
    await publish(eventName, 42);
    await settles(runId, mode === "Fault" ? "Faulted" : "Completed");
    return { runId, step, otherStep };
  }

  const inspector = () => page.getByRole("complementary", { name: "Run details panel", exact: true });
  async function openActivity(runId: string, step: string) {
    await page.goto(`/workflows/instances/${runId}?selected=${encodeURIComponent(step)}`);
    const tab = inspector().getByRole("tab", { name: "Activity", exact: true });
    await tab.click();
    await expect(tab).toHaveAttribute("aria-selected", "true");
  }
  /** The run's current value of `count`, on the panel's Variables tab. */
  async function expectCount(value: string, name: string) {
    const tab = inspector().getByRole("tab", { name: "Variables", exact: true });
    await tab.click();
    await expect(tab).toHaveAttribute("aria-selected", "true");
    const count = inspector().getByRole("region", { name: "Current variable values", exact: true }).getByRole("listitem").filter({ hasText: "count" });
    await expect(count).toHaveText(new RegExp(`^count[^\\d-]*${value}(?![\\d.])`));
    await count.scrollIntoViewIfNeeded();
    await capture(page, info, name);
  }

  // By default the last write wins, and the step's warning names both writers and both versions.
  const warning = await seed("Default");
  await openActivity(warning.runId, warning.step);
  const warnings = inspector().getByTestId("execution-warnings");
  await expect(warnings.getByRole("listitem")).toHaveCount(1, { timeout: 30_000 });
  await expect(warnings).toContainText("Warning · variable.lost-update");
  await expect(warnings).toContainText("'count' was written on version 0, which another step ('set-count') replaced with version 1 before this write. This write applied over it (the last write wins).");
  await expect(inspector().getByRole("region", { name: "Activity incidents", exact: true })).toHaveCount(0);
  const facts = warnings.locator("dl");
  await expect(facts).toContainText("BaseVersion0");
  await expect(facts).toContainText("CurrentVersion1");
  await expect(facts).toContainText("OverwrittenWriterset-count");
  await expect(facts).toContainText("VariablecountWriterwait-for-total");
  await warnings.scrollIntoViewIfNeeded();
  await capture(page, info, "lost-update-warning");
  await expectCount("42", "warning-current-value");

  // The other branch wrote on a current read, so its step has no warning.
  await openActivity(warning.runId, warning.otherStep);
  await expect(inspector().locator(".wf-activity-overview")).toContainText("Set", { timeout: 30_000 });
  // The recorded facts leave their loading state together with the warnings.
  await expect(inspector().locator("dl[aria-busy]")).toHaveAttribute("aria-busy", "false", { timeout: 30_000 });
  await expect(inspector()).not.toContainText("Couldn't load this activity's details.");
  await expect(inspector().getByTestId("execution-warnings")).toHaveCount(0);

  // A Fault refusal says what was refused and why, and the other branch's value stays.
  const refusal = await seed("Fault");
  await openActivity(refusal.runId, refusal.step);
  const incidents = inspector().getByRole("region", { name: "Activity incidents", exact: true });
  await expect(incidents).toContainText("variable.lost-update", { timeout: 30_000 });
  await expect(incidents).toContainText("'count' was read on version 0, which another step ('set-count') replaced with version 1 before this step wrote it.");
  await expect(incidents).toContainText("so it faulted and none of its writes applied");
  await expect(inspector().getByTestId("execution-warnings")).toHaveCount(0);
  await incidents.scrollIntoViewIfNeeded();
  await capture(page, info, "fault-refusal");
  await expectCount("7", "refusal-current-value");
}
