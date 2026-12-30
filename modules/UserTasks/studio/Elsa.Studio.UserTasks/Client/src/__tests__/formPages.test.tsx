// @vitest-environment jsdom
import { Activity, type ReactNode } from "react";
import { flushSync } from "react-dom";
import { createRoot, type Root } from "react-dom/client";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { StudioHttpError, StudioWorkspaceTabProvider, reviewStudioNavigation, type ElsaStudioModuleApi } from "@elsa-workflows/studio-sdk";
import { FormEditorPage } from "../FormEditorPage";
import { FormsPage } from "../FormsPage";
import { basicProvider, type FormDefinition, type TaskField, type TaskForm } from "../taskApi";

vi.mock("@elsa-workflows/studio-code-editor", () => ({
  jsonLanguageAdapter: {},
  StudioCodeEditor: ({ document, onChange }: { document: { value: string }; onChange(next: { value: string }): void }) =>
    <textarea aria-label="Form JSON" value={document.value} onChange={event => onChange(event.target)} />
}));

let container: HTMLDivElement; let root: Root; let server: ReturnType<typeof createServer>;
beforeEach(() => { container = document.body.appendChild(document.createElement("div")); root = createRoot(container); server = createServer(); });
afterEach(async () => { await act(() => root.unmount()); container.remove(); });

async function act(action: () => unknown) {
  let result: unknown;
  flushSync(() => { result = action(); });
  await result;
  await new Promise(resolve => setTimeout(resolve, 0));
  // React renders the answer of a request with setImmediate under Node, which a zero timeout can overtake on a busy machine.
  await new Promise<void>(resolve => (globalThis as unknown as { setImmediate(callback: () => void): void }).setImmediate(resolve));
  flushSync(() => {});
}

const text = (key: string, label = key): TaskField => ({ key, label, kind: "text", required: false, readOnly: false });
const formOf = (id: string, name: string, fields: TaskField[] = [], version = "1"): TaskForm => ({ id, version, name, provider: basicProvider, fields });
const published = (form: TaskForm): FormDefinition => ({ tenantId: "tenant", id: form.id, latestPublished: { tenantId: "tenant", form, createdAt: "2026-11-20T00:00:00Z", createdBy: "alice" }, draft: null, revision: 0 });

/** Stores forms the way the User Tasks API does, and refuses a write that names an old revision. */
function createServer() {
  const definitions = new Map<string, FormDefinition>();
  const add = (definition: FormDefinition) => { definitions.set(definition.id, definition); return definition; };
  const identity = { userId: "alice", canRead: true, canAct: true, canManage: true, canManageForms: true, canReadForms: true };
  const get = vi.fn(async (path: string): Promise<unknown> => {
    const [, id, resource] = path.split("?")[0].match(/^\/forms\/([^/]+)(?:\/(.+))?$/) ?? [];
    if (path === "/identity") return identity;
    if (id === "definitions") return { items: [...definitions.values()], next: null };
    const definition = definitions.get(decodeURIComponent(id));
    if (!definition) throw new StudioHttpError(404, "The form was not found.");
    return resource === "versions" ? { items: definition.latestPublished ? [definition.latestPublished] : [], next: null } : definition;
  });
  const post = vi.fn(async (path: string, { form, revision }: { form?: TaskForm; revision: number }): Promise<unknown> => {
    const [, encodedId, operation] = path.match(/^\/forms\/([^/]+)\/(.+)$/)!;
    const id = decodeURIComponent(encodedId);
    const current = definitions.get(id);
    if ((current?.revision ?? 0) !== revision) throw new StudioHttpError(409, "The form changed.");
    const next: FormDefinition = { tenantId: "tenant", id, latestPublished: current?.latestPublished ?? null, draft: null, revision: revision + 1 };
    if (operation === "delete") { definitions.delete(id); return next; }
    if (operation === "publish") next.latestPublished = published({ ...form!, version: String(Number(current?.latestPublished?.form.version ?? 0) + 1) }).latestPublished;
    if (operation === "draft") next.draft = { tenantId: "tenant", id, form: form!, revision: next.revision, updatedAt: "2026-11-20T00:00:00Z", updatedBy: "alice" };
    add(next);
    return operation === "publish" ? next.latestPublished : next;
  });
  const confirm = vi.fn(async (_input: { title: string }) => true);
  const notify = vi.fn();
  const links = [{ rel: "identity", href: "identity" }, { rel: "form-definitions", href: "forms/definitions" }, { rel: "form-definition", href: "forms/{id}/definition" }, { rel: "form-history", href: "forms/{id}/versions" },
    ...["draft", "discard", "publish", "delete"].map(operation => ({ rel: { draft: "save-form-draft", discard: "discard-form-draft", publish: "publish-form", delete: "delete-form" }[operation]!, href: `forms/{id}/${operation}` }))];
  const api = {
    backend: { baseUrl: "https://elsa.test", http: { getJson: get, postJson: post } }, dialogs: { confirm }, notifications: { notify },
    backendSession: { capabilities: { capabilities: [{ id: "elsa.api.user-tasks", contractVersion: "1", links }] } }
  } as unknown as ElsaStudioModuleApi;
  return { api, add, definitions, identity, get, post, confirm, notify, navigate: vi.fn() };
}

