import { expect, type Page, type TestInfo } from "@playwright/test";
import { studioBackendLink } from "./studioBackendLink";
import type { Capture } from "./activityDataJourneySupport";

type Trigger = { id: string; revision: number; effectiveState: string };
export async function standaloneHttpTriggerJourney(page: Page, info: TestInfo, capture: Capture) {
  const backend = process.env.ELSA_WORKBENCH_URL!;
  expect(backend, "Owned Workbench").toBeTruthy();
  async function api<T>(path: string, data?: unknown): Promise<T> {
    const response = await page.request.fetch(backend + path, data === undefined ? {} : { method: "POST", data });
    expect(response.ok(), `${path}: ${response.status()} ${await response.text()}`).toBe(true);
    return await response.json() as T;
  }
  await api("/_elsa/identity/login", { username: "admin", password: "Password123!" });
  const stamp = crypto.randomUUID().slice(0, 8);
  await capture(page, info, "reference");
  for (const method of ["GET", "POST"]) {
    const route = `studio-trigger-proof-${stamp}-${method.toLowerCase()}`;
    const sync = method === "POST";
    const authoredPath = sync ? route : `/${route.toUpperCase()}/`;
    const type = sync ? "Elsa.Activities.Http.Activities.WriteHttpResponse" : "Elsa.Activities.Primitives.Activities.WriteLine";
    const catalog = await api<{ items: { definition: { activityTypeKey: string; headVersionId: string } }[] }>(`/design/activities/definitions?search=${encodeURIComponent(type)}`);
    const version = catalog.items.find(item => item.definition.activityTypeKey === type)?.definition.headVersionId;
    expect(version).toBeTruthy();
    const inputs = sync ? { StatusCode: 200, Body: "studio-trigger-proof", ContentType: "text/plain" } : { text: "studio-trigger-proof" };
    const definition = await api<{ definition: { id: string }; version: { id: string } }>("/design/workflows/definitions/submit", {
      name: route, state: { rootActivity: { nodeId: "root", activityVersionId: version, inputs: Object.entries(inputs).map(([referenceKey, value]) => ({ referenceKey, value: { expressionType: "Literal", value } })), outputs: [] }, variables: [], inputs: [], outputs: [] }
    });
    await api(`/publishing/workflows/${definition.version.id}/publish`, {});
    const resource = await api<Trigger>("/runtime/standalone-triggers", { requestId: crypto.randomUUID(), name: route, typeKey: "http", schemaVersion: "1", configuration: { method, path: authoredPath, sourceAccess: "Authenticated" }, http: { mode: sync ? "WorkflowResponse" : "AsyncFanOut", ...(sync ? {} : { admissionPolicy: "RequireAll" }) } });
    const path = `/runtime/standalone-triggers/${resource.id}`;
    async function change(command: unknown) {
      const current = await api<Trigger>(path);
      const preview = await api<{ previewId: string; canApply: boolean }>(path + "/changes/preview", { expectedRevision: current.revision, command });
      expect(preview.canApply, JSON.stringify(preview)).toBe(true);
      await api(path + "/changes/apply", { expectedRevision: current.revision, command, previewId: preview.previewId, requestId: crypto.randomUUID() });
    }
    await change({ kind: "AddSubscription", target: { definitionId: definition.definition.id, slotName: "default" }, enabled: true, mappings: [], invocationRequest: "Grant" });
    await page.goto(studioBackendLink(page, `/workflows/triggers/${resource.id}`));
    const entry = page.getByRole("region", { name: "HTTP mode and endpoint" });
    await expect(entry.getByRole("button", { name: "Try it", exact: true })).toBeDisabled();
    await expect(entry).toContainText(sync ? route : route.toUpperCase());
    if (!sync) await capture(page, info, "trigger-paused");
    await change({ kind: "EnableTrigger" });
    await page.reload();
    const tryIt = entry.getByRole("button", { name: "Try it", exact: true });
    await expect(tryIt).toBeEnabled({ timeout: 30_000 });
    await expect(entry).toContainText(method);
    await expect(entry).toContainText(`https://workflows.example.invalid/hooks/${route}`);
    await capture(page, info, `trigger-${method.toLowerCase()}-overview`);
    await page.context().grantPermissions(["clipboard-read", "clipboard-write"]);
    await entry.getByRole("button", { name: "Copy URL", exact: true }).click();
    await expect.poll(() => page.evaluate(() => navigator.clipboard.readText())).toBe(`https://workflows.example.invalid/hooks/${route}`);
    await entry.getByRole("button", { name: "Copy cURL", exact: true }).click();
    await expect.poll(() => page.evaluate(() => navigator.clipboard.readText())).toContain(`curl --request ${method} 'https://workflows.example.invalid/hooks/${route}'`);
    const copied = await page.evaluate(() => navigator.clipboard.readText());
    expect(copied).toContain("Bearer <ACCESS_TOKEN>");
    if (sync) expect(copied).toContain("<REQUEST_BODY>");
    else expect(copied).not.toContain("--data");
    const deliveries = () => api<{ items: unknown[] }>(`/runtime/standalone-trigger-deliveries?triggerId=${resource.id}`);
    expect((await deliveries()).items).toHaveLength(0);
    await tryIt.focus();
    await tryIt.press("Enter");
    const dialog = page.getByRole("dialog", { name: "Try HTTP trigger" });
    await expect(dialog).toContainText("live request");
    expect((await deliveries()).items).toHaveLength(0);
    await expect(dialog.getByLabel("Endpoint path")).toHaveValue(route);
    await capture(page, info, `trigger-${method.toLowerCase()}-request`);
    await dialog.getByRole("button", { name: "Send request", exact: true }).click();
    const response = dialog.getByRole("region", { name: "HTTP response" });
    await expect(response).toContainText(sync ? "200" : "202", { timeout: 45_000 });
    if (sync) await expect(response).toContainText("studio-trigger-proof");
    else await expect(response.getByRole("link", { name: "Inspect delivery" })).toBeVisible();
    await capture(page, info, `trigger-${method.toLowerCase()}-response`);
    if (!sync) {
      await response.getByRole("link", { name: "Inspect delivery" }).click();
      await expect(page).toHaveURL(/\/workflows\/triggers\/deliveries\//);
      await capture(page, info, "trigger-delivery");
    } else {
      await dialog.getByRole("button", { name: "Close", exact: true }).click();
      await page.getByRole("tab", { name: "Overview", exact: true }).focus();
      await page.getByRole("tab", { name: "Overview", exact: true }).press("End");
      await expect(page.getByRole("tab", { name: "Configuration", exact: true })).toHaveAttribute("aria-selected", "true");
      await expect(page.getByRole("region", { name: "Saved trigger configuration" })).toBeVisible();
      await capture(page, info, "trigger-configuration");
    }
    await change({ kind: "PauseTrigger" });
  }
}
