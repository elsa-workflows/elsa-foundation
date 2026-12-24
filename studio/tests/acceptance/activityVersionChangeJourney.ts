import { expect, type Page, type TestInfo } from "@playwright/test";
import { studioBackendLink } from "./studioBackendLink";

type Capture = (page: Page, info: TestInfo, name: string) => Promise<void>;
type Contract = { inputs: { referenceKey: string }[] };
type ActivityDraft = { draftId: string; definitionId: string; revision: number; contract: Contract; provider: unknown; layout: unknown[]; activityPresentation?: unknown[] };
type WorkflowNode = { nodeId: string; activityVersionId: string; inputs: { referenceKey: string }[] };
type WorkflowDraft = { state: { rootActivity: { structure: { payload: { activities: WorkflowNode[] } } } } };

/**
 * Reviews and applies an exact version change to one of two placed occurrences.
 * Setup uses the real design API; the review, cancellation, apply and reopening go through Studio.
 */
export async function activityVersionChangeJourney(page: Page, info: TestInfo, capture: Capture, registerWorkflow: (id: string) => void) {
  page.setDefaultTimeout(18_000);
  const backend = process.env.ELSA_WORKBENCH_URL!;
  const phone = page.viewportSize()!.width < 600;
  async function api<T>(path: string, method = "GET", data?: unknown): Promise<T> {
    const response = await page.request.fetch(backend + path, { method, data });
    const text = await response.text();
    expect(response.ok(), `${method} ${path}: ${response.status()} ${text}`).toBe(true);
    return JSON.parse(text) as T;
  }
  async function publish(draft: ActivityDraft) {
    const preflight = await api<{ isPublishable: boolean; minimumVersion: string; reviewToken: string; definitionHeadVersionId: string | null; diagnostics: unknown[] }>(
      `/design/activities/drafts/${draft.draftId}/publication-preflight`, "POST", { expectedDraftRevision: draft.revision, expectedDefinitionHeadVersionId: head });
    expect(preflight.isPublishable, JSON.stringify(preflight.diagnostics)).toBe(true);
    const { outcome } = await api<{ outcome: { definitionVersionId: string; version: string } }>(`/design/activities/drafts/${draft.draftId}/publish`, "POST", {
      expectedDraftRevision: draft.revision, expectedDefinitionHeadVersionId: preflight.definitionHeadVersionId,
      version: preflight.minimumVersion, reviewToken: preflight.reviewToken, idempotencyKey: crypto.randomUUID()
    });
    head = outcome.definitionVersionId;
    return outcome;
  }

  let head: string | null = null;
  const catalog = await api<{ items: { definition: { activityTypeKey: string; headVersionId: string } }[] }>("/design/activities/definitions?search=Elsa.Sequence");
  const sequence = catalog.items.find(item => item.definition.activityTypeKey === "Elsa.Sequence")!.definition.headVersionId;
  const sequenceContract = await api<{ contract: { outcomes: { referenceKey: string; name: string; isEmitted: boolean }[] } }>(`/design/activities/versions/${sequence}`);
  const done = sequenceContract.contract.outcomes.find(item => item.isEmitted && item.name.toLowerCase() === "done")!;
  const type = { alias: "String", collectionKind: "Single" };
  const input = (referenceKey: string, name: string) => ({ referenceKey, name, type, storageDriverKey: "elsa.json", isRequired: false, isNullable: false });
  const literal = (referenceKey: string, value: string) => ({ referenceKey, value: { expressionType: "Literal", value } });
  const root = (activities: unknown[]) => ({ nodeId: "root", activityVersionId: sequence, inputs: [], outputs: [], structure: { kind: "elsa.sequence.structure", schemaVersion: "1.0.0", payload: { activities, variables: [] } } });

  // Version 2 removes an input that both occurrences bind, so the review has a real breaking change to report.
  const name = `Send invoice ${info.project.name} ${Date.now()}`;
  const created = await api<{ definition: { definitionId: string }; draft: ActivityDraft }>("/design/activities/definitions", "POST", {
    displayName: name, category: "Qualification",
    contract: { contractSchemaVersion: "1", inputs: [input("recipient", "Recipient"), input("reference", "Payment reference")], outputs: [], outcomes: [{ referenceKey: "done", name: "Done", isEmitted: true }] },
    provider: { providerKey: "elsa.activity-graph", schemaVersion: "2", payload: { rootActivity: root([]), variables: [], outputMappings: [], outcomeMappings: [{ sourceOutcomeReferenceKey: done.referenceKey, boundaryOutcomeReferenceKey: "done" }] } },
    layout: [], activityPresentation: []
  });
  const definitionId = created.definition.definitionId;
  const first = await publish(await api<ActivityDraft>(`/design/activities/drafts/${created.draft.draftId}`));
  const next = await api<ActivityDraft>(`/design/activities/definitions/${definitionId}/drafts`, "POST", { sourceVersionId: first.definitionVersionId });
  const second = await publish(await api<ActivityDraft>(`/design/activities/drafts/${next.draftId}`, "PUT", {
    expectedRevision: next.revision,
    contract: { ...next.contract, inputs: next.contract.inputs.filter(item => item.referenceKey !== "reference") },
    provider: next.provider, layout: next.layout, activityPresentation: next.activityPresentation ?? []
  }));
  const occurrence = (nodeId: string) => ({ nodeId, activityVersionId: first.definitionVersionId, inputs: [literal("recipient", "finance@example.com"), literal("reference", "INV-1042")], outputs: [] });
  const workflow = await api<{ definition: { id: string }; draft: { id: string } }>("/design/workflows/definitions", "POST", {
    name: `Invoice run ${info.project.name} ${Date.now()}`,
    initialState: { variables: [], inputs: [], outputs: [], rootActivity: root([occurrence("invoice-one"), occurrence("invoice-two")]) },
    layout: [], activityPresentation: []
  });
  registerWorkflow(workflow.definition.id);
  const versions = async () => (await api<WorkflowDraft>(`/design/workflows/drafts/${workflow.draft.id}`)).state.rootActivity.structure.payload.activities.map(node => node.activityVersionId);

  const route = studioBackendLink(page, `/workflows/definitions?definition=${workflow.definition.id}&section=editor&draft=${workflow.draft.id}`);
  const openVersion = async () => {
    await page.locator('.wf-sequence-step[data-id="invoice-one"]').click();
    if (phone) await page.getByRole("button", { name: "Expand inspector panel", exact: true }).press("Enter");
    await page.getByRole("tab", { name: "Version", exact: true }).click();
  };
  await page.goto(route);
  await openVersion();
  const change = page.getByRole("button", { name: "Change exact version", exact: true });
  await expect(change).toBeEnabled();
  await capture(page, info, "version-change-available");

  const dialog = page.getByRole("dialog", { name: "Review exact Activity Definition Version change" });
  const cancel = dialog.getByRole("button", { name: "Cancel", exact: true });
  const summary = dialog.getByRole("region", { name: "Compatibility and unresolved impact" });
  await change.press("Enter");
  await expect(dialog).toContainText(`Current version v${first.version}`);
  await expect(dialog).toContainText(`Target version v${second.version}`);
  // The label also shows for a count of 0, so check the count itself.
  await expect(summary.locator("dl > div").filter({ hasText: "Unresolved input bindings" }).locator("dd")).toHaveText("1");
  const apply = dialog.getByRole("button", { name: "Apply to this occurrence", exact: true });
  await capture(page, info, "version-change-review");
  await dialog.getByText("Detailed technical evidence", { exact: true }).press("Enter");
  await dialog.evaluate(element => element.scrollTo({ top: element.scrollHeight / 3 }));
  // On a phone the evidence is longer than the screen, so this only holds while the actions are pinned.
  if (phone) expect(await dialog.evaluate(element => element.scrollHeight - element.clientHeight - element.scrollTop)).toBeGreaterThan(100);
  await expect(cancel).toBeInViewport({ ratio: 1 });
  await expect(apply).toBeInViewport({ ratio: 1 });
  await capture(page, info, "version-change-evidence");
  await dialog.evaluate(element => element.scrollTo({ top: element.scrollHeight }));
  await capture(page, info, "version-change-evidence-end");
  await cancel.press("Enter");
  await expect(dialog).toBeHidden();
  expect(await versions()).toEqual([first.definitionVersionId, first.definitionVersionId]);

  await change.press("Enter");
  await dialog.getByRole("radio", { name: "All matching occurrences in this workflow draft", exact: true }).press("Space");
  await expect(dialog.getByRole("button", { name: "Apply to 2 occurrences", exact: true })).toBeEnabled();
  await capture(page, info, "version-change-all");
  await dialog.getByRole("radio", { name: "This occurrence only", exact: true }).press("Space");
  await apply.press("Enter");
  await expect(dialog).toBeHidden();
  await expect.poll(versions).toEqual([second.definitionVersionId, first.definitionVersionId]);
  await capture(page, info, "version-change-applied");

  await page.goto(route);
  await openVersion();
  await expect(page.getByRole("region", { name: "Reusable activity identity" })).toContainText(second.definitionVersionId);
  await capture(page, info, "version-change-reopened");
}
