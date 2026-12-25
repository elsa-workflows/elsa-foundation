import { expect, type Locator, type Page, type TestInfo } from "@playwright/test";
import { attachActivityDataJson } from "./activityDataJourneySupport";
import { executeWorkflow } from "./executeWorkflow.mjs";
import { runStatus } from "./runStatus";
import { studioBackendLink } from "./studioBackendLink";

type Capture = (page: Page, info: TestInfo, name: string) => Promise<void>;
type Execution = { activityExecutionId: string; authoredActivityId: string; executableNodeId: string; status: string };
type Observed = { workflowExecutionId: string; status: string; sourceReferenceId?: string | null; sourceKind?: string | null; runKind?: string | null;
  executableNodeId?: string; apiMessage?: string; uiMessage?: string; runIncidents?: RunIncident[] };
type RunIncident = { incidentId: string; activityExecutionId: string | null; executableNodeId: string | null; message: string; isBlocking: boolean };

/**
 * A step that fails while its inputs are read is named as its author named it, beside its node id, where the run is
 * read (#6959): on a published run and on a Test Run of the draft. The run's Issues list the incident the step and its
 * container report (#6963). Real composed host; no intercepted response.
 */
export async function runErrorStepNamesJourney(page: Page, info: TestInfo, capture: Capture, registerCleanup: (cleanup: () => Promise<void>) => void) {
  const base = process.env.ELSA_WORKBENCH_URL!;
  const stepName = "Announce the customer", nodeId = "announce";
  async function api<T>(path: string, method = "GET", data?: unknown): Promise<T> {
    const response = await page.request.fetch(`${base}${path}`, { method, data, timeout: 30_000 });
    const text = await response.text();
    expect(response.ok(), `${method} ${path}: ${response.status()} ${text}`).toBe(true);
    return text ? JSON.parse(text) as T : undefined as T;
  }
  const definitions: string[] = [];
  const proof: { sourceSha?: string; project: string; published?: Observed; testRun?: Observed } = { sourceSha: process.env.UX_SOURCE_SHA, project: info.project.name };
  // Registered before setup: a failed proof still attaches what the server answered and deletes the owned definition.
  registerCleanup(async () => {
    await attachActivityDataJson(info, "run-error-step-names.json", proof);
    for (const id of definitions) await api(`/design/workflows/definitions/${id}`, "DELETE");
  });
  await api("/_elsa/identity/login", "POST", { username: "admin", password: "Password123!" });
  async function version(type: string) {
    const result = await api<{ items: { definition: { activityTypeKey: string; headVersionId: string } }[] }>(`/design/activities/definitions?search=${encodeURIComponent(type)}`);
    const found = result.items.find(item => item.definition.activityTypeKey === type);
    expect(found, type).toBeTruthy();
    return found!.definition.headVersionId;
  }
  const [sequence, publishEvent] = await Promise.all([version("Elsa.Sequence"), version("Elsa.PublishEvent")]);
  // The step requires order.customer.name; every run below sends an order whose customer has no name.
  const state = {
    inputs: [{ referenceKey: "order", name: "order", displayName: "Order", category: null, type: { alias: "Object", collectionKind: "Single" },
      storageDriverType: null, isNullable: false, isRequired: false }],
    outputs: [], variables: [],
    rootActivity: { nodeId: "root", activityVersionId: sequence, inputs: [], outputs: [],
      structure: { kind: "elsa.sequence.structure", schemaVersion: "1.0.0", payload: { variables: [], activities: [
        { nodeId, activityVersionId: publishEvent, outputs: [],
          inputs: [{ referenceKey: "EventName", value: { expressionType: "WorkflowRequestMember", value: { memberKey: "order", memberPath: ["customer", "name"] } } }] }
      ] } } }
  };
  const order = { customer: { id: "cust-7" } };
  const created = await api<{ definition: { id: string }; draft: { id: string } }>("/design/workflows/definitions", "POST", {
    name: `Run error step names ${info.project.name} ${Date.now()}`, initialState: state, layout: [],
    activityPresentation: [{ nodeId, displayName: stepName }]
  });
  definitions.push(created.definition.id);

  // The form a refusal at publication uses: 'Name' (id). The kernel's stored message has the id alone.
  const escaped = (text: string) => text.replace(/[.*+?^${}()|[\]\\]/g, "\\$&");
  const named = (message: string | undefined, executableNodeId: string) => {
    expect(message, "The incident message names the step as authored, beside its node id").toMatch(
      new RegExp(`^Node '${escaped(stepName)}' \\(${escaped(executableNodeId)}\\), input 'EventName': VF-SEL-001: `));
    expect(message).toContain("'customer.name'");
  };
  async function readFailedStep(workflowExecutionId: string, observed: Observed) {
    const path = `/runtime/workflows/instances/${encodeURIComponent(workflowExecutionId)}`;
    await expect.poll(async () => observed.status = await runStatus(route => page.request.fetch(base + route), workflowExecutionId), { timeout: 60_000 }).toBe("Faulted");
    const run = await api<{ instance: { sourceReferenceId?: string | null; sourceKind?: string | null; runKind?: string | null }; incidents: RunIncident[] }>(path);
    Object.assign(observed, { sourceReferenceId: run.instance.sourceReferenceId, sourceKind: run.instance.sourceKind, runKind: run.instance.runKind, runIncidents: run.incidents });
    const executions = await api<{ items: { execution: Execution }[] }>(`${path}/activity-executions`);
    const step = executions.items.find(item => item.execution.authoredActivityId === nodeId)?.execution;
    expect(step, `The run recorded an execution of ${nodeId}`).toBeTruthy();
    observed.executableNodeId = step!.executableNodeId;
    // The run lists what its steps report, the step that failed first and then the container that failed with it.
    for (const [index, item] of [nodeId, "root"].entries()) {
      const execution = executions.items.find(candidate => candidate.execution.authoredActivityId === item)!.execution;
      const detail = await api<{ incidents: { incidentId: string; message: string }[] }>(`${path}/activity-executions/${encodeURIComponent(execution.activityExecutionId)}`);
      expect(detail.incidents, `${item} reports one incident`).toHaveLength(1);
      if (item === nodeId) observed.apiMessage = detail.incidents[0]!.message;
      expect(run.incidents[index], `The run lists the incident ${item} reports`).toMatchObject({ incidentId: detail.incidents[0]!.incidentId,
        activityExecutionId: execution.activityExecutionId, executableNodeId: execution.executableNodeId, message: detail.incidents[0]!.message, isBlocking: true });
    }
    expect(run.incidents).toHaveLength(2);
    named(observed.apiMessage, step!.executableNodeId);
    return step!;
  }
  // The whole message is on screen: wrapped within its own width, with nothing cut off and nothing over it.
  async function shownInFull(scope: Locator, observed: Observed) {
    const incident = scope.getByRole("region", { name: "Activity incidents", exact: true }).getByRole("listitem").locator("p");
    await expect(incident).toHaveCount(1);
    await expect(incident).toHaveText(observed.apiMessage!);
    observed.uiMessage = await incident.innerText();
    named(observed.uiMessage, observed.executableNodeId!);
    await incident.scrollIntoViewIfNeeded();
    await expect(incident).toBeInViewport({ ratio: 1 });
    expect(await incident.evaluate(element => element.scrollWidth <= element.clientWidth + 1), "The incident message wraps without being cut off").toBe(true);
    await expect.poll(() => incident.evaluate(element => {
      const range = document.createRange(); range.selectNodeContents(element);
      return [...range.getClientRects()].filter(line => line.width > 0).every(line => {
        const top = document.elementFromPoint(line.left + line.width / 2, line.top + line.height / 2);
        return top !== null && element.contains(top);
      });
    }), { message: "Nothing covers a line of the incident message" }).toBe(true);
  }
  const phone = page.viewportSize()!.width < 600;
  const step = (scope: Page | Locator) => scope.locator(`.wf-sequence-step[data-id="${nodeId}"], .react-flow__node[data-id="${nodeId}"]`).first();

  // Published run.
  const promoted = await api<{ id: string }>(`/design/workflows/drafts/${created.draft.id}/promote`, "POST", { operationKey: crypto.randomUUID() });
  const publication = await api<{ artifactId: string; sourceReferenceId: string }>(`/publishing/workflows/${promoted.id}/publish`, "POST", {});
  const started = await executeWorkflow<{ workflowExecutionId: string }>((path, data) => page.request.fetch(base + path, { method: "POST", data }),
    `/runtime/workflows/executables/${publication.artifactId}/execute`, { inputs: { order }, sourceReferenceId: publication.sourceReferenceId });
  proof.published = { workflowExecutionId: started.workflowExecutionId, status: "" };
  await readFailedStep(started.workflowExecutionId, proof.published);
  expect(proof.published.sourceReferenceId).toBe(publication.sourceReferenceId);
  await page.goto(studioBackendLink(page, `/workflows/instances/${encodeURIComponent(started.workflowExecutionId)}`));
  // Phones open in Timeline; the failed step is selected on the Diagram.
  if (phone) {
    const diagram = page.getByRole("tablist", { name: "Run workspace views", exact: true }).getByRole("tab", { name: "Diagram", exact: true });
    await diagram.click();
    await expect(diagram).toHaveAttribute("aria-selected", "true");
  }
  const runCanvas = page.getByRole("region", { name: "Workflow run canvas", exact: true });
  await expect(step(runCanvas)).toContainText(stepName);
  await step(runCanvas).press("Enter");
  const runInspector = page.getByRole("complementary", { name: "Run details panel", exact: true });
  const activityTab = runInspector.getByRole("tab", { name: "Activity", exact: true });
  await activityTab.click();
  await expect(activityTab).toHaveAttribute("aria-selected", "true");
  await shownInFull(runInspector, proof.published);
  await capture(page, info, "published-run-incident");

  // The run's Issues list both incidents, and open one.
  const issuesTab = runInspector.getByRole("tab", { name: "Issues (2)", exact: true });
  await issuesTab.click();
  await expect(issuesTab).toHaveAttribute("aria-selected", "true");
  await expect(runInspector.getByText("No incidents recorded.", { exact: true })).toHaveCount(0);
  const issues = runInspector.locator(".wf-instance-incident");
  await expect(issues).toHaveCount(2);
  await expect(issues.first().locator("strong")).toHaveText(stepName);
  for (const [index, incident] of proof.published.runIncidents!.entries())
    await expect(issues.nth(index)).toHaveAttribute("data-incident-id", incident.incidentId);
  await expect(issues.first().locator(".wf-instance-incident-cause")).toHaveText(proof.published.apiMessage!);
  await issues.first().scrollIntoViewIfNeeded();
  await capture(page, info, "published-run-issues");
  await issues.first().getByRole("button", { name: "Open incident details", exact: true }).click();
  const incidentDialog = page.getByRole("dialog", { name: "Incident details", exact: true });
  await expect(incidentDialog.locator(".wf-incident-message")).toHaveText(proof.published.apiMessage!);
  await expect(incidentDialog.locator(".wf-incident-next-step-copy")).toContainText("This run has ended (Faulted).");
  await expect(incidentDialog.getByRole("button", { name: /^Copy incident / })).toBeInViewport({ ratio: 1 });
  await capture(page, info, "published-run-incident-details");
  await incidentDialog.getByRole("button", { name: "Close incident details", exact: true }).click();
  await expect(incidentDialog).toHaveCount(0);

  // Test Run of the draft, started from the editor with the same order.
  await page.goto(studioBackendLink(page, `/workflows/definitions?definition=${encodeURIComponent(created.definition.id)}`));
  await expect(step(page)).toContainText(stepName);
  await page.getByRole("button", { name: "Test Run", exact: true }).click();
  const orderInput = page.getByRole("textbox", { name: "Order", exact: true });
  await orderInput.fill(JSON.stringify(order));
  const start = page.getByRole("button", { name: "Start Test Run", exact: true });
  await expect(start).toBeEnabled();
  await start.scrollIntoViewIfNeeded();
  await capture(page, info, "test-run-inputs");
  const response = page.waitForResponse(candidate => candidate.request().method() === "POST" && new URL(candidate.url()).pathname.endsWith("/publishing/workflows/drafts/test-runs"));
  await start.click();
  const accepted = await response;
  expect(accepted.ok(), await accepted.text()).toBe(true);
  expect(accepted.request().postDataJSON()).toMatchObject({ inputs: { order },
    activityPresentation: expect.arrayContaining([expect.objectContaining({ nodeId, displayName: stepName })]) });
  let testRun = await accepted.json() as { testRunId: string; workflowExecutionId?: string | null };
  await expect.poll(async () => {
    testRun = await api<typeof testRun>(`/publishing/workflow-test-runs/${testRun.testRunId}`);
    return Boolean(testRun.workflowExecutionId);
  }, { timeout: 30_000 }).toBe(true);
  proof.testRun = { workflowExecutionId: testRun.workflowExecutionId!, status: "" };
  await readFailedStep(testRun.workflowExecutionId!, proof.testRun);
  expect(proof.testRun.sourceReferenceId, "A Test Run reads its names from its own source reference").not.toBe(publication.sourceReferenceId);
  await expect(page.getByRole("region", { name: "Test run summary", exact: true })).toContainText("Workflow execution needs attention.", { timeout: 30_000 });
  // The run is shown on the editor's canvas; the failed step's run data opens in the Inspector.
  const runData = page.getByRole("tab", { name: "Run data", exact: true });
  await expect(async () => {
    if (phone) {
      // At phone width an open panel is a sheet over the canvas; leave it before reaching for the step.
      const back = page.getByRole("button", { name: "Back to canvas", exact: true });
      if (await back.isVisible()) await back.click();
      for (const name of ["Collapse inspector panel", "Collapse activities panel"]) {
        const collapse = page.getByRole("button", { name, exact: true });
        if (await collapse.isVisible()) await collapse.click({ timeout: 5_000 }).catch(async error => { if (await collapse.isVisible()) throw error; });
      }
    }
    await step(page).press("Enter");
    const expand = page.getByRole("button", { name: "Expand inspector panel", exact: true });
    if (await expand.isVisible()) await expand.click();
    await page.getByRole("tab", { name: "Inspector", exact: true }).click({ timeout: 5_000 });
    await expect(runData).toBeVisible({ timeout: 5_000 });
  }).toPass({ timeout: 30_000 });
  if (await runData.getAttribute("aria-selected") !== "true") await runData.click();
  // On a phone the start notice lies over the Inspector until it leaves.
  const notice = page.locator(".studio-toast").filter({ hasText: "Test run started" });
  if (await notice.isVisible()) await notice.getByRole("button", { name: "Dismiss notification", exact: true }).click({ timeout: 5_000 })
    .catch(async error => { if (await notice.isVisible()) throw error; });
  await expect(notice).toBeHidden();
  await shownInFull(page.locator(".wf-attached-run-inspection:visible"), proof.testRun);
  await capture(page, info, "test-run-incident");
}
