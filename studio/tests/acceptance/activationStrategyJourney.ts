import { expect, type Page, type TestInfo } from "@playwright/test";
import { attachActivityDataJson } from "./activityDataJourneySupport";
import { runStatus } from "./runStatus";
import { studioBackendLink } from "./studioBackendLink";

type Capture = (page: Page, info: TestInfo, name: string) => Promise<void>;

/** An author makes a workflow a singleton. While its first run waits, Studio refuses a second start and names that run. */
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
  const { definition, draft } = await api<{ definition: { id: string }; draft: { id: string } }>("/design/workflows/definitions", "POST", {
    name: `Singleton ${info.project.name} ${Date.now()}`, layout: [], activityPresentation: [],
    initialState: {
      inputs: [], outputs: [], variables: [],
      rootActivity: { nodeId: "wait", activityVersionId: delay, outputs: [],
        inputs: [{ referenceKey: "Duration", value: { expressionType: "Literal", value: "00:30:00" } }] }
    }
  });
  const runs: string[] = [];
  registerCleanup(async () => {
    for (const id of runs) await api(`/runtime/workflows/instances/${encodeURIComponent(id)}/cancel`, "POST");
    await api(`/design/workflows/definitions/${definition.id}`, "DELETE");
  });

  const editor = studioBackendLink(page, `/workflows/definitions?definition=${definition.id}`);
  const strategy = page.getByRole("combobox", { name: "Activation strategy", exact: true });
  const showProperties = async () => {
    await page.goto(editor);
    await page.getByRole("tab", { name: "Properties", exact: true }).click();
  };
  await showProperties();
  await expect(strategy.locator("option")).toHaveText(["Always start", "Singleton", "Correlated singleton", "Correlation"]);
  await strategy.selectOption({ label: "Correlated singleton" });
  await expect(page.getByText(/Every start needs a correlation id/)).toBeVisible();
  await strategy.scrollIntoViewIfNeeded();
  await capture(page, info, "activation-correlated-singleton");
  await strategy.selectOption({ label: "Singleton" });
  await expect.poll(async () => (await api<{ state: { strategyOptions: { activationStrategyType?: string } | null } }>(
    `/design/workflows/drafts/${draft.id}`)).state.strategyOptions?.activationStrategyType, { timeout: 30_000 }).toBe("Singleton");
  await showProperties();
  await expect(strategy).toHaveValue("Singleton");
  await strategy.scrollIntoViewIfNeeded();
  await capture(page, info, "activation-singleton-reopened");

  const version = await api<{ id: string }>(`/design/workflows/drafts/${draft.id}/promote`, "POST", { operationKey: crypto.randomUUID() });
  await api(`/publishing/workflows/${version.id}/publish`, "POST", {});
  await page.goto(editor);
  const start = async () => {
    const starting = page.waitForResponse(response => response.request().method() === "POST" && new URL(response.url()).pathname.endsWith("/execute"));
    await page.getByRole("button", { name: "Test run options", exact: true }).click();
    await page.getByRole("menuitem", { name: /^Run live version/ }).click();
    return await starting;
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
  await attachActivityDataJson(info, "activation-strategy.json", {
    sourceSha: process.env.UX_SOURCE_SHA, project: info.project.name, active, refusal: await refused.json()
  });
}
