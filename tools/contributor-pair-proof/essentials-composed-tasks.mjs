import assert from "node:assert/strict";
import { mkdir, readFile, writeFile } from "node:fs/promises";
import { createConnection, createServer, isIPv4 } from "node:net";
import { join } from "node:path";
import { setTimeout as delay } from "node:timers/promises";

// Keep Playwright call logging off: the sign-in form receives a disposable seed over stdin.
delete process.env.DEBUG;
delete process.env.PWDEBUG;
const [server, studio, serverAddress, studioAddress, output] = process.argv.slice(2);
const listeners = [];
const sockets = new Set();
const screenshots = [];
let browser;
let stage = "fixture setup";
let password;

async function relay(origin, address) {
  const url = new URL(origin);
  assert.equal(url.origin, origin, "supply an origin without credentials or a path");
  assert.equal(url.protocol, "http:");
  assert.equal(url.hostname, "127.0.0.1");
  assert.ok(url.port && isIPv4(address), "supply an explicit loopback port and an IPv4 container address");
  const listener = createServer(client => {
    const backend = createConnection({ host: address, port: 8080 });
    for (const [source, target] of [[client, backend], [backend, client]]) {
      sockets.add(source);
      source.on("error", () => target.destroy());
      source.on("close", () => { sockets.delete(source); target.destroy(); });
      source.pipe(target);
    }
  });
  await new Promise((resolve, reject) => {
    listener.once("error", reject);
    listener.listen(Number(url.port), url.hostname, resolve);
  });
  listeners.push(listener);
}

async function until(read, matches, description) {
  const deadline = Date.now() + 60_000;
  do {
    const value = await read();
    if (matches(value)) return value;
    await delay(500);
  } while (Date.now() < deadline);
  throw new Error(`Timed out waiting for ${description}`);
}

/** Names the failed stage and its cause. The password is the only secret an error can carry. */
function reportFailure(error) {
  process.stderr.write(`Tasks and Forms evidence failed at ${stage}: ${String(error).replaceAll(password, "***")}\n`);
}

function safeValue(value, allowed) {
  return value == null ? "missing" : allowed.includes(value) ? value : "different";
}

function valueMatch(value, expected) {
  return value == null ? "missing" : value === expected ? "match" : "different";
}

function inspectOutput(outputs, outputName, note) {
  const keys = outputs == null ? undefined : Object.keys(outputs);
  const result = outputs?.[outputName];
  const value = result?.value;
  const valueType = value == null ? "missing" : Array.isArray(value) ? "array" : typeof value;
  const valueKeys = valueType === "object" ? Object.keys(value) : undefined;
  const inspectKeys = (field, actualKeys, expectedKey) => ({
    field, expected: [expectedKey],
    actual: actualKeys ? { count: actualKeys.length, containsExpected: actualKeys.includes(expectedKey) } : "missing",
    matched: actualKeys?.length === 1 && actualKeys[0] === expectedKey,
  });
  const directPayloadNote = valueMatch(value?.Note, note);
  return {
    checks: [
      inspectKeys("outputs.keys", keys, outputName),
      { field: `${outputName}.isRedacted`, expected: false, actual: safeValue(result?.isRedacted, [true, false]), matched: result?.isRedacted === false },
      { field: `${outputName}.captureMode`, expected: "Payload", actual: safeValue(result?.captureMode, ["None", "MetadataOnly", "DiagnosticSnapshot", "Payload"]), matched: result?.captureMode === "Payload" },
      { field: `${outputName}.value.type`, expected: "object", actual: valueType, matched: valueType === "object" },
      inspectKeys(`${outputName}.value.keys`, valueKeys, "Note"),
      { field: `${outputName}.value.Note`, expected: note, actual: directPayloadNote, matched: directPayloadNote === "match" },
    ],
    directPayloadNote,
  };
}

