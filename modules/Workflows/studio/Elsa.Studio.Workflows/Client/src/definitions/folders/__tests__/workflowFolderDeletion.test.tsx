import { getNotifications } from "../../../shared/notifications";
import { describe, expect, it, vi } from "vitest";
import { button, click, definition, pagedDefinitionCapabilities, renderWorkflowRoute, response, waitForCondition, waitForText } from "../../__tests__/workflowDefinitionTestHelpers";

const folder = { id: "demo", parentId: null, name: "Demo", revision: "folder-1", normalizedName: "DEMO", createdAt: "", lastModifiedAt: "" };
function capabilities() {
  const manifest = pagedDefinitionCapabilities({ folders: true, queryOptions: true });
  manifest.capabilities[0].links.push(
    { rel: "workflow-organization", href: "design/workflows/definitions/{definitionId}/organization", templated: true },
    { rel: "workflow-tags", href: "design/workflows/tags" }, { rel: "workflow-views", href: "design/workflows/views" },
    { rel: "workflow-folder-deletion-preview", href: "custom/folders/{folderId}/preview", templated: true },
    { rel: "workflow-folder-delete", href: "custom/folders/{folderId}/remove", templated: true });
  return manifest;
}
function preview(revision = "preview-1", workflowCount = 2) {
  return { folder, parent: null, workflowCount, deletedWorkflowCount: 1, childFolderCount: 2, revision };
}

async function chooseDelete(container: ParentNode) {
  await waitForCondition(() => expect(button(container, "Actions for folder Demo")).not.toBeNull());
  await click(button(container, "Actions for folder Demo"));
  await click([...document.querySelectorAll("[role=menuitem]")].find(item => item.textContent === "Delete")!);
}

