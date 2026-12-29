import React from "react";
import { flushSync } from "react-dom";
import { createRoot, type Root } from "react-dom/client";
import { afterEach, beforeEach, expect, it, vi } from "vitest";
import { StudioHttpError, type StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import type { ActivityDefinitionVersionView } from "../../activity-definitions/activityDefinitionTypes";
import type { ActivityNode } from "../../workflow-model/workflowTypes";
import { planBlockPromotion } from "../blockPromotion";
import type { BlockPromotionHost } from "../BlockPromotionDialog";
import type { NativeBlockContext } from "../nativeBlocks";
import { context as promotionContext, descriptor } from "./blockPromotionFixtures";

const api = vi.hoisted(() => ({ createActivityDefinition: vi.fn(), getActivityDefinitionVersion: vi.fn() }));
vi.mock("../../activity-definitions/activityDesignApi", async original => ({ ...(await original<typeof import("../../activity-definitions/activityDesignApi")>()), ...api }));
// The ordinary publication review has its own suite; here it reports one exact applied outcome.
vi.mock("../../activity-definitions/ActivityDefinitionPublicationReview", () => ({
  ActivityDefinitionPublicationReview: ({ onPublished, draftId }: { onPublished(outcome: { definitionVersionId: string; version: string }): void; draftId: string }) =>
    <button type="button" onClick={() => onPublished({ definitionVersionId: "published-version", version: "1.0.0" })}>Publish {draftId}</button>
}));
const { BlockPromotionDialog } = await import("../BlockPromotionDialog");

let root: Root, container: HTMLDivElement, nativeContext: NativeBlockContext, host: BlockPromotionHost;
const endpoint = {} as StudioEndpointContext;
const onClose = vi.fn(), onReplaced = vi.fn();
const children = (node: ActivityNode) => node.structure!.payload.activities as ActivityNode[];

beforeEach(() => {
  const full = promotionContext();
  // The published version is not in the catalog until publication; the host's catalog refresh adds it.
  nativeContext = { document: full.document, catalog: full.catalog.filter(item => item.activityVersionId !== "published-version"), scope: full.scope,
    canEdit: true, referenceContext: full.referenceContext, sourceKey: full.sourceKey };
  host = { resourceKind: full.resourceKind, publicInputs: full.publicInputs, capabilities: full.capabilities, capabilitiesState: "ready",
    expressionBoundary: { revision: "none", allows: () => false },
    refreshCatalog: vi.fn(async () => {
      if (!nativeContext.catalog.some(item => item.activityVersionId === "published-version"))
        nativeContext = { ...nativeContext, catalog: [...nativeContext.catalog, descriptor("published-version", "Reusable.Reviewed")] };
      render();
    }),
    validate: vi.fn(async () => ({ state: "validated", messages: [] })), apply: vi.fn(), focusReplacement: vi.fn() };
  api.createActivityDefinition.mockReset().mockResolvedValue({
    definition: { definitionId: "definition-1", displayName: "Prepare shipment", activityTypeKey: "Reusable.Prepare", category: "Reusable activities", contentAuthority: "Design" },
    draft: { draftId: "draft-1", definitionId: "definition-1", revision: 1, status: "Draft", providerKey: "elsa.activity-graph", providerSchemaVersion: "2", updatedAt: "" }
  });
  api.getActivityDefinitionVersion.mockReset().mockImplementation(async () => publishedView());
  onClose.mockReset(); onReplaced.mockReset();
  container = document.createElement("div"); document.body.append(container); root = createRoot(container);
  render();
});
afterEach(() => { flushSync(() => root.unmount()); container.remove(); });

function render() {
  flushSync(() => root.render(<BlockPromotionDialog endpoint={endpoint} context={nativeContext} createPosition={{ x: 0, y: 0 }} host={host} blockNodeId="block" onClose={onClose} onReplaced={onReplaced} />));
}
function reviewed(name?: string) {
  const plan = planBlockPromotion({ ...promotionContext(), document: nativeContext.document }, "block", name);
  if (plan.status !== "ready") throw new Error(JSON.stringify(plan));
  return plan;
}
function publishedView(change: Partial<ActivityDefinitionVersionView> = {}, name?: string): ActivityDefinitionVersionView {
  const plan = reviewed(name);
  return { definition: { definitionId: "definition-1", activityTypeKey: "Reusable.Prepare", category: "Reusable activities", displayName: "Prepare shipment", contentAuthority: "Design" as never },
    versionId: "published-version", version: "1.0.0", lifecycle: "active", publishedAt: "", contract: structuredClone(plan.candidate.contract),
    provider: { providerKey: "elsa.activity-graph", schemaVersion: "2", manifestFingerprint: "x", payload: structuredClone(plan.candidate.provider.payload) }, ...change };
}
function button(label: string) {
  const item = [...globalThis.document.body.querySelectorAll<HTMLButtonElement>("button")].find(candidate => candidate.textContent === label);
  if (!item) throw new Error(`${label} in ${globalThis.document.body.textContent}`);
  return item;
}
const click = (label: string) => flushSync(() => button(label).click());
async function settle(times = 3) { for (let index = 0; index < times; index++) { await new Promise(resolve => setTimeout(resolve, 0)); flushSync(() => {}); } }
async function createAndPublish() {
  click("Create reusable activity draft"); await settle();
  click("Publish draft-1"); await settle();
}

it("reviews the proposed interface and changes nothing until an exact published version replaces the block", async () => {
  const before = JSON.stringify(nativeContext.document);
  expect(globalThis.document.body.textContent).toContain("1 input, 0 outputs and 1 outcome");
  expect(globalThis.document.body.textContent).toContain("Greeting");
  await createAndPublish();
  expect(api.createActivityDefinition).toHaveBeenCalledTimes(1);
  expect(api.createActivityDefinition.mock.calls[0][1]).toMatchObject({ displayName: "Prepare shipment", category: "Reusable activities", provider: { providerKey: "elsa.activity-graph" } });
  expect(host.apply).not.toHaveBeenCalled();
  expect(JSON.stringify(nativeContext.document)).toBe(before);

  expect(globalThis.document.body.textContent).toContain("Published version 1.0.0");
  click("Replace block with this version"); await settle(6);

  expect(host.refreshCatalog).toHaveBeenCalledTimes(1);
  expect(api.getActivityDefinitionVersion).toHaveBeenCalledWith(endpoint, "published-version");
  expect(host.validate).toHaveBeenCalledTimes(1);
  expect(host.apply).toHaveBeenCalledTimes(1);
  const [document, , selection] = vi.mocked(host.apply).mock.calls[0];
  expect(children(document.rootActivity)[0]).toMatchObject({ nodeId: "block", activityVersionId: "published-version", structure: null });
  expect(selection).toEqual(["block"]);
  expect(onReplaced.mock.calls[0][0]).toContain("Undo restores the block; the reusable activity stays published.");
  expect(onReplaced.mock.calls[0][1]).toBe("published-version");
});

it("moves focus to the replacement only when the successful review closes", async () => {
  onReplaced.mockImplementationOnce(() => {
    expect(host.focusReplacement).not.toHaveBeenCalled();
    flushSync(() => root.render(null));
  });
  await createAndPublish();
  click("Replace block with this version");

  await vi.waitFor(() => expect(host.focusReplacement).toHaveBeenCalledWith("block"), { timeout: 1_000 });
  expect(host.focusReplacement).toHaveBeenCalledTimes(1);
});

it("keeps the document when the server refuses to create the reusable activity", async () => {
  api.createActivityDefinition.mockRejectedValueOnce(new StudioHttpError(500, "Internal Server Error", null));
  click("Create reusable activity draft"); await settle();
  expect(globalThis.document.body.textContent).toContain("The reusable activity was not created. Your document has not changed.");
  expect(button("Create reusable activity draft").disabled).toBe(false);
  expect(host.apply).not.toHaveBeenCalled();
});

it("does not create again when the create outcome is unknown", async () => {
  api.createActivityDefinition.mockRejectedValueOnce(new TypeError("Failed to fetch"));
  click("Create reusable activity draft"); await settle();
  expect(globalThis.document.body.textContent).toContain("could not confirm whether the reusable activity was created");
  expect(button("Create reusable activity draft").disabled).toBe(true);
  expect(api.createActivityDefinition).toHaveBeenCalledTimes(1);
});

it.each([
  ["a different implementation", () => publishedView({ provider: { providerKey: "elsa.activity-graph", schemaVersion: "2", manifestFingerprint: "x", payload: { rootActivity: { nodeId: "other" } } } }), "implementation differs"],
  ["a retired version", () => publishedView({ lifecycle: "retired" }), "retired"]
])("refuses to replace with %s and keeps the block", async (_, view, reason) => {
  api.getActivityDefinitionVersion.mockImplementation(async () => view());
  await createAndPublish();
  click("Replace block with this version"); await settle(6);
  expect(globalThis.document.body.textContent).toContain("The block was not replaced.");
  expect(globalThis.document.body.textContent).toContain(reason);
  expect(host.validate).not.toHaveBeenCalled();
  expect(host.apply).not.toHaveBeenCalled();
});

it("refuses when the block changed after review", async () => {
  await createAndPublish();
  nativeContext = { ...nativeContext, document: { ...nativeContext.document, activityPresentation: [...nativeContext.document.activityPresentation, { nodeId: "inside", displayName: "Edited" }] } };
  render();
  expect(globalThis.document.body.textContent).toContain("The block changed after you created the reusable activity.");
  click("Replace block with this version"); await settle(6);
  expect(globalThis.document.body.textContent).toContain("Review the updated proposal before replacing it.");
  expect(host.apply).not.toHaveBeenCalled();
});

it("refuses when the owning resource does not accept the replacement", async () => {
  vi.mocked(host.validate).mockResolvedValueOnce({ state: "denied", messages: ["You no longer have permission to edit this workflow."] });
  await createAndPublish();
  click("Replace block with this version"); await settle(6);
  expect(globalThis.document.body.textContent).toContain("You no longer have permission to edit this workflow.");
  expect(host.apply).not.toHaveBeenCalled();
});

it("resumes with an exact published version chosen later", async () => {
  nativeContext = { ...nativeContext, catalog: [...nativeContext.catalog, { ...descriptor("published-version", "Reusable.Reviewed"), displayName: "Prepare shipment", activityDefinitionVersionId: "published-version" }] };
  render();
  flushSync(() => (globalThis.document.body.querySelectorAll<HTMLInputElement>("input[type=radio]")[1]).click());
  const select = globalThis.document.body.querySelector("select")!;
  flushSync(() => { select.value = "published-version"; select.dispatchEvent(new Event("change", { bubbles: true })); });
  click("Replace block with this version"); await settle(6);
  expect(api.createActivityDefinition).not.toHaveBeenCalled();
  expect(host.apply).toHaveBeenCalledTimes(1);
});

it("cancels without creating anything", () => {
  click("Cancel");
  expect(onClose).toHaveBeenCalledTimes(1);
  expect(api.createActivityDefinition).not.toHaveBeenCalled();
  expect(host.apply).not.toHaveBeenCalled();
});

it("keeps the dialog open while a create is in flight, so a late success is not lost", async () => {
  let finish!: (value: unknown) => void;
  api.createActivityDefinition.mockReturnValueOnce(new Promise(resolve => { finish = resolve; }));
  click("Create reusable activity draft"); await settle(1);
  expect(button("Cancel").disabled).toBe(true);
  window.dispatchEvent(new KeyboardEvent("keydown", { key: "Escape", bubbles: true })); await settle(1);
  expect(onClose).not.toHaveBeenCalled();
  finish({ definition: { definitionId: "definition-1", displayName: "Prepare shipment" }, draft: { draftId: "draft-1", definitionId: "definition-1", revision: 1 } }); await settle();
  expect(globalThis.document.body.textContent).toContain("Draft created");
  expect(button("Close").disabled).toBe(false);
});

it("shows where each input's value comes from and how many steps the block has", () => {
  expect(globalThis.document.body.textContent).toContain("1 step; 1 input");
  expect(globalThis.document.body.textContent).toContain("Greeting · String · from workflow input Greeting");
});

it("bounds the create request and treats a timeout as an unknown outcome that unlocks the dialog", async () => {
  api.createActivityDefinition.mockRejectedValueOnce(new DOMException("The operation timed out.", "TimeoutError"));
  click("Create reusable activity draft"); await settle();
  expect(api.createActivityDefinition.mock.calls[0][2]).toBeInstanceOf(AbortSignal);
  expect(globalThis.document.body.textContent).toContain("could not confirm whether the reusable activity was created");
  expect(button("Create reusable activity draft").disabled).toBe(true);
  expect(button("Cancel").disabled).toBe(false);
});

it("lets an unnamed block be named when replacing it with a published version", async () => {
  nativeContext = { ...nativeContext, document: { ...nativeContext.document, activityPresentation: nativeContext.document.activityPresentation.filter(item => item.nodeId !== "block") },
    catalog: [...nativeContext.catalog, { ...descriptor("published-version", "Reusable.Reviewed"), displayName: "Prepare shipment", activityDefinitionVersionId: "published-version" }] };
  flushSync(() => root.unmount()); root = createRoot(container); render();
  flushSync(() => (globalThis.document.body.querySelectorAll<HTMLInputElement>("input[type=radio]")[1]).click());
  expect(globalThis.document.body.textContent).toContain("Give the reusable activity a name");
  const input = globalThis.document.body.querySelector<HTMLInputElement>("input:not([type=radio])")!;
  flushSync(() => { Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, "value")!.set!.call(input, "Prepare shipment"); input.dispatchEvent(new Event("input", { bubbles: true })); });
  const select = globalThis.document.body.querySelector("select")!;
  flushSync(() => { select.value = "published-version"; select.dispatchEvent(new Event("change", { bubbles: true })); });
  api.getActivityDefinitionVersion.mockImplementation(async () => publishedView({}, "Prepare shipment"));
  click("Replace block with this version"); await settle(6);
  expect(host.apply).toHaveBeenCalledTimes(1);
});

it("refuses to replace after edit permission was lost following publication", async () => {
  await createAndPublish();
  nativeContext = { ...nativeContext, canEdit: false }; render();
  click("Replace block with this version"); await settle(6);
  expect(globalThis.document.body.textContent).toContain("Open an editable draft before promoting a block.");
  expect(host.validate).not.toHaveBeenCalled();
  expect(host.apply).not.toHaveBeenCalled();
});
