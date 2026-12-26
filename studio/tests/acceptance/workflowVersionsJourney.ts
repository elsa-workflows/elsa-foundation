import { expect, type Page, type TestInfo } from "@playwright/test";
import { attachActivityDataJson } from "./activityDataJourneySupport";
import { executeWorkflow } from "./executeWorkflow.mjs";
import { runStatus } from "./runStatus";
import { studioBackendLink } from "./studioBackendLink";
import { editorViews, expectSaved } from "../workflowEditor";

type Capture = (page: Page, info: TestInfo, name: string) => Promise<void>;
type Draft = { id: string; state: { rootActivity: { inputs: { value: { value: string } }[] } } };

/**
 * An author goes back to an old version. The draft has changes that are in no version, so Studio asks what to do with them.
 * Then the author deletes a version, and learns why a version that a run still uses can't be deleted.
 */
export async function workflowVersionsJourney(page: Page, info: TestInfo, capture: Capture, registerCleanup: (cleanup: () => Promise<void>) => void) {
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
  const waitFor = (duration: string) => ({
    inputs: [], outputs: [], variables: [],
    rootActivity: { nodeId: "wait", activityVersionId: delay, outputs: [], inputs: [{ referenceKey: "Duration", value: { expressionType: "Literal", value: duration } }] }
  });
  const { definition, draft } = await api<{ definition: { id: string }; draft: { id: string } }>("/design/workflows/definitions", "POST", {
    name: `Versions ${info.project.name} ${Date.now()}`, layout: [], activityPresentation: [], initialState: waitFor("00:10:00")
  });
  const runs: string[] = [];
  registerCleanup(async () => {
    for (const id of runs) await api(`/runtime/workflows/instances/${encodeURIComponent(id)}/cancel`, "POST");
    await api(`/design/workflows/definitions/${definition.id}`, "DELETE");
  });
  const change = (duration: string) => api(`/design/workflows/drafts/${draft.id}`, "PUT", { state: waitFor(duration), layout: [], activityPresentation: [] });
  const saveVersion = () => api<{ id: string; version: string }>(`/design/workflows/drafts/${draft.id}/promote`, "POST", { operationKey: crypto.randomUUID() });
  const publish = (id: string) => api<{ artifactId: string; sourceReferenceId: string }>(`/publishing/workflows/${id}/publish`, "POST", {});
  const durationOfDraft = async () => (await api<Draft>(`/design/workflows/drafts/${draft.id}`)).state.rootActivity.inputs[0].value.value;

  const first = await saveVersion();
  await change("00:20:00");
  const second = await saveVersion();
  const { artifactId, sourceReferenceId } = await publish(second.id);
  const { workflowExecutionId: waiting } = await executeWorkflow<{ workflowExecutionId: string }>(
    (path, data) => page.request.fetch(base + path, { method: "POST", data, timeout: 30_000 }),
    `/runtime/workflows/executables/${artifactId}/execute`, { sourceReferenceId });
  runs.push(waiting);
  await expect.poll(() => runStatus(path => page.request.fetch(base + path), waiting), { timeout: 30_000 }).toBe("Running");
  await change("00:30:00");

  await page.goto(studioBackendLink(page, `/workflows/definitions?definition=${definition.id}`));
  await editorViews(page).getByRole("tab", { name: "Versions", exact: true }).click();
  const history = page.getByRole("region", { name: "Workflow version history", exact: true });
  const entry = (version: string) => history.getByRole("button", { name: `Select version ${version}`, exact: true });
  const restore = history.getByRole("button", { name: "Restore this version", exact: true });
  const remove = history.getByRole("button", { name: "Delete version", exact: true });

  await entry(second.version).click();
  await expect(history.getByRole("heading", { name: `Version ${second.version}`, exact: true })).toBeVisible();
  await expect(restore, "The latest version is what a restore would give").toHaveCount(0);
  await expect(remove).toHaveCount(0);
  await expect(history.getByText("A published version can't be deleted.", { exact: true })).toBeVisible();

  await entry(first.version).click();
  await expect(restore, "The actions open in view, also below the list on a phone").toBeInViewport();
  await capture(page, info, "versions-old-version");
  await restore.click();
  const question = page.getByRole("alertdialog", { name: "Your draft has changes that are not in a version", exact: true });
  await expect(question).toBeVisible();
  await capture(page, info, "versions-draft-has-changes");
  await question.getByRole("button", { name: "Cancel", exact: true }).click();
  await expect(restore).toBeFocused();
  expect(await durationOfDraft(), "Cancel changes nothing").toBe("00:30:00");

  await restore.click();
  await question.getByRole("button", { name: "Save and restore", exact: true }).click();
  await expect(page.locator(".studio-toast-title").filter({ hasText: `Version ${first.version} restored as version` })).toBeVisible();
  const versions = (await api<{ versions: { id: string; version: string }[] }>(`/design/workflows/definitions/${definition.id}`)).versions;
  const [saved, restored] = versions.filter(version => version.id !== first.id && version.id !== second.id)
    .sort((left, right) => left.version.localeCompare(right.version, undefined, { numeric: true }));
  await expect(entry(restored.version)).toContainText("Latest");
  await expect(entry(restored.version)).toContainText(`Restored from version ${first.version}`);
  await expect(entry(second.version), "A restore publishes nothing").toContainText("Published");
  await expect(restore, "The focus stays where the author was").toBeFocused();
  expect(await durationOfDraft(), "The author continues from the old content").toBe("00:10:00");
  await expectSaved(page);
  await capture(page, info, "versions-restored");

  await entry(restored.version).click();
  await expect(history.getByText("Restored from", { exact: true })).toBeVisible();
  await expect(history.getByRole("definition").filter({ hasText: `Version ${first.version}` })).toBeVisible();
  await capture(page, info, "versions-restored-details");

  await entry(saved.version).click();
  await remove.click();
  const confirmation = page.getByRole("dialog", { name: `Delete version ${saved.version}?`, exact: true });
  await expect(confirmation).toBeVisible();
  await capture(page, info, "versions-delete-question");
  await confirmation.getByRole("button", { name: "Delete", exact: true }).click();
  await expect(entry(saved.version)).toHaveCount(0);
  await expect(entry(restored.version), "The focus moves to the list when the deleted version is gone").toBeFocused();

  await publish(restored.id);
  await page.reload();
  await editorViews(page).getByRole("tab", { name: "Versions", exact: true }).click();
  await expect(entry(restored.version)).toContainText("Published");
  await entry(second.version).click();
  await remove.click();
  await page.getByRole("button", { name: "Delete", exact: true }).click();
  await expect(page.getByText(`Version ${second.version} has runs that are not finished.`)).toBeVisible();
  await expect(entry(second.version)).toBeVisible();
  await capture(page, info, "versions-still-in-use");
  await attachActivityDataJson(info, "workflow-versions.json", {
    sourceSha: process.env.UX_SOURCE_SHA, project: info.project.name, first, second, saved, restored, waiting
  });
}
