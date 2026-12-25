import { Activity } from "react";
import { flushSync } from "react-dom";
import { createRoot, type Root } from "react-dom/client";
import { afterEach, describe, expect, it, vi } from "vitest";
import { StudioHttpError, StudioWorkspaceTabProvider, type StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import { clearApiCapabilityCache } from "../../shared/capabilities";
import type { WorkflowTag } from "../../definitions/workflowOrganizationApi";
import { WorkflowTagPage } from "../WorkflowTagPage";
import { button, click, field, fill, select, waitForText } from "../../definitions/__tests__/workflowDefinitionTestHelpers";

let mounted: { root: Root; container: HTMLDivElement } | undefined;
afterEach(() => { if (mounted) { flushSync(() => mounted!.root.unmount()); mounted.container.remove(); mounted = undefined; } clearApiCapabilityCache(); });
const existing: WorkflowTag = { id: "tag-server", name: "Region", mode: "controlled", cardinality: "multiple", deprecated: false, revision: "revision-1", values: [{ id: "value-existing", name: "Europe" }] };
const capabilities = { capabilities: [{ id: "elsa.api.workflow-design", contractVersion: "1", links: [{ rel: "workflow-tags", href: "tags" }, { rel: "workflow-tag", href: "tags/{tagId}", templated: true }] }] };

async function render(tagId?: string) {
  const server = { tag: existing, canManage: true };
  const postJson = vi.fn(async (_path: string, _input: unknown) => existing);
  const putJson = vi.fn(async (_path: string, _input: unknown) => ({ ...existing, revision: "revision-2", values: [...existing.values, { id: "value-new", name: "Asia" }] }));
  const getJson = async (path: string) => path === "/tags/tag-server" ? server.tag
    : path.startsWith("/tags") ? { items: [], permissions: { canManageTags: server.canManage } } : capabilities;
  const context = { baseUrl: "https://catalog.test/", http: { postJson, putJson, getJson } } as unknown as StudioEndpointContext;
  const container = document.createElement("div"); document.body.appendChild(container);
  const root = createRoot(container); mounted = { root, container };
  const navigate = vi.fn();
  let visible = true;
  const setVisibility = (mode: "visible" | "hidden") => {
    visible = mode === "visible";
    flushSync(() => root.render(<StudioWorkspaceTabProvider value={{ id: "tags", active: visible, location: "/workflows/tags/new", isActive: () => visible, holdWork: () => () => {}, setTitle: () => undefined }}><Activity mode={mode}><WorkflowTagPage context={context} tagId={tagId} navigate={navigate} /></Activity></StudioWorkspaceTabProvider>));
  };
  setVisibility("visible");
  await waitForText(container, "Details");
  return { container, server, postJson, putJson, navigate, setVisibility };
}

describe("workflow tag changes", () => {
  it("sends empty IDs for new values so the server allocates their identities", async () => {
    const { container, postJson } = await render();
    await fill(field(container, "Name"), "Region");
    await select(field<HTMLSelectElement>(container, "Kind"), "controlled");
    await click(button(container, "Add value"));
    await fill(field(container, "Value 1"), "Europe");
    await click(button(container, "Save"));
    await vi.waitFor(() => expect(postJson).toHaveBeenCalledOnce());
    expect(postJson.mock.calls[0]).toEqual(["/tags", expect.objectContaining({ values: [{ id: "", name: "Europe", deprecated: false }] })]);
  });

  it("preserves known server IDs and leaves only newly added values unassigned", async () => {
    const { container, putJson } = await render("tag-server");
    await click(button(container, "Add value"));
    await fill(field(container, "Value 2"), "Asia");
    await click(button(container, "Save"));
    await vi.waitFor(() => expect(putJson).toHaveBeenCalledOnce());
    expect(putJson.mock.calls[0]).toEqual(["/tags/tag-server", expect.objectContaining({ revision: "revision-1", values: [{ id: "value-existing", name: "Europe" }, { id: "", name: "Asia", deprecated: false }] })]);
    // The value now has its server ID, so it can only be retired.
    await waitForText(container, "Retired");
    await vi.waitFor(() => expect(button(container, "Remove value 2")).toBeNull());
  });

  it("asks for the missing names and values before it sends anything", async () => {
    const { container, postJson } = await render();
    await select(field<HTMLSelectElement>(container, "Kind"), "controlled");
    await click(button(container, "Save"));
    await waitForText(container, "Enter a name.");
    await fill(field(container, "Name"), "Region");
    await click(button(container, "Save"));
    await waitForText(container, "Add at least one value.");
    await click(button(container, "Add value"));
    await click(button(container, "Save"));
    expect(field(container, "Value 1")?.getAttribute("aria-invalid")).toBe("true");
    await click(button(container, "Remove value 1"));
    expect(document.activeElement).toBe(button(container, "Add value"));
    expect(postJson).not.toHaveBeenCalled();
  });

  it("shows the other person's version after a conflict once the changes are discarded", async () => {
    const { container, server, putJson } = await render("tag-server");
    await fill(field(container, "Name"), "Mine");
    server.tag = { ...existing, name: "Theirs", revision: "revision-2" };
    putJson.mockRejectedValueOnce(new StudioHttpError(409, "This item changed."));
    await click(button(container, "Save"));
    await waitForText(container, "Somebody else changed this tag.");
    expect(field(container, "Name")?.value).toBe("Mine");
    await click(button(container, "Discard"));
    expect(field(container, "Name")?.value).toBe("Theirs");
  });

  it("shows the newest version on return to its tab after a change was typed and taken back", async () => {
    const { container, server, setVisibility } = await render("tag-server");
    await fill(field(container, "Name"), "Mine");
    await fill(field(container, "Name"), "Region");
    server.tag = { ...existing, name: "Theirs", revision: "revision-2" };
    setVisibility("hidden");
    setVisibility("visible");
    await vi.waitFor(() => expect(field(container, "Name")?.value).toBe("Theirs"));
  });

  it("can be loaded again after the user lost access during a change", async () => {
    const { container, server, setVisibility } = await render("tag-server");
    await fill(field(container, "Name"), "Mine");
    server.canManage = false;
    setVisibility("hidden");
    setVisibility("visible");
    await waitForText(container, "You don't have permission to manage tags.");
    expect(field(container, "Name")).toBeNull();
    server.canManage = true;
    await click(button(container, "Try again"));
    await vi.waitFor(() => expect(field(container, "Name")?.value).toBe("Region"));
  });

  it("finishes a pending creation in a hidden tab and navigates only when restored", async () => {
    const { container, postJson, navigate, setVisibility } = await render();
    let resolve!: (value: WorkflowTag) => void;
    postJson.mockImplementationOnce(() => new Promise<WorkflowTag>(done => { resolve = done; }));
    await fill(field(container, "Name"), "Region");
    await click(button(container, "Save"));
    await vi.waitFor(() => expect(postJson).toHaveBeenCalledOnce());
    setVisibility("hidden");
    await new Promise(done => setTimeout(done, 20));
    resolve(existing);
    await new Promise(done => setTimeout(done, 20));
    expect(navigate).not.toHaveBeenCalled();
    setVisibility("visible");
    await vi.waitFor(() => expect(navigate).toHaveBeenCalledOnce());
    expect(navigate).toHaveBeenCalledWith("/workflows/tags/tag-server");
  });
});
