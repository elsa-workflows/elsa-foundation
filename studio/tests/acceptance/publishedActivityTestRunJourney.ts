import { writeFileSync } from "node:fs";
import { expect, type Page, type Response, type TestInfo } from "@playwright/test";

type Capture = (page: Page, info: TestInfo, name: string) => Promise<void>;
type PublishedVersion = { definitionVersionId: string; version: string };
type Receipt = {
  testRunId: string;
  sourceVersionId: string;
  workflowExecutionId: string | null;
  outerActivityExecutionId: string | null;
  status: string;
  resultStatus: string;
  outputs?: Record<string, unknown>;
  outcome?: string;
};
type TestInput = { idempotencyKey: string; inputs: Record<string, { state: string; value?: unknown }> };

const startRoute = /\/publishing\/activity-versions\/[^/]+\/test-runs$/;
const lookupRoute = /\/publishing\/activity-versions\/[^/]+\/test-runs\/idempotency\/[^/]+$/;
const receiptRoute = /\/publishing\/activity-test-runs\/([^/]+)$/;
const pathOf = (url: string) => new URL(url).pathname;

/** Every authored entity comes from normal Studio UI; the harness disposes of the stores. */
export async function publishedActivityTestRunJourney(page: Page, info: TestInfo, capture: Capture) {
  page.setDefaultTimeout(18_000);
  const viewport = page.viewportSize()!;
  const name = `Published activity test ${info.project.name} ${Date.now()}`;
  // Prepare the same graph with desktop controls; qualify the Test Run in each project's viewport.
  await page.setViewportSize({ width: 1440, height: 1000 });
  await page.goto("/workflows/activity-definitions");
  await page.locator(".studio-page-header").getByRole("button", { name: "New activity definition", exact: true }).click();
  await page.getByRole("textbox", { name: "Display name", exact: true }).fill(name);
  const provider = page.getByRole("combobox", { name: "Implementation type", exact: true });
  if (await provider.count()) {
    await provider.selectOption((await provider.locator('option[value^="elsa.activity-graph|"]').first().getAttribute("value"))!);
  }
  await page.locator("label.wf-root-card").filter({ has: page.getByRole("radio", { name: "Sequence", exact: true }) }).click();
  await page.getByRole("button", { name: "Create", exact: true }).click();
  const views = page.getByRole("tablist", { name: "Activity Definition authoring views" });
  await views.getByRole("tab", { name: /^Inputs/ }).click();
  await page.getByRole("button", { name: "Add input", exact: true }).click();
  const inputName = page.getByRole("textbox", { name: "Input name", exact: true });
  await inputName.fill("Note");
  await inputName.press("Enter");
  const input = page.locator("section[data-contract-kind='input'][data-contract-reference-key='note']");
  await input.getByRole("combobox", { name: "Type", exact: true }).selectOption("String");
  await input.getByRole("checkbox", { name: "Note required", exact: true }).check();
  await input.getByRole("button", { name: "Done editing", exact: true }).click();

  await addEchoOutput("Echo");
  const first = await publish("1.0.0");
  await viewPublishedVersion(first);
  await addEchoOutput("NewerOnly");
  const newer = await publish("1.1.0");
  expect(newer.definitionVersionId).not.toBe(first.definitionVersionId);
  await showPublishedVersion(newer);

  const versionList = page.getByRole("group", { name: "Activity Definition versions" });
  await expect(versionList.getByRole("button", { name: /^1\.1\.0 / })).toBeVisible();
  const oldVersion = versionList.getByRole("button", { name: /^1\.0\.0 / });
  await oldVersion.press("Enter");
  await expect(oldVersion).toHaveAttribute("aria-expanded", "true");
  await page.setViewportSize(viewport);
  await capture(page, info, "published-version-selection");
  await page.getByRole("button", { name: "Edit this version", exact: true }).press("Enter");
  await expect
    .poll(() => new URL(page.url()).searchParams.get("version"))
    .toBe(first.definitionVersionId);
  expect(new URL(page.url()).searchParams.has("draft")).toBe(false);

  const testRun = page.getByRole("button", { name: "Test Run", exact: true });
  await testRun.press("Enter");
  const dialog = page.getByRole("dialog", { name: `Test run: ${name}` });
  await expect(dialog).toContainText("Runs published version 1.0.0.");
  await dialog.getByRole("combobox", { name: "Note", exact: true }).selectOption("Value");
  const note = dialog.getByRole("textbox", { name: "Note", exact: true });
  await note.fill("A harmless test note");
  await capture(page, info, "published-run-inputs");

  const starts: { version: string; data: TestInput }[] = [];
  const polledReceipts = new Map<string, Promise<Receipt>[]>();
  page.on("request", request => {
    const path = pathOf(request.url());
    if (request.method() === "POST" && startRoute.test(path)) {
      starts.push({ version: decodeURIComponent(path.split("/").at(-2)!), data: request.postDataJSON() as TestInput });
    }
  });
  // Collect polls before either dispatch so a fast terminal response cannot be missed.
  page.on("response", response => {
    const match = receiptRoute.exec(pathOf(response.url()));
    if (!match || response.request().method() !== "GET" || !response.ok()) return;
    const id = decodeURIComponent(match[1]);
    const receipts = polledReceipts.get(id) ?? [];
    receipts.push(response.json() as Promise<Receipt>);
    polledReceipts.set(id, receipts);
  });
  const result = dialog.getByRole("region", { name: "Test run result", exact: true });
  const available = result.getByRole("status", { name: "Result status", exact: true });
  const initialReceipt = page.waitForResponse(response => response.request().method() === "POST" && startRoute.test(pathOf(response.url())));
  await dialog.getByRole("button", { name: "Run test", exact: true }).press("Enter");
  const admitted = await readReceipt(await initialReceipt);
  expect(admitted.sourceVersionId).toBe(first.definitionVersionId);
  const firstCommitted = await observeCommittedResult(admitted, "A harmless test note");
  expect(starts).toEqual([{ version: first.definitionVersionId, data: expect.objectContaining({
    inputs: { note: { state: "Present", value: "A harmless test note" } }
  }) }]);
  await capture(page, info, "published-run-result");

  // A deliberate rerun is a new operation. Lose its request once on the way out, so that Studio must send the same
  // start again. Then deliver it but lose the acknowledgement, so that Studio must look up that same key.
  let admittedRerun: Receipt | undefined;
  const exactStart = new RegExp(`/publishing/activity-versions/${encodeURIComponent(first.definitionVersionId)}/test-runs$`);
  await page.route(exactStart, async route => {
    if (route.request().method() !== "POST") return route.fallback();
    if (starts.length === 2) return route.abort("failed");
    const response = await route.fetch({ maxRedirects: 0 });
    expect(response.ok()).toBe(true);
    admittedRerun = await response.json() as Receipt;
    await route.abort("failed");
  }, { times: 2 });
  const replay = page.waitForResponse(response => response.request().method() === "GET" && lookupRoute.test(pathOf(response.url())) && response.ok());
  await dialog.getByRole("button", { name: "Run again", exact: true }).press("Enter");
  const replayResponse = await replay;
  const replayed = await readReceipt(replayResponse);
  expect(admittedRerun).toBeDefined();
  expect(replayed.testRunId).toBe(admittedRerun?.testRunId);
  expect(replayed.testRunId).not.toBe(firstCommitted.testRunId);
  expect(replayed.sourceVersionId).toBe(first.definitionVersionId);
  expect(starts).toHaveLength(3);
  expect(starts[2]).toEqual(starts[1]);
  expect(starts[1].version).toBe(first.definitionVersionId);
  expect(starts[1].data.inputs).toEqual(starts[0].data.inputs);
  expect(starts[1].data.idempotencyKey).not.toBe(starts[0].data.idempotencyKey);
  expect(pathOf(replayResponse.url())).toBe(`/publishing/activity-versions/${encodeURIComponent(first.definitionVersionId)}/test-runs/idempotency/${encodeURIComponent(starts[1].data.idempotencyKey)}`);
  const rerunCommitted = await observeCommittedResult(replayed, "A harmless test note");
  expect(rerunCommitted.workflowExecutionId).not.toBe(firstCommitted.workflowExecutionId);
  if (admittedRerun?.workflowExecutionId) expect(rerunCommitted.workflowExecutionId).toBe(admittedRerun.workflowExecutionId);

  await result.getByText("Run details", { exact: true }).press("Enter");
  await expect(result.getByRole("region", { name: "Test Run rerun history", exact: true })).toContainText("version 1.0.0");
  const viewer = result.getByRole("link", { name: "Open Outer activity execution", exact: true });
  const viewerUrl = new URL((await viewer.getAttribute("href"))!, page.url());
  const executionPath = `/workflows/instances/${encodeURIComponent(rerunCommitted.workflowExecutionId!)}`;
  expect(viewerUrl.pathname).toBe(executionPath);
  expect(viewerUrl.searchParams.get("activityExecutionId")).toBe(rerunCommitted.outerActivityExecutionId);
  await viewer.scrollIntoViewIfNeeded();
  await capture(page, info, "published-run-rerun-details");
  await viewer.press("Enter");
  await expect.poll(() => pathOf(page.url())).toBe(executionPath);
  await expect.poll(() => new URL(page.url()).searchParams.get("activityExecutionId")).toBe(rerunCommitted.outerActivityExecutionId);
  await expect(page.getByRole("region", { name: "Executed activities", exact: true })).toBeVisible();
  await capture(page, info, "published-run-inspection");
  const proof = info.outputPath("published-activity-test-proof.json");
  writeFileSync(proof, JSON.stringify({
    sourceSha: process.env.UX_SOURCE_SHA, first, newer, firstCommitted, rerunCommitted,
    startCount: starts.length, recoveredSameOperation: replayed.testRunId === admittedRerun?.testRunId
  }, null, 2));
  await info.attach("published-activity-test-proof.json", { contentType: "application/json", path: proof });

  async function addEchoOutput(outputName: string) {
    await views.getByRole("tab", { name: /^Outputs/ }).click();
    await page.getByRole("button", { name: "Add output", exact: true }).click();
    const editor = page.getByRole("textbox", { name: "Output name", exact: true });
    await editor.fill(outputName);
    await editor.press("Enter");
    const row = page.getByRole("row").filter({ has: page.getByRole("checkbox", { name: `${outputName} required`, exact: true }) });
    await expect(row.getByRole("combobox", { name: "Type", exact: true })).toHaveValue("String");
    const source = page.getByRole("region", { name: `Value source for ${outputName}`, exact: true });
    await source.getByRole("button", { name: "Choose value", exact: true }).click();
    await source.getByRole("button", { name: "Change value source", exact: true }).click();
    await source.getByRole("combobox", { name: "Expression type", exact: true }).selectOption("Input");
    await source.getByRole("combobox", { name: outputName, exact: true }).selectOption("note");
    await expect(page.locator(".wf-editor-save-status")).toHaveText("Saved");
  }

  async function publish(version: string): Promise<PublishedVersion> {
    await page.getByRole("button", { name: "Review & publish", exact: true }).click();
    const review = page.getByRole("dialog", { name: "Review & publish", exact: true });
    const published = page.waitForResponse(response => response.request().method() === "POST" && /\/design\/activities\/drafts\/[^/]+\/publish$/.test(pathOf(response.url())));
    await review.getByRole("button", { name: `Publish ${version}`, exact: true }).click();
    const receipt = await published;
    const body = await receipt.text();
    expect(receipt.ok(), `Publish ${version} returned ${receipt.status()}: ${body}`).toBe(true);
    const { outcome } = JSON.parse(body) as { outcome: PublishedVersion };
    expect(outcome).toMatchObject({ version, definitionVersionId: expect.any(String) });
    await expect(review).toBeHidden();
    return outcome;
  }

  async function showPublishedVersion(version: PublishedVersion) {
    const toast = page.getByRole("group", { name: `Published ${name} ${version.version}`, exact: true });
    await toast.getByRole("button", { name: "View version", exact: true }).click();
    await expect.poll(() => new URL(page.url()).searchParams.get("version")).toBe(version.definitionVersionId);
  }

  async function viewPublishedVersion(version: PublishedVersion) {
    await showPublishedVersion(version);
    await page.getByRole("button", { name: "Edit this version", exact: true }).click();
    await expect.poll(() => new URL(page.url()).searchParams.get("section")).toBe("editor");
  }

  async function observeCommittedResult(started: Receipt, expectedNote: string) {
    let committed = started.resultStatus === "Available" ? started : undefined;
    if (!committed) {
      await expect.poll(async () => {
        const receipts = await Promise.all(polledReceipts.get(started.testRunId) ?? []);
        committed = receipts.find(view => view.testRunId === started.testRunId && view.resultStatus === "Available");
        return committed?.resultStatus;
      }, { timeout: 18_000 }).toBe("Available");
    }
    if (!committed) throw new Error(`Missing committed receipt for ${started.testRunId}`);
    expect(committed).toMatchObject({
      status: "Completed", resultStatus: "Available", sourceVersionId: first.definitionVersionId,
      outcome: "Done", outputs: { echo: expectedNote },
      workflowExecutionId: expect.any(String), outerActivityExecutionId: expect.any(String)
    });
    expect(committed.outputs).toEqual({ echo: expectedNote });
    await expect(available).toContainText("Available");
    await expect(result.getByLabel("Outcome", { exact: true })).toContainText("Done");
    await expect(result.getByRole("list", { name: "Outputs", exact: true }).getByRole("listitem")).toHaveCount(1);
    await expect(result.getByRole("list", { name: "Outputs", exact: true })).toContainText(expectedNote);
    return committed;
  }
}

async function readReceipt(response: Response): Promise<Receipt> {
  expect(response.ok(), `${response.request().method()} ${pathOf(response.url())}`).toBe(true);
  return response.json();
}
