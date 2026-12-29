import { expect, type Page, type TestInfo } from "@playwright/test";
import { blocksMenu } from "./blockCommands";
import { studioBackendLink } from "./studioBackendLink";
import { closeSidePanels } from "../workflowEditor";

type Capture = (page: Page, info: TestInfo, name: string) => Promise<void>;

/** The BPMN block commands explain why they are disabled, in a workflow and in a reusable activity, and change nothing. */
export async function unavailableBpmnBlocksJourney(page: Page, info: TestInfo, capture: Capture) {
  const backend = process.env.ELSA_WORKBENCH_URL!;
  async function api<T>(path: string, method = "GET", data?: unknown): Promise<T> {
    const response = await page.request.fetch(`${backend}${path}`, { method, data });
    expect(response.ok(), `${method} ${path}: ${response.status()} ${await response.text()}`).toBe(true);
    return response.status() === 204 ? undefined as T : await response.json() as T;
  }
  await api("/_elsa/identity/login", "POST", { username: "admin", password: "Password123!" });
  async function version(key: string) {
    const result = await api<{ items: { definition: { activityTypeKey: string; headVersionId: string } }[] }>(`/design/activities/definitions?search=${encodeURIComponent(key)}`);
    const match = result.items.find(item => item.definition.activityTypeKey === key);
    expect(match, `Registered ${key}`).toBeTruthy();
    return match!.definition.headVersionId;
  }
  const [processVersion, lineVersion] = await Promise.all([version("Elsa.BpmnProcess"), version("Elsa.WriteLine")]);
  const bpmnProcess = {
    nodeId: "root", activityVersionId: processVersion, inputs: [], outputs: [],
    structure: { kind: "elsa.bpmn.structure", schemaVersion: "1.0.0", payload: {
      activities: [{ nodeId: "one", activityVersionId: lineVersion, inputs: [{ referenceKey: "text", value: { expressionType: "Literal", value: "one" } }], outputs: [] }],
      elements: [{ elementId: "start", elementType: "startEvent" }, { elementId: "element-one", elementType: "task", childNodeId: "one" }, { elementId: "end", elementType: "endEvent" }],
      sequenceFlows: [{ flowId: "flow-0", sourceRef: "start", targetRef: "element-one" }, { flowId: "flow-1", sourceRef: "element-one", targetRef: "end" }]
    } }
  };
  const name = `Unavailable BPMN blocks ${info.project.name}`;
  const workflow = await api<{ definition: { id: string }; draft: { id: string } }>("/design/workflows/definitions", "POST", {
    name, initialState: { rootActivity: bpmnProcess, variables: [], inputs: [], outputs: [] }, layout: [], activityPresentation: []
  });

  async function expectUnavailable(route: string, draft: string, screenshot: string) {
    // The editor asks the server to check the draft, which stores the findings beside the unchanged content.
    const content = async () => ({ ...await api<Record<string, unknown>>(draft), validation: undefined, updatedAt: undefined });
    const before = await content();
    await page.goto(studioBackendLink(page, route));
    const task = page.locator('.react-flow__node[data-id="element-one"]');
    await expect(task).toBeVisible();
    await collapsePanels();
    await task.click();
    await collapsePanels();
    const trigger = blocksMenu(page);
    await trigger.focus();
    await trigger.press("Enter");
    const menu = page.getByRole("menu", { name: "Block commands", exact: true });
    const reason = "This host offers no available BPMN process version.";
    for (const label of ["Create BPMN subprocess", "Extract block…"]) {
      const command = menu.getByRole("menuitem", { name: label, exact: true });
      await expect(command).toBeDisabled();
      await expect(command).toHaveAccessibleDescription(reason);
    }
    await expect(page.getByText(reason, { exact: true })).toBeVisible();
    await capture(page, info, screenshot);
    await page.keyboard.press("Escape");
    await expect(menu).toBeHidden();
    await expect(trigger).toBeFocused();
    expect(await content()).toEqual(before);
  }
  async function collapsePanels() {
    if (page.viewportSize()!.width > 600) return;
    await closeSidePanels(page);
  }

  try {
    await expectUnavailable(`/workflows/definitions?definition=${workflow.definition.id}`, `/design/workflows/drafts/${workflow.draft.id}`, "workflow-bpmn-unavailable");
    // Activity definitions have no delete operation; this draft goes with the owned host.
    const activity = await api<{ definition: { definitionId: string }; draft: { draftId: string } }>("/design/activities/definitions", "POST", {
      category: "Qualification", displayName: name,
      contract: { contractSchemaVersion: "1", inputs: [], outputs: [], outcomes: [{ referenceKey: "done", name: "Done", isEmitted: true }] },
      provider: { providerKey: "elsa.activity-graph", schemaVersion: "2", payload: {
        rootActivity: bpmnProcess, variables: [], outputMappings: [], outcomeMappings: [{ sourceOutcomeReferenceKey: "done", boundaryOutcomeReferenceKey: "done" }]
      } },
      layout: [], activityPresentation: []
    });
    await expectUnavailable(`/workflows/activity-definitions?definition=${activity.definition.definitionId}&section=editor&draft=${activity.draft.draftId}`,
      `/design/activities/drafts/${activity.draft.draftId}`, "activity-bpmn-unavailable");
  } finally {
    await api(`/design/workflows/definitions/${workflow.definition.id}`, "DELETE");
  }
}
