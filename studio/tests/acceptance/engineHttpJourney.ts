import { expect, type APIRequestContext, type Page, type TestInfo } from "@playwright/test";
import { studioBackendLink } from "./studioBackendLink";
import type { Capture, CorePreviewStack, Receipt } from "./corePreviewSmokeJourney";
import { chooseActivityCommand, openInspector, reviewPublication, saveWorkflow } from "../workflowEditor";

type Activity = {
  nodeId: string;
  activityVersionId: string;
  inputs: { referenceKey: string; value: { expressionType: "Literal"; value: unknown } }[];
  outputs: [];
  structure?: { kind: string; schemaVersion: string; payload: { activities: Activity[] } };
};

const header = "x-elsa-workflow-instance-id";
const authoredPath = "k10/orders-for-the-published-workflow-from-an-external-browser";
const body = "Order accepted by the engine";

export async function engineHttpJourney(page: Page, request: APIRequestContext, info: TestInfo, stack: CorePreviewStack,
  capture: Capture, receipt: Receipt) {
  async function api<T>(path: string, data?: unknown): Promise<T> {
    const response = await request.fetch(stack.backend + path, data === undefined ? {} : { method: "POST", data });
    expect(response.ok(), `${path}: ${response.status()} ${await response.text()}`).toBe(true);
    return await response.json() as T;
  }
  await api("/_elsa/identity/login", { username: "admin", password: "Password123!" });
  async function activity(nodeId: string, type: string, values: Record<string, unknown> = {}): Promise<Activity> {
    const catalog = await api<{ items: { definition: { activityTypeKey: string; headVersionId: string } }[] }>(
      "/design/activities/definitions?search=" + encodeURIComponent(type));
    const definition = catalog.items.find(item => item.definition.activityTypeKey === type)?.definition;
    expect(definition, type).toBeDefined();
    return { nodeId, activityVersionId: definition!.headVersionId, outputs: [],
      inputs: Object.entries(values).map(([referenceKey, value]) => ({ referenceKey, value: { expressionType: "Literal", value } })) };
  }
  async function draft(name: string, activities: Activity[]) {
    const sequence = await activity("root", "Elsa.Sequence");
    sequence.structure = { kind: "elsa.sequence.structure", schemaVersion: "1.0.0", payload: { activities } };
    return await api<{ definition: { id: string } }>("/design/workflows/definitions", {
      name, operationKey: crypto.randomUUID(), initialState: { rootActivity: sequence, variables: [], inputs: [], outputs: [] }
    });
  }
  async function openWorkflow(definition: string) {
    await page.goto(studioBackendLink(page, `/workflows/definitions?definition=${encodeURIComponent(definition)}`));
  }
  async function publishWorkflow(reviewed: boolean) {
    if (reviewed) await reviewPublication(page);
    const container = reviewed ? page.getByRole("dialog", { name: "Publish workflow", exact: true }) : page;
    const publish = container.getByRole("button", { name: "Publish", exact: true });
    await expect(publish).toBeEnabled({ timeout: 60_000 });
    const outcome = page.waitForResponse(response => /\/publishing\/workflows\/[^/]+\/publish$/.test(new URL(response.url()).pathname)
      && response.request().method() === "POST");
    await publish.click();
    return await outcome;
  }

  const route = await activity("endpoint", "Elsa.HttpEndpoint",
    { Path: authoredPath, CanStartWorkflow: true, SupportedMethods: ["GET", "POST"] });
  const call = await activity("order-request", "Elsa.SendHttpRequest",
    { Url: stack.stub + "/core-preview/k10-order", Method: "POST", Content: "engine-outbound" });
  const respond = await activity("answer", "Elsa.WriteHttpResponse",
    { StatusCode: 201, Body: body, ContentType: "text/plain" });
  const order = await draft("Engine HTTP orders", [route, call, respond]);
  await openWorkflow(order.definition.id);
  const endpointActivity = page.locator('.wf-sequence-step[data-id="endpoint"]');
  await endpointActivity.click();
  const publication = await publishWorkflow(true);
  expect(publication.ok(), await publication.text()).toBe(true);
  await page.getByRole("dialog", { name: "Published", exact: true }).getByRole("button", { name: "Close", exact: true }).click();

  await expect(page.getByRole("button", { name: "Publish", exact: true })).toBeEnabled();
  await expect(endpointActivity).toHaveAttribute("aria-pressed", "true");
  const endpoint = "/workflows/http/" + authoredPath;
  const publishedAddress = stack.backend + endpoint;
  const published = page.getByRole("region", { name: "Published URL", exact: true });
  const copy = published.getByRole("button", { name: "Copy URL", exact: true });
  await expect(published).toContainText(publishedAddress);
  await expect(published).toContainText("GET, POST");
  await page.context().grantPermissions(["clipboard-read", "clipboard-write"], { origin: new URL(page.url()).origin });
  await copy.focus();
  await expect(copy).toBeFocused();
  await capture(page, info, "engine-http-published-url");
  await copy.press("Enter");
  await expect(published.getByRole("status")).toHaveText("URL copied.");
  const copied = await page.evaluate(() => navigator.clipboard.readText());
  expect(copied).toBe(publishedAddress);

  const visitor = await page.context().browser()!.newContext();
  let directRun: string | null;
  try {
    const outsideStudio = await visitor.newPage();
    const response = await outsideStudio.goto(copied);
    expect(response?.status()).toBe(201);
    directRun = await response!.headerValue(header);
    expect(directRun).toBeTruthy();
    await expect(outsideStudio.locator("body")).toHaveText(body);
  } finally {
    await visitor.close();
  }

  const desktop = page.viewportSize()!;
  await page.setViewportSize({ width: 390, height: desktop.height });
  await page.emulateMedia({ colorScheme: "dark" });
  await expect(page.locator("html")).toHaveAttribute("data-theme-mode", "dark");
  await openInspector(page);
  await expect(published).toBeVisible();
  expect(await published.evaluate(element => element.scrollWidth <= element.clientWidth)).toBe(true);
  await capture(page, info, "engine-http-published-url-narrow");
  await page.setViewportSize(desktop);
  await page.emulateMedia({ colorScheme: "light" });
  await openInspector(page);
  await chooseActivityCommand(page, "Send HTTP test request…");
  const dialog = page.getByRole("dialog", { name: "Send an HTTP test request", exact: true });
  const send = dialog.getByRole("button", { name: "Send request", exact: true });
  await expect(send).toBeEnabled();
  const wirePending = page.waitForResponse(response => new URL(response.url()).pathname === endpoint
    && response.request().method() === "POST");
  await send.click();
  const wire = await wirePending;
  expect(wire.status(), await wire.text()).toBe(201);
  const run = await wire.headerValue(header);
  expect(run).toBeTruthy();
  const response = dialog.getByRole("region", { name: "HTTP response" });
  await expect(response).toContainText(body);
  const link = response.getByRole("link", { name: "Inspect run", exact: true });
  await expect(link).toHaveAttribute("href", new RegExp("/workflows/instances/" + encodeURIComponent(run!) + "(?:\\?|$)"));
  await link.focus();
  await expect(link).toBeFocused();
  await capture(page, info, "engine-http-result");
  await link.press("Enter");
  await expect(page).toHaveURL(new RegExp("/workflows/instances/" + encodeURIComponent(run!) + "(?:\\?|$)"));
  const runDetails = "/runtime/workflows/instances/" + encodeURIComponent(run!);
  await expect.poll(async () => {
    const reply = await request.get(stack.backend + runDetails);
    return reply.ok() ? (await reply.json()).instance.status : reply.status();
  }).toBe("Completed");
  await expect(page.getByText("Completed", { exact: true }).first()).toBeVisible();
  await capture(page, info, "engine-http-run");

  expect(directRun).not.toBe(run);
  const list = await api<{ items: { workflowExecutionId: string }[] }>(
    "/runtime/workflows/instances/page?status=Completed&take=10&definitionId=" + encodeURIComponent(order.definition.id));
  expect(list.items.map(item => item.workflowExecutionId)).toContain(run);

  await openWorkflow(order.definition.id);
  await endpointActivity.click();
  const path = page.getByRole("textbox", { name: "Path", exact: true });
  const changedRoute = "k10/renamed-orders";
  await path.fill(changedRoute);
  await saveWorkflow(page);
  await expect(published).toContainText(publishedAddress);

  const republished = await publishWorkflow(false);
  expect(republished.ok(), await republished.text()).toBe(true);
  await expect(page.getByRole("button", { name: "Publish", exact: true })).toBeEnabled();
  await expect(endpointActivity).toHaveAttribute("aria-pressed", "true");
  const newAddress = stack.backend + "/workflows/http/" + changedRoute;
  await expect(published).toContainText(newAddress);

  // Simulate an unavailable read of the executable inputs, keeping the rest of the Studio flow real.
  const inputs = /\/runtime\/workflows\/executables\/[^/]+\/source-references\/[^/]+\/input-sources$/;
  await page.route(inputs, route => route.fulfill({ status: 503, json: { title: "Test unavailable response" } }));
  await page.reload();
  await page.locator('.wf-sequence-step[data-id="endpoint"]').click();
  await expect(published).toContainText("Studio couldn’t read the published address.");
  await expect(copy).toHaveCount(0);
  await capture(page, info, "engine-http-published-url-unavailable");
  await page.unroute(inputs);
  await published.getByRole("button", { name: "Retry", exact: true }).click();
  await expect(published).toContainText(newAddress);

  const readLine = await activity("console-input", "Elsa.ReadLine");
  const unsupported = await draft("Engine HTTP unsupported console input", [readLine]);
  await openWorkflow(unsupported.definition.id);
  const refusal = await publishWorkflow(true);
  expect(refusal.status()).toBe(409);
  const problem = await refusal.json() as { code?: string; errorCode?: string };
  expect(problem.code ?? problem.errorCode).toBe("definition_unsupported");
  const rejected = page.getByRole("dialog", { name: "Couldn’t publish", exact: true });
  await expect(rejected).toContainText("Version 1.0.0 was retained. Channel default was not activated.");
  await expect(rejected).toContainText("This host has no interactive console for Read Line. Choose an input or a form instead.");
  await expect(rejected.getByRole("button", { name: "Retry publication", exact: true })).toHaveCount(0);
  await expect(rejected.getByRole("button", { name: "Close", exact: true })).toBeEnabled();
  await capture(page, info, "engine-http-refusal");
  await receipt(info, "engine-http.json", { definition: order.definition.id, copiedUrl: copied, run, directRun, refused: unsupported.definition.id });
}
