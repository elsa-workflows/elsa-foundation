import { expect, type Page, type TestInfo } from "@playwright/test";
import { blocksMenu } from "./blockCommands";
import { activityEditorViews, editorTitle, issueList, issuesToggle, openIssues, reviewPublication } from "../workflowEditor";

/** Real HTTP and rendered Studio against the acceptance runner's disposable stores. */
export async function activityValidationReportingJourney(page: Page, info: TestInfo, capture: (page: Page, info: TestInfo, name: string) => Promise<void>) {
  const authoringTabs = activityEditorViews(page);
  const createDraft = async (name: string) => {
    await page.goto("/workflows/activity-definitions");
    await page.locator(".studio-page-header").getByRole("button", { name: "New activity definition", exact: true }).click();
    await page.getByRole("textbox", { name: "Display name", exact: true }).fill(`${name} ${info.project.name} ${Date.now()}`);
    const provider = page.getByRole("combobox", { name: "Implementation type", exact: true });
    if (await provider.count()) await provider.selectOption((await provider.locator('option[value^="elsa.activity-graph|"]').first().getAttribute("value"))!);
    const sequence = page.getByRole("radio", { name: "Sequence", exact: true });
    await page.locator("label.wf-root-card").filter({ has: sequence }).click();
    await expect(sequence).toBeChecked();
    const sequenceVersionId = await sequence.inputValue();
    expect(sequenceVersionId).not.toBe("");
    const loaded = page.waitForResponse(response => response.request().method() === "GET" && /\/design\/activities\/drafts\/[^/]+$/.test(new URL(response.url()).pathname));
    await page.getByRole("button", { name: "Create", exact: true }).click();
    const response = await loaded;
    expect(response.ok()).toBe(true);
    return { response, sequenceVersionId };
  };
  const { response, sequenceVersionId } = await createDraft("Validation guidance");
  let draft = await response.json();
  expect(draft.provider.payload.rootActivity).toMatchObject({ nodeId: "root", activityVersionId: sequenceVersionId });
  expect(draft.provider.payload.rootActivity.structure).toEqual({ kind: "elsa.sequence.structure", schemaVersion: "1.0.0", payload: { activities: [] } });
  const draftUrl = response.url();
  const authorization = response.request().headers().authorization;
  const headers: Record<string, string> = authorization ? { Authorization: authorization } : {};
  await expect(editorTitle(page)).toContainText("Validation guidance");
  const implementation = page.getByRole("region", { name: "Activity designer canvas", exact: true });
  await expect(implementation).toBeVisible();
  await expect(implementation.getByText("No steps yet", { exact: true })).toBeVisible();
  await expect(implementation.getByRole("button", { name: "Add the first step", exact: true })).toBeVisible();
  // The graph editor is ready once its canvas tools offer the Blocks menu (#5360).
  await expect(blocksMenu(page)).toBeVisible();
  await capture(page, info, "reference");

  const seed = async (kind: "variable" | "output") => {
    const payload = structuredClone(draft.provider.payload);
    payload.variables = kind === "variable" ? [{ referenceKey: "total", name: "Total", type: { alias: "String", collectionKind: "Single" }, storageDriverKey: "elsa.json", initialValue: { syntax: "Literal" } }] : [];
    // Contract order differs from mapping order, so pointer index 0 must locate Second.
    const output = (key: string) => ({ referenceKey: key.toLowerCase(), name: key, type: { alias: "String", collectionKind: "Single" }, isRequired: false, isNullable: true, storageDriverKey: "elsa.json" });
    const contract = { ...draft.contract, outputs: kind === "output" ? [output("First"), output("Second")] : [] };
    payload.outputMappings = kind === "output" ? [{ outputReferenceKey: "second", source: null }] : [];
    const candidate = { expectedRevision: draft.revision, contract, provider: { ...draft.provider, payload }, layout: draft.layout, activityPresentation: draft.activityPresentation };
    const checked = await page.request.post(`${draftUrl}/candidate-validation`, { headers, data: candidate });
    expect(checked.status()).toBe(200);
    const body = await checked.json();
    expect(body.state).toBe("invalid");
    expect(body.validation.isValid).toBe(false);
    expect(body.validation.diagnostics).toHaveLength(1);
    expect(body.validation.diagnostics[0].severity).toBe("error");
    expect(body.validation.diagnostics[0].location.jsonPointer).toBe(kind === "variable" ? "/variables/0/initialValue" : "/outputMappings/0/source");
    const saved = await page.request.put(draftUrl, { headers, data: candidate });
    expect(saved.ok()).toBe(true);
    draft = await saved.json();
    await page.reload();
    await expect(editorTitle(page)).toContainText("Validation guidance");
    // The saved draft is checked without a command.
    await expect(issuesToggle(page)).toHaveText("1 issue", { timeout: 30_000 });
    await openIssues(page);
  };
  await seed("variable");
  const variableIssue = issueList(page).getByRole("button", { name: /The variable initial value is not a valid expression/ });
  await expect(variableIssue).toBeVisible();
  await capture(page, info, "variable-blocker");
  await variableIssue.press("Enter");
  await expect(authoringTabs.getByRole("tab", { name: "Variables", exact: true })).toHaveAttribute("aria-selected", "true");
  await expect(page.getByRole("textbox", { name: "Variable default value", exact: true })).toBeFocused();
  await capture(page, info, "variable-focused");

  await seed("output");
  const outputIssue = issueList(page).getByRole("button", { name: /The output value source is missing or is not a valid expression/ });
  await expect(outputIssue).toBeVisible();
  await capture(page, info, "output-blocker");
  await outputIssue.press("Enter");
  await expect(authoringTabs.getByRole("tab", { name: /^Outputs/ })).toHaveAttribute("aria-selected", "true");
  const source = page.locator('.ad-output-value-source[data-output-reference-key="second"]');
  await expect(source).toBeFocused();
  await capture(page, info, "output-focused");
  // The button waits for the expression types.
  const chooseValue = source.getByRole("button", { name: "Choose value", exact: true });
  await expect(chooseValue).toBeEnabled();
  await page.keyboard.press("Tab");
  await expect(chooseValue).toBeFocused();

  // Publishing leads to the same issue and asks the server for nothing.
  let reviews = 0;
  page.on("request", request => { if (request.method() === "POST" && request.url().endsWith("/publication-preflight")) reviews++; });
  await page.getByRole("button", { name: "Publish", exact: true }).press("Enter");
  await expect(outputIssue).toBeFocused();
  await expect(page.getByRole("dialog")).toHaveCount(0);
  expect(reviews).toBe(0);
  await capture(page, info, "publish-blocked");

  const dialog = page.getByRole("dialog", { name: "Review & publish", exact: true });
  const publish = async (currentUrl: string, revision: number, captureName: string) => {
    const reviewed = page.waitForResponse(item => item.request().method() === "POST" && item.url() === `${currentUrl}/publication-preflight`);
    await reviewPublication(page);
    const review = await reviewed;
    expect(review.ok()).toBe(true);
    expect(review.request().postDataJSON().expectedDraftRevision).toBe(revision);
    const published = page.waitForResponse(item => item.request().method() === "POST" && item.url() === `${currentUrl}/publish`);
    const publishVersion = dialog.getByRole("button", { name: "Publish 1.0.0", exact: true });
    await expect(publishVersion).toBeEnabled();
    await capture(page, info, captureName);
    await publishVersion.click();
    const receipt = await published;
    expect(receipt.ok()).toBe(true);
    expect((await receipt.json()).outcome).toMatchObject({ version: "1.0.0", definitionVersionId: expect.any(String) });
    await expect(dialog).toBeHidden();
  };

  const blank = (await createDraft("Blank graph default")).response;
  await authoringTabs.getByRole("tab", { name: "Variables", exact: true }).click();
  const variablePanel = page.getByRole("tabpanel", { name: "Variables", exact: true });
  const savedBlank = page.waitForResponse(item => item.request().method() === "PUT" && item.url() === blank.url());
  await variablePanel.getByRole("button", { name: "Add variable", exact: true }).click();
  const blankSave = await savedBlank;
  expect(blankSave.ok()).toBe(true);
  let blankDraft = await blankSave.json();
  const storage = variablePanel.getByLabel("Variable storage driver", { exact: true });
  await expect(storage).toBeEnabled();
  if (await storage.inputValue() !== "elsa.json") {
    const savedStorage = page.waitForResponse(item => item.request().method() === "PUT" && item.url() === blank.url());
    await storage.selectOption("elsa.json");
    const storageSave = await savedStorage;
    expect(storageSave.ok()).toBe(true);
    blankDraft = await storageSave.json();
  }
  expect(blankDraft.provider.payload.variables).toHaveLength(1);
  expect(blankDraft.provider.payload.variables[0]).not.toHaveProperty("initialValue");
  await publish(blank.url(), blankDraft.revision, "blank-default-review");

  const legacy = (await createDraft("Legacy graph default")).response;
  const legacyDraft = await legacy.json();
  const legacyPayload = { ...legacyDraft.provider.payload, variables: [{ ...blankDraft.provider.payload.variables[0], initialValue: null }] };
  const savedLegacy = await page.request.put(legacy.url(), { headers, data: {
    expectedRevision: legacyDraft.revision,
    contract: legacyDraft.contract,
    provider: { ...legacyDraft.provider, payload: legacyPayload },
    layout: legacyDraft.layout,
    activityPresentation: legacyDraft.activityPresentation
  } });
  expect(savedLegacy.ok()).toBe(true);
  const savedLegacyDraft = await savedLegacy.json();
  const reopened = page.waitForResponse(item => item.request().method() === "GET" && item.url() === legacy.url());
  await page.reload();
  const reopenedDraft = await (await reopened).json();
  expect(reopenedDraft.revision).toBe(savedLegacyDraft.revision);
  expect(reopenedDraft.provider.payload.variables[0].initialValue).toBeNull();
  await publish(legacy.url(), savedLegacyDraft.revision, "legacy-default-review");
}