function inspectHistory(history, executionId, activities, readStatus) {
  const items = Array.isArray(history?.items) ? history.items : undefined;
  const safeId = (id, pattern) => id == null ? "missing" : typeof id === "string" && pattern.test(id) ? id : "different";
  const historyId = /^history:[a-f0-9]{64}$/;
  return {
    readStatus,
    executionId,
    expected: { policyId: "kernel-activity-journal-v1", scopeComplete: true, eventName: "ActivityCompleted", authority: "CommittedTransition" },
    policyId: safeValue(history?.coverage?.policyId, ["kernel-activity-journal-v1", "runtime-history-v5"]),
    coverage: safeValue(history?.coverage?.state, ["captured", "partial", "pending", "uncaptured", "disabled", "unsupported", "invalid"]),
    scopeComplete: safeValue(history?.scopeComplete, [true, false]),
    nextContinuation: history?.nextContinuationToken === null ? "none" : history?.nextContinuationToken === undefined ? "missing" : "present",
    eventCount: items?.length ?? "missing",
    allRowsMatchExecution: items?.every(item => item?.workflowExecutionId === executionId) ?? "missing",
    activities: activities.map(([activity, executableNodeId]) => ({
      activity, executableNodeId,
      observed: (items ?? []).filter(item => item?.name === "ActivityCompleted" && item.executableNodeId === executableNodeId).map(item => ({
        name: "ActivityCompleted",
        sameExecution: item.workflowExecutionId === executionId,
        authority: safeValue(item.authority, ["CommittedTransition", "DeliveryObservation", "Unspecified"]),
        historyEventId: safeId(item.historyEventId, historyId),
        activityExecutionId: safeId(item.activityExecutionId, /^f[1-9]\d{0,14}$/),
        physicalCommitId: safeId(item.physicalCommitId, historyId),
        sequence: Number.isSafeInteger(item.sequence) ? item.sequence : item.sequence == null ? "missing" : "different",
      })),
    })),
  };
}

