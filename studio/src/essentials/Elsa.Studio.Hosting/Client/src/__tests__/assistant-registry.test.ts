import { describe, expect, it } from "vitest";
import { createStudioRegistry } from "../app/registry";
import { createEndpointContext } from "../sdk";

describe("Assistant registry", () => {
  it("tracks module contributed assistant context, prompts, capabilities, and actions", async () => {
    const api = createStudioRegistry({
      hostVersion: "1.0.0",
      sdkVersion: "1.0.0",
      ...createEndpointContext("https://studio.example/")
    });

    api.assistant.contextProviders.add({
      id: "workflow.context",
      displayName: "Workflow",
      surfaces: ["/workflows"],
      sensitivity: "internal",
      collect: async () => [{
        id: "ctx",
        source: "workflow",
        label: "Workflow",
        contentType: "summary",
        sensitivity: "internal",
        scope: "screen"
      }]
    });
    api.assistant.promptStarters.add({ id: "prompt", label: "Explain", prompt: "Explain this.", surfaces: ["/workflows"] });
    api.assistant.capabilities.add({
      id: "workflow.explain",
      displayName: "Explain workflow",
      description: "Explain the active workflow.",
      kind: "answer",
      risk: "read-only",
      surfaces: ["/workflows"]
    });
    api.assistant.actions.add({
      id: "workflow.propose",
      capabilityId: "workflow.propose-change",
      displayName: "Propose change",
      description: "Create a workflow proposal.",
      risk: "review-required",
      surfaces: ["/workflows"],
      proposalSchema: {}
    });
    api.assistant.toolSlots.add({
      id: "workflow.tools",
      displayName: "Workflow tools",
      description: "Tools that inspect or mutate workflow resources.",
      surfaces: ["/workflows"],
      invocationModes: ["read-only", "proposal"],
      order: 20
    });
    api.assistant.toolContracts.add({
      id: "workflow.explain.tool",
      slotId: "workflow.tools",
      displayName: "Explain workflow",
      description: "Explain a workflow resource.",
      surfaces: ["/workflows"],
      inputSchema: { type: "object" },
      resourceTargetSchema: { type: "object", required: ["resourceType", "resourceId"] },
      resultSchema: { type: "object" },
      risk: "read-only",
      requiredPermissions: ["workflows.read"],
      availability: { status: "available" },
      invocationModes: ["read-only"],
      resultRendererIds: ["workflow.summary"]
    });
    api.assistant.resultRenderers.add({
      id: "workflow.summary",
      displayName: "Workflow summary",
      resourceTypes: ["workflow-definition"],
      component: ({ result }) => String(result)
    });

    expect(api.assistant.contextProviders.list()).toHaveLength(1);
    expect(api.assistant.promptStarters.list()).toHaveLength(1);
    expect(api.assistant.capabilities.list()).toHaveLength(1);
    expect(api.assistant.actions.list()).toHaveLength(1);
    expect(api.assistant.toolSlots.list()).toHaveLength(1);
    expect(api.assistant.toolContracts.list()).toHaveLength(1);
    expect(api.assistant.resultRenderers.list()).toHaveLength(1);
  });
});
