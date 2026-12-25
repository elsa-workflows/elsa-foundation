import { Bot } from "lucide-react";
import { describe, expect, it, vi } from "vitest";
import type { ElsaStudioModuleApi } from "@elsa-workflows/studio-sdk";
import { register } from "../module";

function registered() {
  const routes = vi.fn();
  const featureAreas = vi.fn();
  const activityEditors = vi.fn();
  register({ routes: { add: routes }, featureAreas: { add: featureAreas }, activityEditors: { add: activityEditors },
    backend: {} } as unknown as ElsaStudioModuleApi);
  return { routes, featureAreas, activityEditors };
}

describe("agent module", () => {
  it("routes the current workspace and exact draft/version links through Agent authoring", () => {
    const { routes } = registered();
    const requiresBackend = [
      { id: "elsa.api.activity-design", contractVersion: "1" },
      { id: "elsa.api.agent", contractVersion: "1" }
    ];

    for (const path of ["/agents/workspace/:definitionId", "/agents/workspace/:definitionId/drafts/:draftId", "/agents/workspace/:definitionId/versions/:versionId"])
      expect(routes).toHaveBeenCalledWith(expect.objectContaining({ path, requiresBackend }));
  });

  it("adds the Agents area behind the generic activity design capability", () => {
    const { featureAreas } = registered();

    expect(featureAreas).toHaveBeenCalledTimes(1);
    const area = featureAreas.mock.calls[0][0];
    expect(area).toMatchObject({ id: "agents", ownedPaths: ["/agents"], required: false, nav: { path: "/agents", icon: Bot } });
    expect(area.routes).toEqual([expect.objectContaining({ path: "/agents", requiresBackend: [{ id: "elsa.api.activity-design", contractVersion: "1" }] })]);
  });

  it("contributes one implementation form per agent manifest schema, needing the authoring API", () => {
    const { activityEditors } = registered();

    const contributions = activityEditors.mock.calls.map(call => call[0]);
    expect(contributions.map(x => [x.providerKey, x.providerSchemaVersion])).toEqual([["elsa.agent", "1"], ["elsa.agent", "2"]]);
    for (const contribution of contributions)
      expect(contribution.requiresBackend).toEqual(expect.arrayContaining([{ id: "elsa.api.agent", contractVersion: "1" }]));
    expect("allowContinuity" in contributions[0].createInitialImplementation().payload).toBe(false);
    expect(contributions[1].createInitialImplementation().payload).toMatchObject({ allowContinuity: false });
  });
});