try {
  assert.ok(output, "an evidence output directory is required");
  assert.notEqual(server, studio, "server and Studio require distinct loopback origins");
  ({ password } = JSON.parse(await readFile("/dev/stdin", "utf8")));
  assert.ok(typeof password === "string" && password.length > 0, "missing disposable fixture seed");
  await relay(server, serverAddress);
  await relay(studio, studioAddress);
  await mkdir(output, { recursive: true });
  const { chromium } = await import("playwright");
  browser = await chromium.launch();
  const context = await browser.newContext({ serviceWorkers: "block", viewport: { width: 1600, height: 1100 } });
  const origins = new Set([server, studio]);
  const hosts = new Set([...origins].map(origin => new URL(origin).host));
  await context.route("**/*", route => origins.has(new URL(route.request().url()).origin) ? route.continue() : route.abort());
  await context.routeWebSocket("**/*", socket => {
    if (hosts.has(new URL(socket.url()).host)) socket.connectToServer();
    else return socket.close();
  });
  const page = await context.newPage();
  page.setDefaultTimeout(30_000);
  let pageErrors = 0;
  page.on("pageerror", () => pageErrors++);
  const capture = async name => {
    assert.equal(new URL(page.url()).origin, studio);
    await page.screenshot({ path: join(output, name), fullPage: true, animations: "disabled" });
    screenshots.push(name);
  };
  // From inside the page: Playwright's own requests leave out the Secure sign-in cookie on plain HTTP.
  const get = async path => {
    const { status, body } = await page.evaluate(async url => {
      const response = await fetch(url, { credentials: "include", redirect: "error", signal: AbortSignal.timeout(5000) });
      return { status: response.status, body: await response.text() };
    }, server + path);
    assert.equal(status, 200, `GET ${path}: HTTP ${status}`);
    return JSON.parse(body);
  };
  const observePost = (pathname, action) => Promise.all([
    page.waitForResponse(item => item.request().method() === "POST" && pathname(new URL(item.url()).pathname), { timeout: 60_000 }),
    action()
  ]).then(async ([response]) => {
    assert.ok(response.ok(), `Studio POST ${new URL(response.url()).pathname}: HTTP ${response.status()}`);
    return response.json();
  });
  const suffix = Date.now();
  const title = `Essentials Review ${suffix}`;
  const workflow = `${title} Workflow`;
  const formId = `essentials-review-${suffix}`;
  const version = "1";
  const note = "Approved during Essentials qualification; Case Preserved";
  const outputName = "ReviewData";
  const json = "Any";
  const routeId = encodeURIComponent;
  const definitionPath = "/workflows/definitions";
  const button = name => page.getByRole("button", { name, exact: true });
  const label = name => page.getByLabel(name, { exact: true });
  const visible = locator => locator.waitFor({ state: "visible" });
  const openOperatePage = async name => {
    await page.getByRole("navigation", { name: "Areas", exact: true }).getByText("Operate", { exact: true }).click();
    await page.getByRole("navigation", { name: "Operate", exact: true }).getByRole("link", { name, exact: true }).click();
  };

  stage = "fixture sign-in";
  await page.goto(studio + definitionPath);
  const login = page.locator('form[action="/_elsa/identity/login"]');
  await login.getByLabel(/username/i).fill("admin");
  await login.getByLabel(/password/i).fill(password);
  await login.getByRole("button", { name: /sign in/i }).click();
  await page.getByRole("heading", { name: "Workflow definitions", exact: true }).waitFor({ timeout: 60_000 });
  assert.equal(await page.evaluate(() => window.isSecureContext), true);

  // Form and inbox controls follow the #6501 composed witness; graph wiring follows
  // studio/tests/acceptance/userTaskAuthoringJourney.ts.
  stage = "author and publish form";
  const actor = await get("/runtime/user-task-identity");
  assert.ok(actor.userId, "the fixture actor was not available to the assignment picker");
  await openOperatePage("Task forms");
  await button("New form").first().click();
  const createForm = page.getByRole("dialog", { name: "New form", exact: true });
  await createForm.getByRole("textbox", { name: "Name", exact: true }).fill(title);
  await createForm.getByRole("button", { name: "Create", exact: true }).click();
  await createForm.waitFor({ state: "hidden" });
  await label("Form ID").fill(formId);
  await button("Text input").click();
  await label("Key").fill("Note");
  await label("Label").fill("Review note");
  await label("Required").check();
  await capture("tasks-01-form-designer.png");
  const publishedForm = (await observePost(path => /\/runtime\/user-task-forms\/[^/]+\/publish$/.test(path), () => button("Publish").click())).form;
  assert.equal(publishedForm.id, formId);
  assert.equal(publishedForm.version, version);
  await page.getByRole("tab", { name: "Versions", exact: true }).click();
  await visible(page.getByRole("heading", { name: "Published version 1", exact: true }));
  await capture("tasks-02-published-form.png");

  stage = "author flowchart and pin the form";
  await page.goto(studio + definitionPath);
  await button("New workflow").first().click();
  const create = page.getByRole("dialog", { name: "New workflow", exact: true });
  await create.getByLabel("Display name").fill(workflow);
  await create.getByRole("radio", { name: "Flowchart", exact: true }).press("Space");
  const definitionId = (await observePost(path => /\/design\/workflows\/definitions$/.test(path),
    () => create.getByRole("button", { name: "Create", exact: true }).click())).definition.id;
  assert.ok(definitionId, "workflow creation did not return a definition ID");
  const palette = page.getByRole("searchbox", { name: "Search activity palette" });
  await palette.fill("Create User Task");
  await page.getByRole("treeitem", { name: /^Create User Task,/ }).click();
  const taskNode = page.locator(".react-flow__node").filter({ hasText: "Create User Task" });
  const taskNodeId = await taskNode.getAttribute("data-id");
  assert.ok(taskNodeId, "the authored task node has no ID");
  await page.getByRole("textbox", { name: "Title", exact: true }).fill(title);
  await label("Assign to").selectOption(`person:${actor.userId}`);
  const formPicker = page.locator(".user-task-form-picker__disclosure > summary");
  const selectedForm = `Task form: ${title} · Version ${version}`;
  await formPicker.press("Enter");
  await button(`Select ${title} version ${version}`).click();
  await until(() => formPicker.getAttribute("aria-label"), value => value === selectedForm, "the pinned form selector");

  stage = "bind task Data to the case-preserving workflow output";
  await palette.fill("Set Output");
  await page.getByRole("treeitem", { name: /^Set Output,/ }).click();
  const outputNode = page.locator(".react-flow__node").filter({ hasText: "Set Output" });
  const outputNodeId = await outputNode.getAttribute("data-id");
  assert.ok(outputNodeId && outputNodeId !== taskNodeId, "the authored output node has no distinct ID");
  const views = page.getByRole("tablist", { name: "Editor view tabs", exact: true });
  const editorTab = name => views.getByRole("tab", { name, exact: true }).click();
  await editorTab("Outputs");
  await button("Add output").click();
  await label("Output name").fill(outputName);
  await page.getByRole("combobox", { name: "Output type", exact: true }).selectOption(json);
  await editorTab("Variables");
  await button("Add variable").click();
  await label("Variable name").fill("Review data");
  await page.getByRole("combobox", { name: "Variable type", exact: true }).selectOption(json);
  await label("Variable storage driver").selectOption("elsa.json");
  await label("Variable default value").fill("{}");
  await editorTab("Designer");
  await page.getByRole("combobox", { name: "Output Name", exact: true }).selectOption(outputName);
  const valueRow = page.locator(".wf-property-row").filter({ has: page.locator(".studio-field-label, .wf-property-row-header > span", { hasText: /^Value$/ }) });
  await valueRow.locator("button.wf-syntax-picker-trigger").click();
  await page.getByRole("option", { name: /^Variable/ }).click();
  const selectReviewData = async select => {
    const choice = select.locator("option").filter({ hasText: /^Review data/ });
    const value = await choice.getAttribute("value");
    assert.ok(value, "Review data is missing from the JSON variable choices");
    await select.selectOption(value);
    assert.doesNotMatch(await select.locator("option:checked").innerText(), /incompatible/i);
  };
  await selectReviewData(page.getByRole("combobox", { name: "Variable reference", exact: true }));
  await taskNode.click();
  const inspector = page.getByRole("tablist", { name: "Activity inspector sections", exact: true });
  await inspector.getByRole("tab", { name: "Outputs", exact: true }).click();
  await selectReviewData(page.locator('select[aria-label="Capture Data into a variable"]'));
  await inspector.getByRole("tab", { name: "Inputs", exact: true }).click();
  await button("Auto-layout").click();
  await button("Fit View").click();
  await taskNode.locator('.source[data-handleid="Approve"]').dragTo(outputNode.locator(".target"));
  await page.locator(".react-flow__edge").waitFor({ state: "attached" });
  await button("Auto-layout").click();
  const [savedDraft] = await Promise.all([
    page.waitForResponse(item => item.request().method() === "PUT" && new URL(item.url()).pathname.includes("/design/workflows/drafts/")),
    button("Save").click(),
  ]);
  assert.ok(savedDraft.ok(), `Save workflow draft: HTTP ${savedDraft.status()}`);
  await visible(page.locator(".wf-editor-save-status:not([data-pending])").filter({ hasText: /Saved$/ }));
  await page.reload();
  await taskNode.click();
  await until(() => formPicker.getAttribute("aria-label"), value => value === selectedForm, "the saved pinned form selector");
  await capture("tasks-03-workflow-designer.png");

  stage = "publish and start workflow in Studio";
  await button("Review & publish").click();
  const review = page.getByRole("dialog", { name: "Publish workflow", exact: true });
  const artifact = await observePost(path => /\/publishing\/workflows\/[^/]+\/publish$/.test(path),
    () => review.getByRole("button", { name: "Publish", exact: true }).click({ timeout: 60_000 }));
  assert.ok(artifact.artifactId, "workflow publication did not return an artifact ID");
  await page.getByRole("dialog", { name: "Published", exact: true }).getByRole("button", { name: "Close", exact: true }).click();
  const execution = await observePost(path => path.endsWith(`/executables/${routeId(artifact.artifactId)}/execute`), async () => {
    await button("Run").click();
    const runDialog = page.getByRole("dialog", { name: "Run workflow", exact: true });
    if (await runDialog.isVisible()) await runDialog.getByRole("button", { name: "Run workflow", exact: true }).click();
  });
  const executionId = execution.workflowExecutionId;
  assert.ok(executionId, "Studio did not return an execution ID");
  const instancePath = `/runtime/workflows/instances/${routeId(executionId)}`;
  const runUrl = `${studio}/workflows/instances/${routeId(executionId)}`;

  stage = "respond to the pinned form from the inbox";
  const open = await until(async () => (await get("/runtime/user-tasks?view=mine&limit=100")).items.find(item => item.workflowExecutionId === executionId),
    task => task?.status === "Open", "the open task for this run");
  const taskPath = `/runtime/user-tasks/${routeId(open.id)}`;
  const openedTask = await get(taskPath);
  assert.equal(openedTask.workflowExecutionId, executionId);
  assert.equal(openedTask.form.id, formId);
  assert.equal(openedTask.form.version, version);
  assert.deepEqual(openedTask.form.fields.map(field => [field.key, field.label, field.required]), [["Note", "Review note", true]]);
  await openOperatePage("User tasks");
  const taskRow = page.getByRole("row").filter({ hasText: title });
  await visible(taskRow);
  await capture("tasks-04-open-task-inbox.png");
  await taskRow.click();
  await page.waitForURL(url => url.origin === studio && url.pathname === `/user-tasks/${routeId(open.id)}`);
  await page.getByLabel(/^Review note/).fill(note);
  await capture("tasks-05-task-response-form.png");
  const accepted = await observePost(path => path.endsWith(`/user-tasks/${routeId(open.id)}/complete`), () => button("Approve").click());
  assert.equal(accepted.id, open.id);
  const completed = await until(() => get(instancePath), details => details.instance.status === "Completed", "workflow completion");
  assert.equal(completed.instance.workflowExecutionId, executionId);
  assert.equal(completed.instance.artifactId, artifact.artifactId);
  assert.equal(completed.instance.definitionId, definitionId);
  const { incidentCount } = completed.instance;
  assert.ok(incidentCount === null || incidentCount === 0, "The completed workflow reported incidents");
  const completedTask = await until(() => get(taskPath), task => task.status === "Completed", "task completion");
  assert.equal(completedTask.workflowExecutionId, executionId);
  assert.equal(completedTask.decision.response.action, "Approve");
  assert.deepEqual(completedTask.decision.response.data, { Note: note });

  stage = "inspect the completed task history in Studio";
  const completionEntries = completedTask.history.map(({ operation, action }) => ({ operation, action }));
  for (const operation of ["created", "accepted", "completed"])
    assert.ok(completionEntries.some(item => item.operation === operation && (operation === "created" || item.action === "Approve")), `task history omitted ${operation}`);
  await button("Refresh task").click();
  await visible(page.getByRole("region", { name: title, exact: true }).getByText("Completed", { exact: true }));
  await button("History").click();
  const taskHistory = page.getByRole("dialog", { name: "Task history", exact: true });
  await visible(taskHistory.getByText("created", { exact: true }));
  await visible(taskHistory.getByText("accepted · Approve", { exact: true }));
  await visible(taskHistory.getByText("completed · Approve", { exact: true }));
  await capture("tasks-06-completed-task-history.png");

  stage = "record output diagnostics";
  const activities = [["Create User Task", taskNodeId], ["Set Output", outputNodeId]];
  const outputDiagnostics = inspectOutput(completed.outputs, outputName, note);
  const failedOutputChecks = outputDiagnostics.checks.filter(check => !check.matched);
  const diagnostics = {
    output: outputDiagnostics,
    workflowHistory: inspectHistory(undefined, executionId, activities, "pending"),
    studio: { output: failedOutputChecks.length ? "blocked-by-output-assertions" : "pending", history: "pending" },
    studioFailedStage: {},
    screenshots,
  };
  const writeDiagnostics = () => writeFile(join(output, "tasks-forms-partial.json"), `${JSON.stringify(diagnostics, null, 2)}\n`);
  await writeDiagnostics();
  for (const check of failedOutputChecks)
    process.stderr.write(`Tasks and Forms output check failed: ${JSON.stringify(check)}\n`);

  // Only capture Studio output after the API proves its exact fixture content.
  const checkStudio = async (check, description, verify) => {
    stage = description;
    try {
      await verify();
      diagnostics.studio[check] = "passed";
    } catch (error) {
      diagnostics.studio[check] = "failed";
      diagnostics.studioFailedStage[check] = stage;
      reportFailure(error);
    }
    await writeDiagnostics();
  };
  if (failedOutputChecks.length === 0) await checkStudio("output", "open the completed workflow in Studio", async () => {
    await page.goto(runUrl);
    await visible(page.getByRole("heading", { name: `Run · ${workflow}`, exact: true }));
    await visible(page.getByRole("group", { name: "Run workspace actions", exact: true }).getByText(/^Completed(?: · .+)?$/));
    stage = "open the workflow output details";
    await page.getByRole("button", { name: /Create User Task.*Run state: Completed/ }).press("Enter");
    await page.getByRole("tab", { name: "Details", exact: true }).click();
    const maximize = button("Maximize run details panel");
    if (await maximize.isVisible()) await maximize.click();
    const outputs = page.getByRole("region", { name: "Workflow outputs", exact: true });
    const outputRows = outputs.getByRole("listitem");
    const outputRow = outputRows.filter({ has: page.getByText(outputName, { exact: true }) });
    await visible(outputRow);
    assert.equal(await outputRows.count(), 1);
    stage = "expand and verify the exact ReviewData JSON";
    await outputRow.locator("details.wf-runtime-input-value-details > summary").click();
    const payload = outputRow.locator("details.wf-runtime-input-value-details[open] > pre");
    await visible(payload);
    assert.deepEqual(JSON.parse(await payload.innerText()), { Note: note });
    stage = "capture the completed workflow output";
    await payload.scrollIntoViewIfNeeded();
    await capture("tasks-07-completed-run-output.png");
  });

  // Preserve the usual timing by reading history after the eligible output inspection.
  stage = "read committed activity history";
  let history;
  let historyReadStatus = "matched";
  try {
    await until(async () => {
      history = await get(`${instancePath}/history?name=ActivityCompleted&limit=100`);
      return history;
    }, page => Array.isArray(page?.items) && activities.every(([, node]) => page.items.some(item => item?.executableNodeId === node)),
    "both committed activity completions");
  } catch {
    historyReadStatus = history === undefined ? "unavailable" : "incomplete";
  }
  diagnostics.workflowHistory = inspectHistory(history, executionId, activities, historyReadStatus);
  await writeDiagnostics();

  let events;
  await checkStudio("history", "verify the Actor journal completions for the same run", async () => {
    assert.equal(historyReadStatus, "matched");
    assert.equal(history.coverage.policyId, "kernel-activity-journal-v1");
    assert.equal(history.scopeComplete, true);
    assert.equal(history.nextContinuationToken, null, "the fixture history should fit within one page");
    assert.ok(history.items.every(event => event.workflowExecutionId === executionId), "history contains a different execution");
    events = activities.map(([activity, executableNodeId]) => {
      const matching = history.items.filter(event => event.name === "ActivityCompleted" && event.executableNodeId === executableNodeId);
      assert.equal(matching.length, 1, `expected exactly one committed completion for ${activity}`);
      const { name, historyEventId, activityExecutionId, physicalCommitId, sequence, authority } = matching[0];
      assert.ok(historyEventId && activityExecutionId && physicalCommitId && Number.isSafeInteger(sequence) && sequence > 0);
      assert.equal(authority, "CommittedTransition");
      return { activity, executableNodeId, name, historyEventId, activityExecutionId, physicalCommitId, sequence, authority };
    });
    assert.ok(events[0].sequence < events[1].sequence, "Set Output completion did not follow task completion");
    stage = "open the Events timeline for the completed run";
    await page.goto(`${runUrl}?view=timeline`);
    await visible(page.getByRole("heading", { name: `Run · ${workflow}`, exact: true }));
    // The maximized panel used for output capture can remain open after navigation.
    const restoreDetails = button("Restore run details panel");
    if (await restoreDetails.isVisible()) await restoreDetails.click();
    await page.getByRole("group", { name: "Timeline view", exact: true }).getByRole("button", { name: "Events", exact: true }).click();
    const timeline = page.getByRole("region", { name: "Run timeline", exact: true });
    const rows = timeline.getByRole("list", { name: "Run history events", exact: true });
    // The pinned Actor history advertises list and live reads. Its UI evidence is the
    // exact journal row, whose commit authority is established by the filtered read above.
    for (const [index, event] of events.entries()) {
      stage = `verify the ${event.activity} completion row in Studio`;
      const row = rows.locator(`button[data-history-event-id=${JSON.stringify(event.historyEventId)}][data-history-sequence="${event.sequence}"]`);
      await visible(row.getByText("Activity completed", { exact: true }));
      await visible(row.getByText(`#${event.sequence}`, { exact: true }));
      stage = `capture the ${event.activity} completion row`;
      await row.scrollIntoViewIfNeeded();
      await capture(`tasks-0${8 + index}-canonical-${index === 0 ? "task" : "set-output"}-history.png`);
    }
  });

  stage = "check for uncaught Studio page errors";
  assert.equal(pageErrors, 0, "unexpected uncaught Studio page errors");
  stage = "qualify output and canonical history";
  assert.equal(failedOutputChecks.length, 0);
  assert.equal(diagnostics.studio.output, "passed");
  assert.equal(diagnostics.studio.history, "passed");
  stage = "write complete qualification receipt";
  await writeFile(join(output, "tasks-forms.json"), `${JSON.stringify({
    form: { id: formId, version, fields: ["Note"] },
    workflow: { name: workflow, definitionId, artifactId: artifact.artifactId, executionId, status: completed.instance.status },
    task: { id: open.id, executionId: completedTask.workflowExecutionId, status: completedTask.status, history: completionEntries, action: "Approve" },
    workflowHistory: { executionId, policyId: history.coverage.policyId, coverage: history.coverage.state, scopeComplete: history.scopeComplete, events },
    output: { [outputName]: { Note: note }, captureMode: completed.outputs[outputName].captureMode },
    screenshots
  }, null, 2)}\n`);
} catch (error) {
  reportFailure(error);
  process.exitCode = 1;
} finally {
  try { await browser?.close(); }
  catch { process.stderr.write("Tasks and Forms evidence browser shutdown failed\n"); process.exitCode = 1; }
  for (const socket of sockets) socket.destroy();
  for (const listener of listeners) listener.close();
}
