import { expect, type Page, type TestInfo } from "@playwright/test";

type Capture = (page: Page, info: TestInfo, name: string) => Promise<void>;

/** Organizes one workflow with nested folders, a tag, a favorite and a saved view, then deletes and restores it. */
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
  await api(`drafts/${created.draft.id}/promote`, "POST", { operationKey: crypto.randomUUID() });

  const tagName = `Approval ${suffix}`, viewName = `Approvals ${suffix}`;
  registerCleanup(async () => {
    const { items: tags } = await api<{ items: { id: string; name: string; revision: string }[] }>(`tags?search=${encodeURIComponent(tagName)}`);
    // Tags can only be retired.
    for (const { id, ...tag } of tags) await api(`tags/${id}`, "PUT", { ...tag, deprecated: true });
    const { items: views } = await api<{ items: { id: string; name: string; revision: string }[] }>("views");
    for (const view of views.filter(view => view.name === viewName)) await api(`views/${view.id}?revision=${view.revision}`, "DELETE");
  });

  await page.goto(`/workflows/definitions?folderId=${parent.id}`);
  const table = page.getByRole("table", { name: "Workflow definitions", exact: true });
  const row = table.getByRole("row").filter({ has: page.getByRole("link", { name: workflowName, exact: true }) });
  const menuButton = row.getByRole("button", { name: `Actions for ${workflowName}`, exact: true });
  const openMenu = async (item: string) => {
    await menuButton.click();
    await page.getByRole("menuitem", { name: item, exact: true }).click();
  };
  const views = page.getByRole("tablist", { name: "Workflows views", exact: true });
  const organize = page.getByRole("complementary", { name: "Organize", exact: true });
  const folders = organize.getByRole("region", { name: "Folders", exact: true });
  const toggle = organize.getByRole("button", { name: /^Organize: / });
  const showFolders = async () => { if (await toggle.isVisible()) await toggle.click(); };
  const expectFits = () => expect.poll(() => page.evaluate(() => document.documentElement.scrollWidth - innerWidth)).toBeLessThanOrEqual(0);

  await expect(row).toContainText("not published");
  await expectFits();
  await page.mouse.move(0, 0);
  await capture(page, info, "definitions-list");

  await showFolders();
  await folders.getByRole("button", { name: `Expand ${parentName}`, exact: true }).click();
  await expect(folders.locator(`[data-folder-id="${child.id}"]`)).toBeVisible();
  await page.mouse.move(0, 0);
  await capture(page, info, "definitions-folders");

  await openMenu("Move to folder");
  const move = page.getByRole("dialog", { name: "Move workflow definitions", exact: true });
  await move.getByRole("button", { name: `Expand ${parentName}`, exact: true }).click();
  await move.getByRole("radio", { name: childName, exact: true }).check();
  await capture(page, info, "definitions-move");
  await move.getByRole("button", { name: "Move", exact: true }).click();
  await expect(row).toHaveCount(0);
  // The workflow left the folder that the list shows, so the keyboard goes to the list.
  await expect(page.getByRole("tabpanel", { name: "All", exact: true })).toBeFocused();
  await folders.locator(`[data-folder-id="${child.id}"]`).click();
  await expect(row).toBeVisible();

  await openMenu("Edit tags");
  const tags = page.getByRole("dialog", { name: `Tags for ${workflowName}`, exact: true });
  await tags.getByRole("combobox", { name: "Tags", exact: true }).fill(tagName);
  await tags.getByRole("option", { name: `Create “${tagName}”`, exact: true }).click();
  await tags.getByRole("button", { name: "Save tags", exact: true }).click();
  await expect(tags).toBeHidden();
  await expect(menuButton).toBeFocused();
  await openMenu("Add to favorites");
  await expect(row.getByRole("img", { name: "Favorite", exact: true })).toBeVisible();

  await page.getByRole("button", { name: "Columns", exact: true }).click();
  await page.getByRole("menuitemcheckbox", { name: "Tags", exact: true }).click();
  await page.getByRole("menuitemcheckbox", { name: "Folder", exact: true }).click();
  await page.keyboard.press("Escape");
  await expect(row).toContainText(tagName);
  await expect(row).toContainText(childName);
  await views.getByRole("tab", { name: "Favorites", exact: true }).click();
  await page.getByRole("button", { name: "Save view", exact: true }).click();
  const save = page.getByRole("dialog", { name: "Save view", exact: true });
  await save.getByRole("textbox", { name: "Name", exact: true }).fill(viewName);
  await save.getByRole("button", { name: "Save as new view", exact: true }).click();
  await expect(save).toBeHidden();
  await expectFits();
  await page.mouse.move(0, 0);
  await capture(page, info, "definitions-organized");

  await page.goto("/workflows/definitions");
  await page.getByRole("button", { name: "Views: Default", exact: true }).click();
  await page.getByRole("menuitemradio", { name: viewName, exact: true }).click();
  await expect(row).toContainText(tagName);

  await openMenu("Delete");
  await page.getByRole("button", { name: "Delete", exact: true }).click();
  await expect(row).toHaveCount(0);
  await views.getByRole("tab", { name: "Recycle bin", exact: true }).click();
  await expect(row).toContainText("Deleted");
  await expectFits();
  await page.mouse.move(0, 0);
  await capture(page, info, "definitions-recycle-bin");
  await openMenu("Restore");
  await expect(row).toHaveCount(0);
  await views.getByRole("tab", { name: "All", exact: true }).click();
  await expect(row).toBeVisible();

  await showFolders();
  await folders.getByRole("button", { name: `Actions for folder ${childName}`, exact: true }).click();
  await page.getByRole("menuitem", { name: "Delete", exact: true }).click();
  const deletion = page.getByRole("dialog", { name: `Delete folder “${childName}”?`, exact: true });
  await deletion.getByRole("checkbox").check();
  await expect(deletion).toContainText("Published workflows will also be unpublished");
  await capture(page, info, "folder-delete-with-workflows");
  await deletion.getByRole("button", { name: "Cancel", exact: true }).click();
}
