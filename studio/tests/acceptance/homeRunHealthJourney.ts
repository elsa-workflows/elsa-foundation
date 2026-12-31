import { expect, type Page, type TestInfo } from "@playwright/test";
import { attachDashboardJson, dashboardBackend, type Capture } from "./dashboardJourneySupport";
import { executeWorkflow } from "./executeWorkflow.mjs";
import { runStatus } from "./runStatus";

type Layout = { source: string; schemaVersion: number; value: { widgets: { id: string; size: string; visible: boolean; options?: unknown }[] } };
type Health = { status: string; startedCount: number; succeededCount: number; failedCount: number; runningCount: number; incidentCount?: number | null;
  highestFailureDefinitions: { definitionId: string; failedCount: number }[] };

/** The Workflow run health widget counts the runs this host really started (#7116). No intercepted response. */
export async function homeRunHealthJourney(page: Page, info: TestInfo, capture: Capture, registerCleanup: (cleanup: () => Promise<void>) => void) {
  const backend = await dashboardBackend(page.request);
  const widgetId = "workflows.run-health";
  const name = `Home run health ${info.project.name} ${Date.now()}`;

  // One completed and one failed run: the step requires order.customer.name, and the second order has no name.
  const version = async (type: string) => {
    const { items } = await backend.api<{ items: { definition: { activityTypeKey: string; headVersionId: string } }[] }>(`/design/activities/definitions?search=${encodeURIComponent(type)}`);
    const found = items.find(item => item.definition.activityTypeKey === type);
    expect(found, type).toBeTruthy();
    return found!.definition.headVersionId;
  };
  const submitted = await backend.api<{ definition: { id: string }; version: { id: string } }>("/design/workflows/definitions/submit", "POST", { name, state: {
    inputs: [{ referenceKey: "order", name: "order", displayName: "Order", category: null, type: { alias: "Object", collectionKind: "Single" },
      storageDriverType: null, isNullable: false, isRequired: false }],
    outputs: [], variables: [],
    rootActivity: { nodeId: "root", activityVersionId: await version("Elsa.Sequence"), inputs: [], outputs: [],
      structure: { kind: "elsa.sequence.structure", schemaVersion: "1.0.0", payload: { variables: [], activities: [
        { nodeId: "announce", activityVersionId: await version("Elsa.PublishEvent"), outputs: [],
          inputs: [{ referenceKey: "EventName", value: { expressionType: "WorkflowRequestMember", value: { memberKey: "order", memberPath: ["customer", "name"] } } }] }
      ] } } }
  } });
  registerCleanup(() => backend.api(`/design/workflows/definitions/${submitted.definition.id}`, "DELETE"));
  const published = await backend.api<{ artifactId: string; sourceReferenceId: string }>(`/publishing/workflows/${submitted.version.id}/publish`, "POST", {});
  // The host is shared, so earlier runs count too: the same window is read before and after this journey's own runs.
  const now = Date.now(), hour = 3_600_000;
  const range = new URLSearchParams({ from: new Date(now - hour).toISOString(), to: new Date(now + hour).toISOString(), timeZone: "UTC", bucket: "hour" });
  const count = () => backend.api<Health>(`/_elsa/workflows/dashboard/runs?${range}`);
  const before = await count();
  for (const [customer, status] of [[{ name: "Ada" }, "Completed"], [{}, "Faulted"]] as const) {
    const run = await executeWorkflow<{ workflowExecutionId: string }>((path, data) => backend.response(path, "POST", data),
      `/runtime/workflows/executables/${published.artifactId}/execute`, { inputs: { order: { customer } }, sourceReferenceId: published.sourceReferenceId });
    await expect.poll(() => runStatus(path => backend.response(path), run.workflowExecutionId), { timeout: 30_000 }).toBe(status);
  }
  const after = await count();
  expect(after.startedCount, "Both runs of this journey are counted").toBeGreaterThanOrEqual(before.startedCount + 2);
  expect(after.succeededCount, "Its completed run is counted").toBeGreaterThanOrEqual(before.succeededCount + 1);
  expect(after.failedCount, "Its failed run is counted").toBeGreaterThanOrEqual(before.failedCount + 1);

  const initial = page.waitForResponse(response => response.request().method() === "GET" && /\/_elsa\/studio\/home-layout$/.test(response.url()));
  await page.goto("/dashboard");
  const initialResponse = await initial;
  const original = await initialResponse.json() as Layout;
  const scope = { "X-Elsa-Studio-Host-Id": initialResponse.request().headers()["x-elsa-studio-host-id"] ?? "default" };
  registerCleanup(async () => {
    await backend.api("/_elsa/studio/home-layout", "DELETE", undefined, scope);
    if (original.source === "user") await backend.api("/_elsa/studio/home-layout", "PUT", { schemaVersion: original.schemaVersion, value: original.value }, { ...scope, "If-None-Match": "*" });
  });

  // Add the widget the way a person does.
  await page.getByRole("button", { name: "Edit home", exact: true }).click();
  await page.getByRole("button", { name: "Add widget", exact: true }).first().click();
  const picker = page.getByRole("dialog", { name: "Add widget", exact: true });
  await picker.getByRole("searchbox", { name: "Search widgets", exact: true }).fill("Workflow run health");
  const added = page.waitForResponse(response => response.request().method() === "PUT" && /\/_elsa\/studio\/home-layout$/.test(response.url()));
  await picker.getByRole("button", { name: "Workflow run health", exact: true }).click();
  expect((await added).ok()).toBe(true);
  await page.getByRole("button", { name: "Done", exact: true }).click();
  // Wait from the new page on: the old one reads the counts too, and its answer is gone after the reload.
  await page.reload({ waitUntil: "commit" });
  const read = await page.waitForResponse(response => new URL(response.url()).pathname.endsWith("/_elsa/workflows/dashboard/runs"));
  const health = await read.json() as Health;
  await attachDashboardJson(info, "home-run-health.json", { source: process.env.UX_SOURCE_SHA ?? "unknown", definitionId: submitted.definition.id, before, after, health });
  expect(health).toMatchObject({ status: "ready" });
  // The widget's window ends now and is longer than the hour read above.
  expect(health.succeededCount).toBeGreaterThanOrEqual(after.succeededCount);
  expect(health.failedCount).toBeGreaterThanOrEqual(after.failedCount);
  expect(health.startedCount).toBeGreaterThanOrEqual(health.succeededCount + health.failedCount);
  expect(health.incidentCount ?? null).toBeNull();

  const widget = page.locator(`[data-widget-id="${widgetId}"]`);
  await expect(widget.locator(".workflow-run-health")).toBeVisible({ timeout: 30_000 });
  const shown = (label: string, value: number) => expect(widget.locator(`[data-metric="${label}"] .studio-stat-tile-value`)).toHaveText(value.toLocaleString("en-US"));
  await shown("Started", health.startedCount);
  await shown("Succeeded", health.succeededCount);
  await shown("Failed", health.failedCount);
  await shown("Running now", health.runningCount);
  await expect(widget.locator('[data-metric="Incidents"], [data-metric="Runs with incidents"]')).toHaveCount(0);
  // The widget scrolls inside the app; the page itself stays as tall as the window.
  const pageFits = () => expect.poll(() => page.evaluate(() => document.documentElement.scrollHeight - window.innerHeight)).toBeLessThanOrEqual(1);
  await pageFits();
  await widget.evaluate(element => element.scrollIntoView({ block: "start" }));
  await capture(page, info, "home-run-health");
  await widget.getByRole("region", { name: "Most failures", exact: true }).evaluate(element => element.scrollIntoView({ block: "end" }));
  await capture(page, info, "home-run-health-failures");

  const details = widget.getByText("View exact bucket counts", { exact: true });
  await details.click();
  const table = widget.getByRole("region", { name: "Exact bucket counts", exact: true });
  await expect(table.getByRole("columnheader")).toHaveText(["Bucket", "Started", "Failed"]);
  await pageFits();
  // Show a row that counts runs, scrolled sideways to its last figure on a phone.
  const counted = table.locator("tbody tr").filter({ has: page.locator("td").filter({ hasText: /[1-9]/ }) }).last();
  await counted.getByRole("cell").last().evaluate(element => element.scrollIntoView({ block: "center", inline: "end" }));
  await capture(page, info, "home-run-health-buckets");
}