describe("workflow folder deletion", () => {
  it("moves the focus to the parent, which a folder from the address shows in the tree", async () => {
    const root = { ...folder, id: "root", name: "Root" };
    const parent = { ...folder, id: "parent", name: "Parent", parentId: root.id };
    const selected = { ...folder, parentId: parent.id };
    const fetchMock = vi.fn(async (input: RequestInfo | URL) => {
      const url = new URL(String(input));
      if (url.pathname.endsWith("/workflows/tags") || url.pathname.endsWith("/workflows/views")) return response({ items: [], permissions: { canManageFolders: true } });
      if (url.pathname.endsWith("/preview")) return response({ ...preview(), folder: selected, parent });
      if (url.pathname.endsWith("/remove")) return new Response(null, { status: 204 });
      if (url.pathname.endsWith("/folders/demo")) return response({ folder: selected, ancestors: [root, parent] });
      if (url.pathname.endsWith("/folders/parent")) return response({ folder: parent, ancestors: [root] });
      if (url.pathname.endsWith("/folders")) return response({ items: { root: [parent], parent: [] }[url.searchParams.get("parentId") ?? ""] ?? [root] });
      return response({ items: [] });
    });
    const { container } = await renderWorkflowRoute("/workflows/definitions?folderId=demo", fetchMock, capabilities());
    await chooseDelete(container);
    await waitForText(document.body, "2 active workflows");
    await click(button(document.body, "Delete folder"));
    await vi.waitFor(() => expect(getNotifications().notify).toHaveBeenCalledWith(expect.objectContaining({ level: "success", title: "Deleted folder Demo" })));
    await waitForCondition(() => expect(document.activeElement?.getAttribute("data-folder-id")).toBe("parent"));
  });

  it("stays in the folder that the user went to while the deletion ran", async () => {
    const finance = { ...folder, id: "finance", name: "Finance" };
    let finish!: () => void;
    const fetchMock = vi.fn(async (input: RequestInfo | URL) => {
      const url = new URL(String(input));
      if (url.pathname.endsWith("/workflows/tags") || url.pathname.endsWith("/workflows/views")) return response({ items: [], permissions: { canManageFolders: true } });
      if (url.pathname.endsWith("/preview")) return response(preview());
      if (url.pathname.endsWith("/remove")) return new Promise<Response>(resolve => { finish = () => resolve(new Response(null, { status: 204 })); });
      if (url.pathname.endsWith("/folders/demo")) return response({ folder, ancestors: [] });
      if (url.pathname.endsWith("/folders/finance")) return response({ folder: finance, ancestors: [] });
      return response({ items: url.pathname.endsWith("/folders") ? [folder, finance] : [] });
    });
    const { container } = await renderWorkflowRoute("/workflows/definitions?folderId=demo", fetchMock, capabilities());
    await chooseDelete(container);
    await waitForText(document.body, "2 active workflows");
    await click(button(document.body, "Delete folder"));
    await vi.waitFor(() => expect(finish).toBeDefined());
    window.history.replaceState({}, "", "/workflows/definitions?folderId=finance");
    window.dispatchEvent(new PopStateEvent("popstate"));
    finish();
    await vi.waitFor(() => expect(getNotifications().notify).toHaveBeenCalledWith(expect.objectContaining({ level: "success", title: "Deleted folder Demo" })));
    expect(new URLSearchParams(window.location.search).get("folderId")).toBe("finance");
  });

  it("preserves loaded promoted and unrelated expanded branches", async () => {
    const child = { ...folder, id: "child", name: "Child", parentId: folder.id };
    const grandchild = { ...folder, id: "grandchild", name: "Grandchild", parentId: child.id };
    const finance = { ...folder, id: "finance", name: "Finance" };
    const invoices = { ...folder, id: "invoices", name: "Invoices", parentId: finance.id };
    let removed = false;
    const fetchMock = vi.fn(async (input: RequestInfo | URL) => {
      const url = new URL(String(input));
      if (url.pathname.endsWith("/workflows/tags") || url.pathname.endsWith("/workflows/views")) return response({ items: [], permissions: { canManageFolders: true } });
      if (url.pathname.endsWith("/preview")) return response(preview());
      if (url.pathname.endsWith("/remove")) { removed = true; return new Response(null, { status: 204 }); }
      if (url.pathname.endsWith("/folders/demo")) return response({ folder, ancestors: [] });
      if (url.pathname.endsWith("/folders")) {
        const parentId = url.searchParams.get("parentId");
        return response({ items: parentId === "demo" ? [child] : parentId === "child" ? [grandchild] : parentId === "finance" ? [invoices] : removed ? [{ ...child, parentId: null }, finance] : [folder, finance] });
      }
      return response({ items: [] });
    });
    const { container } = await renderWorkflowRoute("/workflows/definitions?folderId=demo", fetchMock, capabilities());
    await waitForCondition(() => expect(button(container, "Expand Demo")).not.toBeNull());
    await click(button(container, "Expand Demo"));
    await waitForText(container, "Child");
    await click(button(container, "Expand Child"));
    await waitForText(container, "Grandchild");
    await click(button(container, "Expand Finance"));
    await waitForText(container, "Invoices");
    await chooseDelete(container);
    await waitForText(document.body, "2 active workflows");
    await click(button(document.body, "Delete folder"));
    await vi.waitFor(() => expect(getNotifications().notify).toHaveBeenCalledWith(expect.objectContaining({ level: "success", title: "Deleted folder Demo" })));
    expect(container.textContent).toContain("Grandchild");
    expect(container.textContent).toContain("Invoices");
    expect(button(container, "Collapse Child")).not.toBeNull();
    expect(button(container, "Collapse Finance")).not.toBeNull();
  });

  it.each([false, true])("previews all contents independently of browse filters and submits deleteWorkflows=%s", async deleteWorkflows => {
    const commits: unknown[] = [];
    const requests: URL[] = [];
    let removed = false;
    const fetchMock = vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = new URL(String(input)); requests.push(url);
      if (url.pathname.endsWith("/workflows/tags") || url.pathname.endsWith("/workflows/views")) return response({ items: [], permissions: { canManageFolders: true } });
      if (url.pathname.endsWith("/custom/folders/demo/preview")) return response(preview());
      if (url.pathname.endsWith("/custom/folders/demo/remove")) {
        commits.push(JSON.parse(String(init?.body))); removed = true;
        return new Response(null, { status: 204 });
      }
      if (url.pathname.endsWith("/folders/demo")) return response({ folder, ancestors: [] });
      if (url.pathname.endsWith("/folders")) return response({ items: removed ? [] : [folder] });
      if (url.pathname.endsWith("definition-pages")) return response({ items: [definition({ name: "Only visible result" })], totalCount: 1 });
      throw new Error(`Unexpected request ${url}`);
    });
    const { container } = await renderWorkflowRoute("/workflows/definitions?folderId=demo&search=visible&pageSize=1", fetchMock, capabilities());
    await waitForText(container, "Only visible result");
    await chooseDelete(container);
    await waitForText(document.body, "This folder contains 2 active workflows");
    expect(requests.find(url => url.pathname.endsWith("/preview"))?.search).toBe("");
    expect(document.body.textContent).toContain("They will be moved to Unfiled");
    expect(document.body.textContent).toContain("1 already deleted workflow");
    expect(document.body.textContent).toContain("2 subfolders will move to the top level");
    const checkbox = document.body.querySelector<HTMLInputElement>('.wf-folder-delete-choice input');
    expect(checkbox?.checked).toBe(false);
    if (deleteWorkflows) {
      await click(checkbox);
      expect(document.body.textContent).toContain("can be restored from the Recycle bin");
      expect(document.body.textContent).toContain("Published workflows will also be unpublished");
    }
    await click(button(document.body, deleteWorkflows ? "Delete folder and 2 workflows" : "Delete folder"));
    await waitForCondition(() => expect(commits).toHaveLength(1));
    expect(commits[0]).toEqual({ previewRevision: "preview-1", deleteWorkflows, operationKey: expect.any(String) });
    await vi.waitFor(() => expect(getNotifications().notify).toHaveBeenCalledWith(expect.objectContaining({ level: "success", title: "Deleted folder Demo" })));
    expect(document.querySelector('[role="dialog"]')).toBeNull();
    expect(new URLSearchParams(window.location.search).get("unfiled")).toBe("true");
  });

  it("requires a fresh preview and a new unchecked choice after a stale deletion", async () => {
    let previewCalls = 0; let commits = 0;
    const fetchMock = vi.fn(async (input: RequestInfo | URL) => {
      const url = new URL(String(input));
      if (url.pathname.endsWith("/workflows/tags") || url.pathname.endsWith("/workflows/views")) return response({ items: [], permissions: { canManageFolders: true } });
      if (url.pathname.endsWith("/preview")) return response(preview(`preview-${++previewCalls}`, previewCalls === 1 ? 2 : 3));
      if (url.pathname.endsWith("/remove")) { commits++; return response({ title: "Folder contents changed" }, 409); }
      if (url.pathname.endsWith("/folders/demo")) return response({ folder, ancestors: [] });
      if (url.pathname.endsWith("/folders")) return response({ items: [folder] });
      return response({ items: [] });
    });
    const { container } = await renderWorkflowRoute("/workflows/definitions?folderId=demo", fetchMock, capabilities());
    await chooseDelete(container);
    await waitForText(document.body, "2 active workflows");
    await click(document.body.querySelector('.wf-folder-delete-choice input'));
    await click(button(document.body, "Delete folder and 2 workflows"));
    await waitForText(document.body, "Reload the preview before confirming again");
    expect(commits).toBe(1);
    expect(button(document.body, "Delete folder")?.disabled).toBe(true);
    expect(document.body.querySelector('.wf-folder-delete-choice input')).toBeNull();
    await click(button(document.body, "Reload preview"));
    await waitForText(document.body, "3 active workflows");
    expect(document.body.querySelector<HTMLInputElement>('.wf-folder-delete-choice input')?.checked).toBe(false);
    expect(button(document.body, "Delete folder")?.disabled).toBe(false);
    await click(button(document.body, "Cancel"));
    expect(commits).toBe(1);
    await waitForCondition(() => expect(document.activeElement).toBe(button(container, "Actions for folder Demo")));
  });

  it("keeps deletion unavailable when preview is denied and allows cancellation", async () => {
    const fetchMock = vi.fn(async (input: RequestInfo | URL) => {
      const url = new URL(String(input));
      if (url.pathname.endsWith("/workflows/tags") || url.pathname.endsWith("/workflows/views")) return response({ items: [], permissions: { canManageFolders: true } });
      if (url.pathname.endsWith("/preview")) return response({ title: "Not permitted" }, 403);
      if (url.pathname.endsWith("/remove")) throw new Error("Deletion must remain unavailable");
      if (url.pathname.endsWith("/folders/demo")) return response({ folder, ancestors: [] });
      if (url.pathname.endsWith("/folders")) return response({ items: [folder] });
      return response({ items: [] });
    });
    const { container } = await renderWorkflowRoute("/workflows/definitions?folderId=demo", fetchMock, capabilities());
    await chooseDelete(container);
    await waitForText(document.body, "Couldn't inspect this folder");
    expect(button(document.body, "Delete folder")?.disabled).toBe(true);
    await click(button(document.body, "Cancel"));
    expect(document.body.querySelector('[role="dialog"]')).toBeNull();
  });
});
