import React from "react";
import { flushSync } from "react-dom";
import { createRoot } from "react-dom/client";
import { afterEach, expect, it, vi } from "vitest";
import type { StudioActivityDefinitionImplementationEditorContribution, StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import type { CreateActivityDefinitionRequest } from "../activityDefinitionTypes";
import type { ActivityCatalogItem } from "../../workflow-model/workflowTypes";
import { ActivityDefinitionCreateDialog } from "../ActivityDefinitionCreateDialog";
import { flowchartActivity } from "../../__tests__/fixtures/workflowCatalog";
import { testApi } from "../../__tests__/routeRenderingHelpers";

const api = vi.hoisted(() => ({
  catalog: { activities: [] as ActivityCatalogItem[] },
  capabilities: {
    contractSchemaVersions: [1],
    providers: [{ providerKey: "elsa.activity-graph", displayName: "Activity Graph", requiredOutcomes: [],
      manifestSchemas: [{ schemaVersion: "2", isAuthorable: true, migratableFromSchemaVersions: [] }] }]
  },
  create: vi.fn<(context: StudioEndpointContext, request: CreateActivityDefinitionRequest) => Promise<unknown>>(async () => ({}))
}));
vi.mock("../activityDesignApi", () => ({
  useActivityAuthoringCapabilities: () => ({ data: api.capabilities }),
  useWorkflowActivities: () => ({ data: api.catalog }),
  createActivityDefinition: api.create
}));
const contribution: StudioActivityDefinitionImplementationEditorContribution = {
  id: "graph", providerKey: "elsa.activity-graph", providerSchemaVersion: "2",
  createInitialImplementation: () => ({ providerKey: "elsa.activity-graph", providerSchemaVersion: "2", payload: { rootActivity: null, outcomeMappings: [] }, layout: [] }),
  component: () => null
};
let unmount: (() => void) | undefined;
afterEach(() => { unmount?.(); unmount = undefined; api.create.mockClear(); });

it.each([false, true])("selects and submits Sequence when Flowchart is missing or unavailable (%s)", async unavailableFlowchart => {
  const sequence = { ...flowchartActivity(), activityVersionId: "sequence-v1", activityTypeKey: "Elsa.Activities.Sequence", displayName: "Sequence",
    authoringTemplate: { ...flowchartActivity().authoringTemplate!, activityVersionId: "sequence-v1", structure: { kind: "elsa.sequence.structure", schemaVersion: "1.0.0", payload: { activities: [] } } } };
  api.catalog = { activities: [...(unavailableFlowchart ? [{ ...flowchartActivity(), available: false }] : []), sequence] };
  const container = document.createElement("div");
  document.body.append(container);
  const root = createRoot(container);
  unmount = () => { flushSync(() => root.unmount()); container.remove(); };
  flushSync(() => root.render(<ActivityDefinitionCreateDialog context={testApi().backend} activityEditors={[contribution]} onClose={vi.fn()} onCreated={vi.fn()} />));
  const name = document.querySelector<HTMLInputElement>('[aria-label="Display name"]') ?? document.querySelector<HTMLInputElement>("input");
  const setValue = Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, "value")!.set!;
  flushSync(() => { setValue.call(name, "Reusable sequence"); name!.dispatchEvent(new Event("input", { bubbles: true })); });
  const rootRadio = (label: string) => [...document.querySelectorAll<HTMLButtonElement>('[role="radiogroup"][aria-label="Root activity"] [role="radio"]')]
    .find(radio => document.getElementById(radio.getAttribute("aria-labelledby") ?? "")?.textContent === label);
  expect(rootRadio("Sequence")?.getAttribute("aria-checked")).toBe("true");
  expect(rootRadio("Flowchart")?.getAttribute("aria-checked")).toBe("false");
  expect(rootRadio("Flowchart")?.disabled).toBe(true);
  const create = [...document.querySelectorAll("button")].find(button => button.textContent === "Create")!;
  await vi.waitFor(() => expect(create.disabled).toBe(false));
  flushSync(() => create.click());
  await vi.waitFor(() => expect(api.create).toHaveBeenCalledOnce());
  expect(api.create.mock.calls[0][1].provider.payload).toMatchObject({ rootActivity: { activityVersionId: "sequence-v1" } });
});
