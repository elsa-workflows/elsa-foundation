import { expect, type Page, type TestInfo } from "@playwright/test";
import { attachActivityDataJson, type Capture } from "./activityDataJourneySupport";
import { runStatus } from "./runStatus";
import { studioBackendLink } from "./studioBackendLink";

type LogEntry = { level: string; category: string; message: string; scopes: unknown[] };

/**
 * An author adds a Log step in Studio, publishes and runs it on the kernel host, and finds the entry in the host's
 * logging (#6759). Everything is authored through Studio; the entry is read back from the host's structured logs.
 */
export async function logStepJourney(page: Page, info: TestInfo, capture: Capture, registerCleanup: (cleanup: () => Promise<void>) => void) {
  const base = process.env.ELSA_WORKBENCH_URL!;
  async function api<T>(path: string, method = "GET"): Promise<T> {
    const response = await page.request.fetch(base + path, { method });
    const text = await response.text();
    expect(response.ok(), `${method} ${path}: ${response.status()} ${text}`).toBe(true);
    return text ? JSON.parse(text) as T : undefined as T;
  }
  const message = `Acme order 42 received (${info.project.name})`;
  const proof: Record<string, unknown> = { sourceSha: process.env.UX_SOURCE_SHA, project: info.project.name, message };
  registerCleanup(() => attachActivityDataJson(info, "log-step.json", proof));

  // Author with the desktop layout; read the run and the log at each project's own size.
  const viewport = page.viewportSize()!;
  await page.setViewportSize({ width: 1440, height: 1000 });
  await page.getByRole("button", { name: "New workflow", exact: true }).first().click();
  const create = page.getByRole("dialog", { name: "New workflow", exact: true });
  await create.getByRole("textbox", { name: "Display name", exact: true }).fill(`Log step ${info.project.name}`);
  await create.getByRole("radio", { name: "Sequence", exact: true }).press("Space");
  const creating = page.waitForResponse(response => response.request().method() === "POST" && new URL(response.url()).pathname.endsWith("/design/workflows/definitions"));
  await create.getByRole("button", { name: "Create", exact: true }).click();
  const created = await (await creating).json() as { definition: { id: string }; draft: { id: string } };
  registerCleanup(() => api(`/design/workflows/definitions/${created.definition.id}`, "DELETE"));

  await page.getByRole("searchbox", { name: "Search activity palette", exact: true }).fill("Log");
  await page.getByRole("treeitem", { name: /^Log,/ }).click();
  await page.getByRole("textbox", { name: "Message", exact: true }).fill(message);
  await page.getByRole("combobox", { name: "Level", exact: true }).selectOption({ label: "Warning" });
  const logInputs = async () => (await api<{ state: { rootActivity: { structure: { payload: { activities: { inputs: unknown[] }[] } } } } }>(
    `/design/workflows/drafts/${created.draft.id}`)).state.rootActivity.structure.payload.activities[0]?.inputs;
  await expect.poll(logInputs).toEqual(expect.arrayContaining([
    { referenceKey: "message", value: { expressionType: "Literal", value: message } },
    { referenceKey: "level", value: { expressionType: "Literal", value: "Warning" } }
  ].map(input => expect.objectContaining({ referenceKey: input.referenceKey, value: expect.objectContaining(input.value) }))));
  await capture(page, info, "log-step-authored");

  await page.getByRole("button", { name: "Review & publish", exact: true }).click();
  const publish = page.getByRole("dialog", { name: "Publish workflow", exact: true }).getByRole("button", { name: "Publish", exact: true });
  await expect(publish).toBeEnabled({ timeout: 60_000 });
  await publish.click();
  const published = page.getByRole("dialog", { name: "Published", exact: true });
  await expect(published).toBeVisible({ timeout: 60_000 });
  await published.getByRole("button", { name: "Close", exact: true }).click();

  const starting = page.waitForResponse(response => response.request().method() === "POST" && new URL(response.url()).pathname.endsWith("/execute"));
  await page.getByRole("button", { name: "Run", exact: true }).click();
  const { workflowExecutionId } = await (await starting).json() as { workflowExecutionId: string };
  proof.workflowExecutionId = workflowExecutionId;
  await expect.poll(() => runStatus(path => page.request.fetch(base + path), workflowExecutionId), { timeout: 60_000 }).toBe("Completed");

  await page.setViewportSize(viewport);
  await page.goto(studioBackendLink(page, `/workflows/instances/${encodeURIComponent(workflowExecutionId)}`));
  await expect(page.getByText("Completed", { exact: true }).first()).toBeVisible();
  await capture(page, info, "log-step-run");

  // Runs of other journeys also write to Process, so the entry is found by its message.
  const entries = (await api<LogEntry[]>("/_elsa/studio/diagnostics/structured-logs/recent?category=Process")).filter(entry => entry.message === message);
  proof.entries = entries;
  expect(entries, "The host logged the message once").toHaveLength(1);
  expect(entries[0]).toMatchObject({ level: "Warning", category: "Process" });
  expect(JSON.stringify(entries[0].scopes), "The entry names the run that wrote it").toContain(workflowExecutionId);
  await page.goto(studioBackendLink(page, "/diagnostics/structured-logs"));
  await page.getByRole("textbox", { name: "Filter by category", exact: true }).fill("Process");
  const row = page.getByRole("table", { name: "Structured logs", exact: true }).getByRole("row").filter({ hasText: message });
  await expect(row).toHaveCount(1);
  await expect(row).toContainText("Process");
  await capture(page, info, "log-step-entry");
}
