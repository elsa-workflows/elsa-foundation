import { expect, type Page, type TestInfo } from "@playwright/test";
import { blocksMenu } from "./blockCommands";

/** Real HTTP and rendered Studio against the acceptance runner's disposable stores. */
export async function activityValidationReportingJourney(page: Page, info: TestInfo, capture: (page: Page, info: TestInfo, name: string) => Promise<void>) {
  const authoringTabs = page.getByRole("tablist", { name: "Activity Definition authoring views", exact: true });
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
  await expect(page.locator("#activity-draft-title")).toContainText("Validation guidance");
  const implementation = page.getByRole("region", { name: "Provider implementation editor", exact: true });
  await expect(implementation).toBeVisible();
  await expect(implementation.getByText("No steps yet", { exact: true })).toBeVisible();
  await expect(implementation.getByRole("button", { name: "Add the first step", exact: true })).toBeVisible();
  // The graph editor is ready once its canvas tools offer the Blocks menu (#5360).
  await expect(blocksMenu(page)).toBeVisible();
  await capture(page, info, "reference");

  // Validate saved revision sits in Advanced, inside the toolbar's More activity actions menu.
  const moreActions = page.getByRole("button", { name: "More activity actions", exact: true });
  const validateSaved = async () => {
    await moreActions.click();
    await page.locator(".ad-authoring-advanced > summary").click();
    const validated = page.waitForResponse(item => item.request().method() === "POST" && item.url() === `${draftUrl}/validate`);
    const validate = page.getByRole("button", { name: "Validate saved revision", exact: true });
    await validate.click();
    expect((await validated).ok()).toBe(true);
    // The menu closes on Escape at every width; on narrow layouts its open panel covers its own trigger.
    await validate.press("Escape");
    await expect(page.locator(".ad-authoring-advanced > summary")).toBeHidden();
    await expect(page.getByRole("button", { name: "View 1 draft error", exact: true })).toBeVisible();
    await page.getByRole("button", { name: "View 1 draft error", exact: true }).press("Enter");
    await expect(page.locator('.ad-diagnostics-panel [aria-label="Diagnostic severity counts"]')).toHaveText("1 error");
  };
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
    await expect(page.locator("#activity-draft-title")).toContainText("Validation guidance");
    await validateSaved();
  };
  await seed("variable");
  await expect(page.getByText("The variable initial value is not a valid expression.", { exact: true })).toBeVisible();
  await page.getByRole("button", { name: "Edit variable initial value", exact: true }).scrollIntoViewIfNeeded();
  await capture(page, info, "variable-blocker");
  await page.getByRole("button", { name: "Edit variable initial value", exact: true }).press("Enter");
  await expect(authoringTabs.getByRole("tab", { name: "Variables", exact: true })).toHaveAttribute("aria-selected", "true");
  await expect(page.getByRole("textbox", { name: "Variable default value", exact: true })).toBeFocused();
  await capture(page, info, "variable-focused");
  await page.getByRole("button", { name: "Return to diagnostic", exact: true }).click();
  await expect(page.getByRole("button", { name: "Edit variable initial value", exact: true })).toBeFocused();

  await seed("output");
  await expect(page.getByText("The output value source is missing or is not a valid expression.", { exact: true })).toBeVisible();
  await page.getByRole("button", { name: "Edit output value source", exact: true }).scrollIntoViewIfNeeded();
  await capture(page, info, "output-blocker");
  await page.getByRole("button", { name: "Edit output value source", exact: true }).press("Enter");
  await expect(authoringTabs.getByRole("tab", { name: "Outputs (2)", exact: true })).toHaveAttribute("aria-selected", "true");
  const source = page.locator('.ad-output-value-source[data-output-reference-key="second"]');
  await expect(source).toBeFocused();
  await expect(source.getByRole("button", { name: "Choose value", exact: true })).toBeVisible();
  await capture(page, info, "output-focused");
  await page.keyboard.press("Tab");
  await expect(source.getByRole("button", { name: "Choose value", exact: true })).toBeFocused();
  await expect(page.getByText("Focused the output value source.", { exact: true })).toBeVisible();
  await page.getByRole("button", { name: "Return to diagnostic", exact: true }).click();
  await expect(page.getByRole("button", { name: "Edit output value source", exact: true })).toBeFocused();
  await capture(page, info, "output-diagnostic-return");

  let reviews = 0;
  page.on("request", request => { if (request.method() === "POST" && request.url().endsWith("/publication-preflight")) reviews++; });
  await page.locator(".studio-split-button-primary").click();
  const dialog = page.getByRole("dialog", { name: "Review & publish", exact: true });
  await expect(dialog.getByRole("button", { name: "Edit output value source", exact: true })).toBeVisible();
  await dialog.getByRole("button", { name: "Close publication review", exact: true }).click();
  const status = page.getByRole("button", { name: "View issues", exact: true });
  await expect(status).toBeVisible();
  await expect(page.locator(".ad-publication-toolbar-status")).toContainText(/\d+ errors?/);
  await capture(page, info, "review-summary");
  const existingReviews = reviews;
  await status.press("Enter");
  await expect(dialog.getByRole("button", { name: "Edit output value source", exact: true })).toBeVisible();
  expect(reviews).toBe(existingReviews);
  await capture(page, info, "review-retained");
  await page.keyboard.press("Escape");
  await expect(page.locator(".studio-split-button-primary")).toBeFocused();
  expect(reviews).toBe(existingReviews);
  await capture(page, info, "review-focus-return");
  await status.press("Enter");
  await dialog.getByRole("button", { name: "Edit output value source", exact: true }).press("Enter");
  await expect(dialog).toBeHidden();
  await expect(source).toBeFocused();
  await capture(page, info, "review-output-focused");

  const publish = async (currentUrl: string, revision: number, captureName: string) => {
    const reviewed = page.waitForResponse(item => item.request().method() === "POST" && item.url() === `${currentUrl}/publication-preflight`);
    await page.getByRole("button", { name: "Review & publish", exact: true }).click();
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