const render = (page: ReactNode) => act(() => root.render(<QueryClientProvider client={new QueryClient()}>{page}</QueryClientProvider>));
const buttons = () => [...document.querySelectorAll<HTMLElement>("button, [role=menuitem], [role=tab]")];
const nameOf = (element: HTMLElement) => element.getAttribute("aria-label") ?? element.textContent;
const button = (name: string) => buttons().find(item => nameOf(item) === name) as HTMLButtonElement | undefined;
async function click(name: string) {
  await vi.waitFor(() => expect(button(name), `button ${name}`).toBeTruthy());
  await act(() => button(name)!.click());
}
type Control = HTMLInputElement | HTMLTextAreaElement | HTMLSelectElement;
const field = (label: string) => [...document.querySelectorAll("label")].find(item => item.textContent?.startsWith(label))?.control as Control | undefined;
async function enter(control: Control, value: string) {
  await act(() => {
    Object.getOwnPropertyDescriptor(Object.getPrototypeOf(control), "value")!.set!.call(control, value);
    control.dispatchEvent(new Event(control instanceof HTMLSelectElement ? "change" : "input", { bubbles: true }));
  });
}
const requests = (operation: string) => server.post.mock.calls.filter(([path]) => path.endsWith(`/${operation}`)).map(([, body]) => body);

describe("the list of task forms", () => {
  const rows = () => [...container.querySelectorAll("tbody tr")].map(row => row.textContent);
  const open = async () => {
    await render(<FormsPage api={server.api} navigate={server.navigate} />);
    await vi.waitFor(() => expect(button("New form")).toBeTruthy());
  };

  it("shows the live version and whether there is a draft", async () => {
    server.add(published(formOf("purchase", "Purchase", [], "2")));
    server.add({ ...published(formOf("expense", "Expense")), latestPublished: null, draft: { tenantId: "tenant", id: "expense", form: formOf("expense", "Expense"), revision: 1, updatedAt: "2026-11-20T00:00:00Z", updatedBy: "alice" } });
    await open();
    expect(rows()[0]).toContain("Purchasepurchase2Published");
    expect(rows()[1]).toContain("ExpenseexpenseNoneDraft");
  });

  it("removes a deleted form at once, also when the refresh fails", async () => {
    server.add(published(formOf("purchase", "Purchase")));
    await open();
    await click("Actions for Purchase");
    server.get.mockRejectedValue(new Error("Offline"));
    await click("Delete");
    expect(server.confirm).toHaveBeenCalledOnce();
    expect(rows().join()).not.toContain("Purchase");
  });

  it("creates the form on the server before it opens the editor", async () => {
    await open();
    await click("New form");
    await enter(field("Name")!, "Purchase Request (EU)");
    expect(field("Form ID")!.value).toBe("purchase-request-eu");
    await click("Create");
    expect(requests("draft")).toEqual([{ revision: 0, form: formOf("purchase-request-eu", "Purchase Request (EU)") }]);
    expect(server.navigate).toHaveBeenCalledWith("/user-tasks/forms/purchase-request-eu");
  });

  it("can't be cancelled while the form is being created", async () => {
    await open();
    await click("New form");
    await enter(field("Name")!, "Purchase");
    let finish!: () => void;
    const store = server.post.getMockImplementation()!;
    server.post.mockImplementationOnce(async (path, body) => { await new Promise<void>(resolve => { finish = resolve; }); return store(path, body); });
    await click("Create");
    expect(button("Cancel")!.disabled).toBe(true);
    expect(button("Close dialog")!.disabled).toBe(true);
    await act(() => finish());
    expect(server.navigate).toHaveBeenCalledWith("/user-tasks/forms/purchase");
  });

  it("asks for another ID when the ID is taken", async () => {
    server.add(published(formOf("purchase", "Purchase")));
    await open();
    await click("New form");
    await enter(field("Name")!, "Purchase");
    await click("Create");
    expect(server.post).not.toHaveBeenCalled();
    expect(field("Form ID")!.getAttribute("aria-invalid")).toBe("true");
    await enter(field("Name")!, "Purchase 2");
    expect(field("Form ID")!.getAttribute("aria-invalid")).not.toBe("true");
    await click("Create");
    expect(server.navigate).toHaveBeenCalledWith("/user-tasks/forms/purchase-2");
  });
});

