import { expect, type Page, type TestInfo } from "@playwright/test";
import { attachActivityDataJson } from "./activityDataJourneySupport";
import { runStatus } from "./runStatus";
import { studioBackendLink } from "./studioBackendLink";

type Capture = (page: Page, info: TestInfo, name: string) => Promise<void>;

/**
 * An author makes a workflow a singleton. While its first run waits, Studio refuses a second start and names that run.
 * For a strategy that needs a correlation ID, Run asks for one, and only a start with the same ID is refused.
 */
export async function activationStrategyJourney(page: Page, info: TestInfo, capture: Capture, registerCleanup: (cleanup: () => Promise<void>) => void) {
  const base = process.env.ELSA_WORKBENCH_URL!;
  async function api<T>(path: string, method = "GET", data?: unknown): Promise<T> {
    const response = await page.request.fetch(`${base}${path}`, { method, data, timeout: 30_000 });
    const text = await response.text();
    expect(response.ok(), `${method} ${path}: ${response.status()} ${text}`).toBe(true);
    return text ? JSON.parse(text) as T : undefined as T;
  }
  await api("/_elsa/identity/login", "POST", { username: "admin", password: "Password123!" });
  const delays = await api<{ items: { definition: { activityTypeKey: string; headVersionId: string } }[] }>("/design/activities/definitions?search=Elsa.Delay");
  const delay = delays.items.find(item => item.definition.activityTypeKey === "Elsa.Delay")!.definition.headVersionId;
  const runs: string[] = [];
  const definitions: string[] = [];
  registerCleanup(async () => {
    for (const id of runs) await api(`/runtime/workflows/instances/${encodeURIComponent(id)}/cancel`, "POST");
    for (const id of definitions) await api(`/design/workflows/definitions/${id}`, "DELETE");
  });
  const createWaitingWorkflow = async (name: string, strategyOptions?: { activationStrategyType: string }) => {
    const { definition, draft } = await api<{ definition: { id: string }; draft: { id: string } }>("/design/workflows/definitions", "POST", {
      name: `${name} ${info.project.name} ${Date.now()}`, layout: [], activityPresentation: [],
      initialState: {
        inputs: [], outputs: [], variables: [], strategyOptions,
        rootActivity: { nodeId: "wait", activityVersionId: delay, outputs: [],
          inputs: [{ referenceKey: "Duration", value: { expressionType: "Literal", value: "00:30:00" } }] }
      }
    });
    definitions.push(definition.id);
    return { draftId: draft.id, editor: studioBackendLink(page, `/workflows/definitions?definition=${definition.id}`) };
  };
  const publish = async (draftId: string) => {
    const version = await api<{ id: string }>(`/design/workflows/drafts/${draftId}/promote`, "POST", { operationKey: crypto.randomUUID() });
    await api(`/publishing/workflows/${version.id}/publish`, "POST", {});
  };

  const { draftId, editor } = await createWaitingWorkflow("Singleton");
  const strategy = page.getByRole("combobox", { name: "Activation strategy", exact: true });
  const showProperties = async () => {
    await page.goto(editor);
    await page.getByRole("tab", { name: "Properties", exact: true }).click();
  };
  await showProperties();
  await expect(strategy.locator("option")).toHaveText(["Always start", "Singleton", "Correlated singleton", "Correlation"]);
  await strategy.selectOption({ label: "Correlated singleton" });
  await expect(page.getByText(/Every start needs a correlation ID/)).toBeVisible();
  await strategy.scrollIntoViewIfNeeded();
  await capture(page, info, "activation-correlated-singleton");
  await strategy.selectOption({ label: "Singleton" });
  await expect.poll(async () => (await api<{ state: { strategyOptions: { activationStrategyType?: string } | null } }>(
    `/design/workflows/drafts/${draftId}`)).state.strategyOptions?.activationStrategyType, { timeout: 30_000 }).toBe("Singleton");
  await showProperties();
  await expect(strategy).toHaveValue("Singleton");
  await strategy.scrollIntoViewIfNeeded();
  await capture(page, info, "activation-singleton-reopened");

  await publish(draftId);
  await page.goto(editor);
  const run = async () => {
    await page.getByRole("button", { name: "Test run options", exact: true }).click();
    await page.getByRole("menuitem", { name: /^Run live version/ }).click();
  };
  const executing = () => page.waitForResponse(response => response.request().method() === "POST" && new URL(response.url()).pathname.endsWith("/execute"));
  const start = async () => {
    const response = executing();
    await run();
    return await response;
  };
  const { workflowExecutionId: active } = await (await start()).json() as { workflowExecutionId: string };
  runs.push(active);
  await expect.poll(() => runStatus(path => page.request.fetch(base + path), active), { timeout: 30_000 }).toBe("Running");
  const refused = await start();
  expect(refused.status()).toBe(409);
  const refusal = page.getByText(`run ${active} has not ended`);
  await expect(refusal).toBeVisible();
  expect(await refusal.evaluate(element => element.scrollWidth <= element.clientWidth), "The run id stays inside the message").toBe(true);
  await capture(page, info, "activation-second-run-refused");

  const correlated = await createWaitingWorkflow("Correlated", { activationStrategyType: "CorrelatedSingleton" });
  await publish(correlated.draftId);
  await page.goto(correlated.editor);
  const dialog = page.getByRole("dialog", { name: "Run workflow", exact: true });
  const correlationId = dialog.getByRole("textbox", { name: /Correlation ID/ });
  const confirm = dialog.getByRole("button", { name: "Run workflow", exact: true });
  const startWith = async (value: string) => {
    await run();
    await correlationId.fill(value);
    const response = executing();
    await confirm.click();
    return await response;
  };
  await run();
  await expect(correlationId).toBeFocused();
  await confirm.click();
  await expect(dialog.getByRole("alert")).toHaveText("Correlation ID is required.");
  await capture(page, info, "activation-run-needs-correlation-id");
  await dialog.getByRole("button", { name: "Cancel", exact: true }).click();
  for (const order of ["order-42", "order-43"]) {
    const started = await startWith(order);
    expect(started.status(), order).toBe(200);
    const { workflowExecutionId } = await started.json() as { workflowExecutionId: string };
    runs.push(workflowExecutionId);
    await expect.poll(() => runStatus(path => page.request.fetch(base + path), workflowExecutionId), { timeout: 30_000 }).toBe("Running");
  }
  expect((await startWith("order-42")).status(), "The same order is still active").toBe(409);
  await attachActivityDataJson(info, "activation-strategy.json", {
    sourceSha: process.env.UX_SOURCE_SHA, project: info.project.name, active, refusal: await refused.json()
  });
}
