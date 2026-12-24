import { expect, type Page, type TestInfo } from "@playwright/test";

type Capture = (page: Page, info: TestInfo, name: string) => Promise<void>;

/** Nested folders in the workflow library: beside the table on a desktop, in the folder drawer on a phone. The table lists one workflow. */
export async function workflowFoldersJourney(page: Page, info: TestInfo, capture: Capture, registerCleanup: (cleanup: () => Promise<void>) => void) {
  const base = process.env.ELSA_WORKBENCH_URL!;
  async function api<T>(path: string, method = "GET", data?: unknown): Promise<T> {
    const response = await page.request.fetch(`${base}/design/${path.startsWith("activities/") ? "" : "workflows/"}${path}`, { method, data, timeout: 15_000 });
    const text = await response.text();
    expect(response.ok(), `${method} ${path}: ${response.status()} ${text}`).toBe(true);
    return text ? JSON.parse(text) as T : undefined as T;
  }
  type Folder = { id: string; revision: number };
  const suffix = `${info.project.name} ${Date.now()}`;
  const parentName = `Finance ${suffix}`, childName = `Invoices ${suffix}`;
  const parent = await api<Folder>("folders", "POST", { name: parentName });
  const child = await api<Folder>("folders", "POST", { name: childName, parentId: parent.id });
  const definitionIds: string[] = [];
  registerCleanup(async () => {
    for (const definitionId of definitionIds) {
      await api(`definitions/${definitionId}`, "DELETE");
      await api(`definitions/${definitionId}/permanent`, "DELETE");
    }
    for (const id of [child.id, parent.id]) {
      const { folder } = await api<{ folder: Folder }>(`folders/${id}`);
      await api(`folders/${id}?revision=${folder.revision}`, "DELETE");
    }
  });

  const workflowName = `Invoice approval ${suffix}`;
  async function activityVersion(type: string) {
    const { items } = await api<{ items: { definition: { activityTypeKey: string; headVersionId: string } }[] }>(`activities/definitions?search=${encodeURIComponent(type)}`);
    const match = items.find(item => item.definition.activityTypeKey === type);
    expect(match, `Activity ${type}`).toBeTruthy();
    return match!.definition.headVersionId;
  }
  // Only a workflow with a root activity can be saved as a version.
  const step = { nodeId: "step", activityVersionId: await activityVersion("Elsa.WriteLine"), inputs: [{ referenceKey: "text", value: { expressionType: "Literal", value: "Approved" } }], outputs: [] };
  const rootActivity = { nodeId: "root", activityVersionId: await activityVersion("Elsa.Sequence"), inputs: [], outputs: [],
    structure: { kind: "elsa.sequence.structure", schemaVersion: "1.0.0", payload: { activities: [step] } } };
  const created = await api<{ definition: { id: string }; draft: { id: string } }>("definitions", "POST", {
    name: workflowName, folderId: parent.id, initialState: { rootActivity, variables: [], inputs: [], outputs: [] }
  });
  definitionIds.push(created.definition.id);
  // A saved version beside the draft fills the Latest version column.
  await api(`drafts/${created.draft.id}/promote`, "POST", { operationKey: crypto.randomUUID() });

  await page.goto(`/workflows/definitions?folderId=${parent.id}`);
  const phone = page.viewportSize()!.width < 700;
  await page.mouse.move(0, 0);
  const table = page.getByRole("region", { name: "Workflow definitions table", exact: true });
  await expect(table.getByRole("row", { name: `Open workflow definition ${workflowName}`, exact: true })).toBeVisible();
  // On a desktop the whole table fits beside the sidebar and the folders. A phone scrolls it sideways.
  const expectTableFits = async () => {
    if (!phone) await expect.poll(() => table.evaluate(element => element.scrollWidth - element.clientWidth)).toBeLessThanOrEqual(1);
  };
  await expectTableFits();
  await capture(page, info, "folders-definitions-table");
  if (phone) await page.locator(".wf-folder-mobile-actions").getByRole("button", { name: "Folders", exact: true }).click();
  const folders = phone
    ? page.getByRole("dialog", { name: "Workflow folders", exact: true })
    : page.getByRole("complementary", { name: "Workflow folders", exact: true });
  const expand = folders.getByRole("button", { name: `Expand ${parentName}`, exact: true });
  await expect(expand).toBeVisible();
  await capture(page, info, "folders-collapsed");
  await expand.click();
  await expect(folders.locator(`[data-folder-id="${child.id}"]`)).toBeVisible();
  // The expander and Recycle bin are Studio buttons in a list of plain rows, so neither may bring a button's fill.
  await page.mouse.move(0, 0);
  await expect(folders.getByRole("button", { name: `Collapse ${parentName}`, exact: true })).toHaveCSS("background-color", "rgba(0, 0, 0, 0)");
  const recycleBin = folders.getByRole("button", { name: "Recycle bin", exact: true });
  await expect(recycleBin).toHaveCSS("background-color", "rgba(0, 0, 0, 0)");
  // Its icon and text start where those of the rows above do.
  const left = (row: typeof recycleBin) => row.locator("svg").first().evaluate(icon => Math.round(icon.getBoundingClientRect().x));
  expect(await left(recycleBin)).toBe(await left(folders.getByRole("treeitem", { name: "Unfiled", exact: true })));
  await capture(page, info, "folders-expanded");
  const deleted = page.waitForResponse(response => new URL(response.url()).searchParams.get("state")?.toLowerCase() === "deleted");
  await recycleBin.click();
  expect((await deleted).ok()).toBe(true);
  if (phone) await expect(folders).toBeHidden();
  else await expect(recycleBin).toHaveAttribute("aria-current", "page");
  await expect(page.getByRole("button", { name: "Refresh workflow definitions", exact: true })).toHaveText("Refresh");
  await page.mouse.move(0, 0);
  await capture(page, info, "folders-recycle-bin");

  // The same table in a minimal look, with the draft explanation open.
  const look = info.project.use.colorScheme === "dark" ? "builtin:graphite" : "builtin:porcelain";
  await page.addInitScript(theme => {
    localStorage.setItem("elsa-studio-theme", theme);
    localStorage.removeItem("elsa-studio-workspace-style");
    localStorage.removeItem("elsa-studio-color-scheme");
  }, look);
  await page.goto(`/workflows/definitions?folderId=${parent.id}`);
  await expect(page.locator("html")).toHaveAttribute("data-theme", look);
  await expect(page.locator("html")).toHaveAttribute("data-workspace-style", "minimal");
  await expect(table.getByRole("row", { name: `Open workflow definition ${workflowName}`, exact: true })).toBeVisible();
  if (!phone) {
    await table.locator(".wf-definition-draft-details > summary").click();
    await expect(table.locator(".wf-definition-draft-copy")).toBeVisible();
  }
  await expectTableFits();
  await page.mouse.move(0, 0);
  await capture(page, info, "folders-definitions-table-minimal");
}