describe("the form editor", () => {
  const editor = () => <FormEditorPage api={server.api} id="purchase" navigate={server.navigate} />;
  const open = async (fields: TaskField[] = [text("Note")]) => {
    server.add(published(formOf("purchase", "Purchase", fields)));
    await render(editor());
    await vi.waitFor(() => expect(field("Name")).toBeTruthy());
  };
  const order = () => [...container.querySelectorAll(".user-task-designer__select-field")].map(item => nameOf(item as HTMLElement)!.replace("Select ", ""));
  const selected = () => container.querySelector(".user-task-designer__select-field[aria-pressed=true]")?.getAttribute("aria-label");
  const turnOffAutosave = async () => { await click("More form actions"); await act(() => document.querySelector<HTMLElement>("[role=menuitemcheckbox]")!.click()); };

  it("saves by itself after an edit, and not before", async () => {
    await open();
    expect(server.post).not.toHaveBeenCalled();
    await enter(field("Name")!, "Purchase approval");
    await vi.waitFor(() => expect(requests("draft")).toMatchObject([{ revision: 0, form: { name: "Purchase approval" } }]), 3000);
    await vi.waitFor(() => expect(container.querySelector("header")!.textContent).toContain("DraftVersion 1 is liveSaved"));
  });

  it("saves an edit that is made during a save on top of that save", async () => {
    await open();
    await turnOffAutosave();
    let finish!: () => void;
    const store = server.post.getMockImplementation()!;
    server.post.mockImplementationOnce(async (path, body) => { await new Promise<void>(resolve => { finish = resolve; }); return store(path, body); });
    await enter(field("Name")!, "First");
    await click("Save");
    await enter(field("Name")!, "Second");
    await act(() => finish());
    await vi.waitFor(() => expect(requests("draft")).toMatchObject([{ revision: 0, form: { name: "First" } }, { revision: 1, form: { name: "Second" } }]));
  });

  it("keeps the edits when a save fails, until the user tries again", async () => {
    await open();
    server.post.mockRejectedValueOnce(new StudioHttpError(503, "The server is not reachable."));
    await turnOffAutosave();
    await enter(field("Name")!, "Purchase approval");
    await click("Save");
    expect(container.querySelector("[role=alert]")!.textContent).toContain("The server is not reachable.");
    button("Try again")!.focus();
    await click("Try again");
    expect(container.querySelector("[role=alert]")).toBeNull();
    expect(server.definitions.get("purchase")!.draft!.form!.name).toBe("Purchase approval");
    await vi.waitFor(() => expect(container.contains(document.activeElement)).toBe(true));
  });

  it("offers the other user's version after a conflict", async () => {
    await open();
    await turnOffAutosave();
    server.add({ ...published(formOf("purchase", "Changed elsewhere")), revision: 5 });
    await enter(field("Name")!, "Purchase approval");
    await click("Save");
    expect(field("Name")!.value).toBe("Purchase approval");
    await click("Reload");
    await vi.waitFor(() => expect(field("Name")?.value).toBe("Changed elsewhere"));
    await click("More form actions");
    expect(document.querySelector("[role=menuitemcheckbox]")!.getAttribute("aria-checked")).toBe("false");
  });

  it.each(["Publish", "Discard draft"])("offers the other user's version when %s meets a conflict", async action => {
    const draft = formOf("purchase", "Draft name");
    server.add({ ...published(formOf("purchase", "Purchase")), revision: 1, draft: { tenantId: "tenant", id: "purchase", form: draft, revision: 1, updatedAt: "2026-11-20T00:00:00Z", updatedBy: "alice" } });
    await render(editor());
    await vi.waitFor(() => expect(field("Name")).toBeTruthy());
    server.add({ ...published(formOf("purchase", "Changed elsewhere")), revision: 5 });
    if (action !== "Publish") await click("More form actions");
    await click(action);
    expect(container.querySelectorAll("[role=alert]")).toHaveLength(1);
    await click("Reload");
    await vi.waitFor(() => expect(field("Name")?.value).toBe("Changed elsewhere"));
  });

  it("keeps the edits and says why when the form could not be published", async () => {
    await open();
    await turnOffAutosave();
    await enter(field("Name")!, "Purchase approval");
    server.post.mockRejectedValueOnce(new StudioHttpError(503, "The server is not reachable."));
    await click("Publish");
    expect(container.querySelector("[role=alert]")!.textContent).toContain("The form could not be published. The server is not reachable.");
    expect(field("Name")!.value).toBe("Purchase approval");
    await click("Publish");
    expect(container.querySelector("[role=alert]")).toBeNull();
    expect(server.definitions.get("purchase")!.latestPublished!.form.name).toBe("Purchase approval");
  });

  it("forgets a failed save when the user undoes the edit", async () => {
    await open();
    await turnOffAutosave();
    await enter(field("Name")!, "Purchase approval");
    server.post.mockRejectedValueOnce(new StudioHttpError(503, "The server is not reachable."));
    await click("Save");
    expect(container.querySelector("[role=alert]")).toBeTruthy();
    await enter(field("Name")!, "Purchase");
    expect(container.querySelector("[role=alert]")).toBeNull();
  });

  it("does not report a failed save of an edit that the user undid meanwhile", async () => {
    await open();
    await turnOffAutosave();
    await enter(field("Name")!, "Purchase approval");
    let fail!: () => void;
    server.post.mockImplementationOnce(() => new Promise((_, reject) => { fail = () => reject(new StudioHttpError(503, "The server is not reachable.")); }));
    await click("Save");
    await enter(field("Name")!, "Purchase");
    await act(() => fail());
    expect(container.querySelector("header")!.textContent).not.toContain("Not saved");
    expect(container.querySelector("[role=alert]")).toBeNull();
  });

  it("publishes the form without what the user tried in the preview, and only when it changed", async () => {
    await open();
    await click("Publish");
    expect(server.post).not.toHaveBeenCalled();
    await enter(field("Name")!, "Purchase order");
    await click("Preview");
    await enter(container.querySelector<HTMLInputElement>("[aria-label='Recipient preview'] input")!, "preview only");
    await click("Publish");
    expect(requests("publish")).toEqual([{ revision: 0, form: formOf("purchase", "Purchase order", [text("Note")]) }]);
    expect(server.notify).toHaveBeenCalledWith(expect.objectContaining({ title: "Form published" }));
    expect(container.querySelector("header")!.textContent).toContain("Version 2 is live");
  });

  it("shows what to correct instead of publishing", async () => {
    await open([text("Note"), { ...text(" "), label: "Amount" }]);
    await click("Publish");
    expect(server.post).not.toHaveBeenCalled();
    await click("Amount: Field key is required.");
    expect(selected()).toBe("Select Amount");
  });

  it("does not publish source that is not applied", async () => {
    await open();
    await click("Source");
    await enter(container.querySelector<HTMLTextAreaElement>("[aria-label='Form JSON']")!, JSON.stringify(formOf("purchase", "From source", [text("Note"), text("Amount")])));
    await click("Publish");
    expect(server.post).not.toHaveBeenCalled();
    await click("Apply");
    await click("Publish");
    expect(requests("publish")).toMatchObject([{ form: { name: "From source", fields: [{ key: "Note" }, { key: "Amount" }] } }]);
  });

  it("returns to the published version when its draft is discarded", async () => {
    await open();
    await turnOffAutosave();
    await enter(field("Name")!, "Draft name");
    await click("Save");
    await click("More form actions");
    await click("Discard draft");
    await vi.waitFor(() => expect(field("Name")!.value).toBe("Purchase"));
    expect(server.navigate).not.toHaveBeenCalled();
  });

  it("leaves a form that has nothing left after its draft is discarded", async () => {
    server.add({ tenantId: "tenant", id: "purchase", latestPublished: null, draft: { tenantId: "tenant", id: "purchase", form: formOf("purchase", "Purchase"), revision: 1, updatedAt: "2026-11-20T00:00:00Z", updatedBy: "alice" }, revision: 1 });
    await render(editor());
    await click("More form actions");
    await click("Discard draft");
    expect(server.navigate).toHaveBeenCalledWith("/user-tasks/forms");
  });

  it("saves the last edit when the user leaves, and asks only when that fails", async () => {
    await open();
    await enter(field("Name")!, "Last edit");
    expect(await reviewStudioNavigation("/user-tasks/forms/purchase", "/user-tasks/forms")).toBe(true);
    expect(server.definitions.get("purchase")!.draft!.form!.name).toBe("Last edit");
    expect(server.confirm).not.toHaveBeenCalled();
    await enter(field("Name")!, "Lost edit");
    server.post.mockRejectedValue(new StudioHttpError(503, "The server is not reachable."));
    server.confirm.mockResolvedValue(false);
    expect(await reviewStudioNavigation("/user-tasks/forms/purchase", "/user-tasks/forms")).toBe(false);
    expect(server.confirm).toHaveBeenCalledOnce();
  });

  it("asks before leaving when nothing saves the edits by itself", async () => {
    await open();
    await turnOffAutosave();
    await enter(field("Name")!, "Last edit");
    server.confirm.mockResolvedValue(false);
    expect(await reviewStudioNavigation("/user-tasks/forms/purchase", "/user-tasks/forms")).toBe(false);
    expect(server.confirm).toHaveBeenCalledOnce();
    expect(server.post).not.toHaveBeenCalled();
  });

  it("asks before leaving when an edit and unapplied source wait at the same time", async () => {
    await open();
    await enter(field("Name")!, "Last edit");
    await click("Source");
    await enter(container.querySelector<HTMLTextAreaElement>("[aria-label='Form JSON']")!, "{");
    expect(await reviewStudioNavigation("/user-tasks/forms/purchase", "/user-tasks/forms")).toBe(true);
    expect(server.confirm).toHaveBeenCalledOnce();
  });

  it("only shows the form to a user who may not change it", async () => {
    server.identity.canManageForms = false;
    await open();
    expect(field("Name")!.disabled).toBe(true);
    expect(button("Publish")).toBeUndefined();
    expect(button("More form actions")).toBeUndefined();
  });

  it("gives every added and duplicated field its own key", async () => {
    await open([]);
    for (const control of ["Text input", "Long text", "Number", "Yes / no", "Date", "Choice", "Text input"]) await click(control);
    await click("Duplicate Text field 2");
    await click("Publish");
    const { fields } = requests("publish")[0].form!;
    expect(fields.map(item => item.kind)).toEqual(["text", "multiline", "number", "boolean", "date", "choice", "text", "text"]);
    expect(new Set(fields.map(item => item.key)).size).toBe(8);
  });

  it("keeps the selection when a field moves, and selects its neighbour when it is removed", async () => {
    await open([text("Alpha"), text("Bravo"), text("Charlie")]);
    await click("Select Bravo");
    await click("Move Bravo up");
    expect(order()).toEqual(["Bravo", "Alpha", "Charlie"]);
    expect(selected()).toBe("Select Bravo");
    await click("Remove Bravo");
    expect(selected()).toBe("Select Alpha");
    await click("Remove Alpha");
    await click("Remove Charlie");
    await vi.waitFor(() => expect(document.activeElement).toBe(document.querySelector(".user-task-designer__empty")));
  });

  it("stops at 100 fields", async () => {
    await open(Array.from({ length: 100 }, (_, index) => text(`Field ${index + 1}`)));
    expect(button("Text input")!.disabled).toBe(true);
    expect(button("Duplicate Field 1")!.disabled).toBe(true);
  });

  it("drops the settings that another field type does not have", async () => {
    await open([{ ...text("Terms"), kind: "boolean", mustBeTrue: true, presentation: { display: "radio", trueLabel: "Agree" } }]);
    await click("Select Terms");
    await enter(field("Type")!, "text");
    await click("Publish");
    expect(requests("publish")[0].form!.fields).toEqual([text("Terms")]);
  });

  describe("in a workspace tab", () => {
    const show = async (visible: boolean) => {
      await act(() => root.render(<QueryClientProvider client={new QueryClient()}><Activity mode={visible ? "visible" : "hidden"}>
        <StudioWorkspaceTabProvider value={{ id: "form", active: visible, location: "/user-tasks/forms/purchase", isActive: () => visible, holdWork: () => () => {}, setTitle() {} }}>{editor()}</StudioWorkspaceTabProvider>
      </Activity></QueryClientProvider>));
    };

    it("saves and keeps its edits while it is in the background", async () => {
      server.add(published(formOf("purchase", "Purchase")));
      await show(true);
      await vi.waitFor(() => expect(field("Name")).toBeTruthy());
      await enter(field("Name")!, "Purchase approval");
      await show(false);
      await vi.waitFor(() => expect(requests("draft")).toMatchObject([{ form: { name: "Purchase approval" } }]), 3000);
      server.get.mockRejectedValue(new Error("Offline"));
      await show(true);
      expect(field("Name")!.value).toBe("Purchase approval");
    });

    it("waits with leaving a discarded form until the user returns", async () => {
      server.add({ tenantId: "tenant", id: "purchase", latestPublished: null, draft: { tenantId: "tenant", id: "purchase", form: formOf("purchase", "Purchase"), revision: 1, updatedAt: "2026-11-20T00:00:00Z", updatedBy: "alice" }, revision: 1 });
      await show(true);
      let finish!: () => void;
      const store = server.post.getMockImplementation()!;
      server.post.mockImplementationOnce(async (path, body) => { await new Promise<void>(resolve => { finish = resolve; }); return store(path, body); });
      await click("More form actions");
      await click("Discard draft");
      await show(false);
      await act(() => finish());
      expect(server.navigate).not.toHaveBeenCalled();
      await show(true);
      await vi.waitFor(() => expect(server.navigate).toHaveBeenCalledWith("/user-tasks/forms"));
    });

    it("loads again on return when the first load failed", async () => {
      server.add(published(formOf("purchase", "Purchase")));
      server.get.mockRejectedValueOnce(new Error("Offline"));
      await show(true);
      await vi.waitFor(() => expect(container.textContent).toContain("The form could not be loaded"));
      await show(false);
      await show(true);
      await vi.waitFor(() => expect(field("Name")?.value).toBe("Purchase"));
    });

    it("says nothing about a publication that ends in the background", async () => {
      server.add(published(formOf("purchase", "Purchase")));
      await show(true);
      await enter(field("Name")!, "Purchase order");
      let finish!: () => void;
      const store = server.post.getMockImplementation()!;
      server.post.mockImplementationOnce(async (path, body) => { await new Promise<void>(resolve => { finish = resolve; }); return store(path, body); });
      await click("Publish");
      await show(false);
      await act(() => finish());
      await show(true);
      await vi.waitFor(() => expect(container.querySelector("header")!.textContent).toContain("Version 2 is live"));
      expect(server.notify).not.toHaveBeenCalled();
    });
  });
});
