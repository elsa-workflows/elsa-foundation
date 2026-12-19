import { expect, type Page, type TestInfo } from "@playwright/test";
import { dashboardBackend } from "./dashboardJourneySupport";
import { studioBackendLink } from "./studioBackendLink";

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
  const views = page.getByRole("tablist", { name: "Editor view tabs", exact: true });
  const validation = page.getByRole("region", { name: "Workflow validation", exact: true });
  const findings = validation.locator('button[aria-controls="wf-validation-details"]');
  const dismissError = page.getByRole("button", { name: "Dismiss error", exact: true });
  const findingFor = (id: string) => validation.getByRole("listitem").filter({ has: page.locator(`.wf-validation-message[title="${id}"]`) });

  async function reviewRefusal(triggerNodeId: string) {
    const refusal = page.waitForResponse(response => response.request().method() === "POST" && new URL(response.url()).pathname === "/publishing/workflows/preflight");
    await page.getByRole("button", { name: "Review & publish", exact: true }).click();
    const refused = await refusal;
    expect(refused.status()).toBe(400);
    expect(await refused.json()).toMatchObject({ errorCode: "workflow.trigger.placement", triggerNodeId, compositeNodeId: "sequence" });
    await expect(validation).toBeFocused();
    await expect(dismissError).toBeVisible();
  }

  async function returnToCanvas() {
    const back = page.getByRole("button", { name: "Back to canvas", exact: true });
    if (await back.isVisible()) await back.click();
  }

  async function apply(root: Node) {
    await returnToCanvas();
    await views.getByRole("tab", { name: "Code", exact: true }).click();
    await page.getByRole("textbox", { name: "Workflow JSON", exact: true }).fill(JSON.stringify({ state: state(root), layout: [], activityPresentation: [] }));
    await page.getByRole("button", { name: "Apply", exact: true }).click();
    await views.getByRole("tab", { name: "Designer", exact: true }).click();
    await page.getByRole("button", { name: "Save", exact: true }).click();
    await expect.poll(async () => (await api<{ state: { rootActivity: Node } }>(draftPath)).state.rootActivity).toMatchObject(root);
  }
  try {
    await page.goto(studioBackendLink(page, `/workflows/definitions?definition=${created.definition.id}`));
    await expect(views).toBeVisible();
    for (const name of ["Collapse activities panel", "Collapse inspector panel"]) {
      const button = page.getByRole("button", { name, exact: true });
      if (await button.isVisible()) await button.click();
    }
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
    await expect(findings).toBeVisible();
    if (await findings.getAttribute("aria-expanded") !== "true") await findings.click();
    await expect(findings).toHaveAttribute("aria-expanded", "true");
    const warning = validation.getByRole("list", { name: "Validation findings", exact: true })
      .getByRole("listitem").filter({ has: page.locator('.wf-validation-message[title="timer-misplaced"]') });
    await expect(warning).toBeVisible();
    await expect(warning).toContainText("If it registers a workflow start");
    await expect(warning).toContainText("use a waiting activity");
    await expect(warning).not.toContainText("turn off");
    await expect(validation.locator('.wf-validation-message[title="cron-independent"], .wf-validation-message[title="after-cron"], .wf-validation-message[title="wait-disabled"]')).toHaveCount(0);
    await warning.getByRole("button", { name: "Go to activity", exact: true }).click();
    await expect(page.locator('.react-flow__node[data-id="timer-misplaced"] .wf-node')).toHaveClass(/selected/);
    await capture(page, info, "trigger-flowchart-guidance");

    await apply(seq([lineNode("before"), cronNode("cron-blocked")]));
    await reviewRefusal("cron-blocked");
    await page.keyboard.press("Tab");
    await expect(findings).toBeFocused();
    if (await findings.getAttribute("aria-expanded") !== "true") await page.keyboard.press("Enter");
    const cronFinding = findingFor("cron-blocked");
    await expect(cronFinding).toContainText("cannot start this workflow");
    const goToCron = cronFinding.getByRole("button", { name: "Go to activity", exact: true });
    await page.keyboard.press("Tab");
    await expect(goToCron).toBeFocused();
    await expect(dismissError).toBeVisible();
    await capture(page, info, "trigger-cron-publication-refused");
    await page.keyboard.press("Enter");
    await expect(page.locator('.wf-sequence-step[data-id="cron-blocked"]')).toHaveAttribute("aria-pressed", "true");

    await apply(seq([lineNode("before"), timerNode("timer-blocked")]));
    await expect(validation.locator('.wf-validation-message[title="timer-misplaced"], .wf-validation-message[title="cron-blocked"]')).toHaveCount(0);
    await reviewRefusal("timer-blocked");
    await expect(findings).toBeVisible();
    if (await findings.getAttribute("aria-expanded") !== "true") await findings.click();
    await expect(findings).toHaveAttribute("aria-expanded", "true");
    const pinned = findingFor("timer-blocked");
    await expect(pinned).toBeVisible();
    await expect(pinned).toContainText("cannot start this workflow");
    await expect(dismissError).toBeVisible();
    await capture(page, info, "trigger-timer-before-navigation");
    await pinned.getByRole("button", { name: "Go to activity", exact: true }).click({ timeout: 5000 });
    await expect(page.locator('.wf-sequence-step[data-id="timer-blocked"]')).toHaveAttribute("aria-pressed", "true");
    await capture(page, info, "trigger-publication-refused");
    await returnToCanvas();
    await dismissError.click();
    await expect(dismissError).toHaveCount(0);
    await expect(pinned).toBeVisible();
    await page.getByRole("button", { name: "Move Timer up", exact: true }).click();
    await expect(validation.locator('.wf-validation-message[title="timer-blocked"]')).toHaveCount(0);
    await page.getByRole("button", { name: "Save", exact: true }).click();
    await expect.poll(async () => (await api<{ state: { rootActivity: Node } }>(draftPath)).state.rootActivity.structure!.payload.activities).toMatchObject([timerNode("timer-blocked"), lineNode("before")]);
    await capture(page, info, "trigger-corrected");
    await page.reload();
    await expect(validation.locator('.wf-validation-message[title="timer-blocked"]')).toHaveCount(0);
    await page.getByRole("button", { name: "Review & publish", exact: true }).click();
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
