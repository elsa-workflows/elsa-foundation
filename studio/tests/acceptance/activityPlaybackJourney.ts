import { expect, type Page, type TestInfo } from "@playwright/test";
import type { PlaybackPage } from "../../../modules/Workflows/studio/Elsa.Studio.Workflows/Client/src/runs/playback/activityPlaybackApi";
import { executeWorkflow } from "./executeWorkflow.mjs";
import { runStatus } from "./runStatus";
import { studioBackendLink } from "./studioBackendLink";

type Capture = (page: Page, info: TestInfo, name: string) => Promise<void>;
type Node = { nodeId: string; activityVersionId: string; inputs: unknown[]; outputs: unknown[]; structure?: unknown };

/**
 * Plays back a real run with a branch, a loop and parallel work. The browser fixtures cover cadence, speed, seeking and
 * paging; this journey proves that the recorded occurrences of this host drive the same controls.
 */
export async function activityPlaybackJourney(page: Page, info: TestInfo, capture: Capture, ownDefinition: (id: string) => void) {
  const backend = process.env.ELSA_WORKBENCH_URL!;
  async function api<T>(path: string, method = "GET", data?: unknown): Promise<T> {
    const response = await page.request.fetch(`${backend}${path}`, { method, data });
    expect(response.ok(), `${method} ${path}: ${response.status()} ${await response.text()}`).toBe(true);
    return await response.json() as T;
  }
  await api("/_elsa/identity/login", "POST", { username: "admin", password: "Password123!" });
  async function node(nodeId: string, type: string, values: Record<string, unknown> = {}, payload?: unknown): Promise<Node> {
    const catalog = await api<{ items: { definition: { activityTypeKey: string; headVersionId: string } }[] }>(`/design/activities/definitions?search=Elsa.${type}`);
    const match = catalog.items.find(item => item.definition.activityTypeKey === `Elsa.${type}`);
    expect(match, `Registered Elsa.${type}`).toBeTruthy();
    return {
      nodeId, activityVersionId: match!.definition.headVersionId, outputs: [],
      inputs: Object.entries(values).map(([referenceKey, value]) => ({ referenceKey, value: { expressionType: "Literal", value } })),
      ...(payload ? { structure: { kind: `elsa.${type.toLowerCase()}.structure`, schemaVersion: "1.0.0", payload } } : {})
    };
  }
  const line = (id: string) => node(id, "WriteLine", { text: id });

  const rootActivity = await node("root", "Sequence", {}, { activities: [
    await node("choice", "If", { Condition: true }, { then: await line("taken"), else: await line("not-taken") }),
    await node("repeat", "ForEach", { Collection: ["first", "second"] }, { body: await line("repeated") }),
    await node("parallel", "Parallel", {}, { branches: [{ name: "left", activity: await line("left") }, { name: "right", activity: await line("right") }] })
  ] });
  const submitted = await api<{ definition: { id: string }; version: { id: string } }>("/design/workflows/definitions/submit", "POST", {
    name: `Playback ${info.project.name} ${Date.now()}`, state: { rootActivity, variables: [], inputs: [], outputs: [] }
  });
  ownDefinition(submitted.definition.id);
  const published = await api<{ artifactId: string; sourceReferenceId: string }>(`/publishing/workflows/${submitted.version.id}/publish`, "POST", {});
  const run = await executeWorkflow<{ workflowExecutionId: string }>((path, data) => page.request.fetch(`${backend}${path}`, { method: "POST", data }),
    `/runtime/workflows/executables/${published.artifactId}/execute`, { sourceReferenceId: published.sourceReferenceId });
  await expect.poll(() => runStatus(path => page.request.fetch(`${backend}${path}`), run.workflowExecutionId), { timeout: 30_000 }).toBe("Completed");

  const { items } = await api<PlaybackPage>(`/runtime/workflows/instances/${run.workflowExecutionId}/history/occurrences?limit=50`);
  // Root, If and its branch, ForEach and two bodies, Parallel and its two branches. The branch not taken is absent.
  expect(items).toHaveLength(9);

  await page.goto(studioBackendLink(page, `/workflows/instances/${run.workflowExecutionId}`));
  const controls = page.getByRole("region", { name: "Activity playback", exact: true });
  const button = (name: string) => controls.getByRole("button", { name, exact: true });
  const rows = page.getByRole("region", { name: "Executed activities", exact: true }).getByRole("listitem");
  async function expectStep(index: number) {
    await expect(controls).toContainText(`Step ${index + 1} of ${items.length}`);
    await expect(rows.nth(index).getByRole("button", { pressed: true })).toBeVisible();
  }
  await page.getByRole("button", { name: "Playback", exact: true }).click();
  await expectStep(0);
  for (let index = 1; index < items.length; index++) {
    await button("Next").click();
    await expectStep(index);
  }
  await expect(button("Next")).toBeDisabled();
  await capture(page, info, "playback-end");
  await button("Previous").click();
  await expectStep(items.length - 2);

  await button("Next").click();
  await button("Replay").click();
  await expect(button("Pause playback")).toBeVisible();
  await expect(button("Replay")).toBeVisible({ timeout: 20_000 });
  await expectStep(items.length - 1);

  // The selected step shows the execution that recorded it.
  const details = page.locator(".wf-activity-execution-details");
  if (await details.getAttribute("open") === null) await details.locator(":scope > summary").press("Enter");
  await expect(details.getByLabel(`Activity Execution ID: ${items.at(-1)!.activityExecutionId}`, { exact: true })).toBeVisible();
  await capture(page, info, "playback-owner");
}
