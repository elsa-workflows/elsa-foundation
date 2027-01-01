import { expect, type Page, type TestInfo } from "@playwright/test";
import { dashboardBackend } from "./dashboardJourneySupport";
import { studioBackendLink } from "./studioBackendLink";
import { closeSidePanels, editorViews, issueList, openIssues, reviewPublication, saveWorkflow } from "../workflowEditor";

type Node = { nodeId: string; activityVersionId: string; inputs: unknown[]; outputs: unknown[];
  structure?: { kind: string; schemaVersion: string; payload: Record<string, unknown> } };
type Capture = (page: Page, info: TestInfo, name: string) => Promise<void>;

/** Owned composed host: advisory catalog guidance, actual Placement refusal, correction and publication. */
export async function startTriggerPlacementJourney(page: Page, info: TestInfo, capture: Capture) {
  const { api } = await dashboardBackend(page.request);
  const catalog = await api<{ activities: { activityTypeKey: string; activityVersionId: string; executionType: string; inputs: { referenceKey: string }[] }[] }>("/design/activities/catalog");
  const descriptor = (type: string) => {
    const item = catalog.activities.find(candidate => candidate.activityTypeKey === type);
    expect(item, `Composed catalog must contain ${type}`).toBeTruthy();
    return item!;
  };
  const timer = descriptor("Elsa.Timer");
  const cron = descriptor("Elsa.Cron");
  expect(timer.executionType).toBe("Trigger");
  expect(cron.executionType).toBe("Trigger");
  expect(timer.inputs.some(input => input.referenceKey.toLowerCase() === "canstartworkflow")).toBe(false);
  const sequence = descriptor("Elsa.Sequence");
  const flow = descriptor("Elsa.Flowchart");
  const line = descriptor("Elsa.WriteLine");
  const event = descriptor("Elsa.Event");
  const literal = (referenceKey: string, value: unknown) => ({ referenceKey, value: { expressionType: "Literal", value } });
  const timerNode = (nodeId: string): Node => ({ nodeId, activityVersionId: timer.activityVersionId, inputs: [literal("Interval", "PT3H")], outputs: [] });
  const cronNode = (nodeId: string): Node => ({ nodeId, activityVersionId: cron.activityVersionId, inputs: [literal("Expression", "0 0 * * *")], outputs: [] });
  const lineNode = (nodeId: string): Node => ({ nodeId, activityVersionId: line.activityVersionId, inputs: [literal("text", "Placement acceptance")], outputs: [] });
  const seq = (activities: Node[]): Node => ({ nodeId: "sequence", activityVersionId: sequence.activityVersionId, inputs: [], outputs: [],
    structure: { kind: "elsa.sequence.structure", schemaVersion: "1.0.0", payload: { activities } } });
  const state = (rootActivity: Node) => ({ rootActivity, inputs: [], outputs: [], variables: [] });
  // Seed a valid source; all invalid states below are ordinary UI edits, not privileged submission.
  const created = await api<{ definition: { id: string }; draftId: string }>("/design/workflows/definitions/submit", "POST", {
    name: `Start trigger placement ${info.project.name} ${Date.now()}`, state: state(seq([timerNode("seed-timer"), lineNode("seed-after")]))
  });
  const draftPath = `/design/workflows/drafts/${created.draftId}`;
  const views = editorViews(page);
  const dismissError = page.getByRole("button", { name: "Dismiss error", exact: true });
  const issue = (text: string) => issueList(page).getByRole("listitem").filter({ hasText: text });

  async function reviewRefusal(triggerNodeId: string) {
    const refusal = page.waitForResponse(response => response.request().method() === "POST" && new URL(response.url()).pathname === "/publishing/workflows/preflight");
    await reviewPublication(page);
    const refused = await refusal;
    expect(refused.status()).toBe(400);
    expect(await refused.json()).toMatchObject({ errorCode: "workflow.trigger.placement", triggerNodeId, compositeNodeId: "sequence" });
    await expect(issueList(page).getByRole("button").first()).toBeFocused();
    await expect(dismissError).toBeVisible();
  }

  async function returnToCanvas() {
    if (page.viewportSize()!.width <= 600) await closeSidePanels(page);
  }

  async function apply(root: Node) {
    await returnToCanvas();
    await views.getByRole("tab", { name: "Code", exact: true }).click();
    // Select the whole document through the editor. A DOM fill can append to the existing JSON.
    const editor = page.locator('[data-studio-code-editor-ready="true"]').getByRole("textbox", { name: "Workflow JSON", exact: true });
    await editor.press("ControlOrMeta+a");
    await page.keyboard.insertText(JSON.stringify({ state: state(root), layout: [], activityPresentation: [] }));
    const applyButton = page.getByRole("button", { name: "Apply", exact: true });
    await applyButton.click();
    await expect(applyButton).toBeDisabled();
    await views.getByRole("tab", { name: "Designer", exact: true }).click();
    await saveWorkflow(page);
    await expect.poll(async () => (await api<{ state: { rootActivity: Node } }>(draftPath)).state.rootActivity).toMatchObject(root);
  }
  try {
    await page.goto(studioBackendLink(page, `/workflows/definitions?definition=${created.definition.id}`));
    await expect(views).toBeVisible();
    await closeSidePanels(page);
    const flowRoot: Node = { nodeId: "flow", activityVersionId: flow.activityVersionId, inputs: [], outputs: [], structure: {
      kind: "elsa.flowchart.structure", schemaVersion: "1.0.0", payload: {
        startNodeId: "first", activities: [lineNode("first"), timerNode("timer-misplaced"),
          cronNode("cron-independent"),
          lineNode("after-cron"), { nodeId: "wait-disabled", activityVersionId: event.activityVersionId,
            inputs: [literal("EventName", `placement-${info.project.name}`), literal("CanStartWorkflow", false)], outputs: [] }],
        connections: [["first", "timer-misplaced"], ["first", "wait-disabled"], ["cron-independent", "after-cron"]].map(([source, target], index) => ({
          id: `edge-${index}`, source: { nodeId: source, port: "Done" }, target: { nodeId: target }
        }))
      }
    } };
    await apply(flowRoot);
    await openIssues(page);
    const warning = issue("If it registers a workflow start");
    await expect(warning).toHaveCount(1);
    await expect(warning).toContainText("Timer");
    await expect(warning).toContainText("use a waiting activity");
    await expect(warning).not.toContainText("turn off");
    await warning.getByRole("button").first().click();
    await expect(page.locator('.react-flow__node[data-id="timer-misplaced"] .wf-node')).toHaveClass(/selected/);
    await capture(page, info, "trigger-flowchart-guidance");

    await apply(seq([lineNode("before"), cronNode("cron-blocked")]));
    await reviewRefusal("cron-blocked");
    const refusal = issue("cannot start this workflow");
    await expect(refusal).toHaveCount(1);
    await expect(refusal).toContainText("Cron");
    await expect(dismissError).toBeVisible();
    await capture(page, info, "trigger-cron-publication-refused");
    await page.keyboard.press("Enter");
    await expect(page.locator('.wf-sequence-step[data-id="cron-blocked"]')).toHaveAttribute("aria-pressed", "true");

    await apply(seq([lineNode("before"), timerNode("timer-blocked")]));
    await expect(refusal).toHaveCount(0);
    await reviewRefusal("timer-blocked");
    await expect(refusal).toHaveCount(1);
    await expect(refusal).toContainText("Timer");
    await expect(dismissError).toBeVisible();
    await capture(page, info, "trigger-timer-before-navigation");
    await refusal.getByRole("button").click({ timeout: 5000 });
    await expect(page.locator('.wf-sequence-step[data-id="timer-blocked"]')).toHaveAttribute("aria-pressed", "true");
    await capture(page, info, "trigger-publication-refused");
    await returnToCanvas();
    await dismissError.click();
    await expect(dismissError).toHaveCount(0);
    // On a phone the list closed when the issue was chosen.
    await openIssues(page);
    await expect(refusal).toBeVisible();
    await page.getByRole("button", { name: "Move Timer up", exact: true }).click();
    await expect(refusal).toHaveCount(0);
    await saveWorkflow(page);
    await expect.poll(async () => (await api<{ state: { rootActivity: Node } }>(draftPath)).state.rootActivity.structure!.payload.activities).toMatchObject([timerNode("timer-blocked"), lineNode("before")]);
    await capture(page, info, "trigger-corrected");
    await page.reload();
    await expect(refusal).toHaveCount(0);
    await reviewPublication(page);
    const dialog = page.getByRole("dialog");
    await expect(dialog).toContainText("Ready to publish.");
    const publication = page.waitForResponse(response => response.request().method() === "POST" && /\/publishing\/workflows\/[^/]+\/publish$/.test(new URL(response.url()).pathname));
    await dialog.getByRole("button", { name: "Publish", exact: true }).click();
    const published = await publication;
    expect(published.ok()).toBe(true);
    const executable = await published.json() as { artifactId: string; sourceReferenceId: string };
    await expect(dialog).toContainText("Published");
    await capture(page, info, "trigger-published");
    await page.goto(studioBackendLink(page, `/workflows/executables/${executable.artifactId}?ref=${executable.sourceReferenceId}`));
    await expect(page.getByRole("region", { name: "Executable canvas", exact: true })).toBeVisible();
    await expect(page.getByRole("button", { name: "Move Timer up", exact: true })).toHaveCount(0);
    await capture(page, info, "trigger-read-only");
  } finally {
    await api(`/design/workflows/definitions/${created.definition.id}`, "DELETE");
  }
}
