import React from "react";
import { flushSync } from "react-dom";
import { createRoot } from "react-dom/client";
import { afterEach, describe, expect, it, vi } from "vitest";
import { App } from "../app/App";
import * as loader from "../app/loader";
import * as clients from "../app/assistant/assistantClient";
import * as streams from "../app/assistant/assistantStream";
import type { ElsaStudioModuleApi, StudioAssistantPromptResult } from "../sdk";

afterEach(() => {
  vi.restoreAllMocks();
  vi.unstubAllGlobals();
  delete window.__ELSA_STUDIO_RUNTIME__;
  document.body.innerHTML = "";
});

describe("shell-owned assistant intent", () => {
  it.each([false, true])("gives synchronous correlations an explicit disposition, including cancellation-listener replacement=%s", async replacement => {
    let api!: ElsaStudioModuleApi;
    const results: StudioAssistantPromptResult[] = [];
    vi.spyOn(loader, "registerStudioModuleInstances").mockImplementation(async (_modules, registry) => {
      api = registry;
      api.assistant.onPromptResult(result => {
        results.push(result);
        if (replacement && result.requestId === "same-tick-first" && result.status === "cancelled") api.assistant.dispatchPrompt({ requestId: "replacement", message: "New intent after cancellation", mode: "enqueue" });
      });
      api.assistant.capabilities.add({ id: "sample.inspect", displayName: "Inspect", description: "Read selected resource", kind: "answer", risk: "read-only", surfaces: ["*"] });
      return;
    });
    const client: clients.AssistantClient = {
      bootstrap: vi.fn<clients.AssistantClient["bootstrap"]>(async () => ({ enabled: true, providerStatus: "available", modes: ["explain"], capabilities: [{ id: "sample.inspect", displayName: "Inspect", description: "Read", kind: "answer", risk: "read-only", surfaces: ["*"], requiredPermissions: [] }], policy: { contextVisibility: true, defaultAutonomyMode: "auto-read-only", maxAutonomyMode: "full-auto", allowedAutonomyModes: ["manual", "auto-read-only", "full-auto"] } })),
      createSession: vi.fn<clients.AssistantClient["createSession"]>(async () => ({ sessionId: "same-tick-session", status: "active", contextAttachments: [] })),
      sendMessage: vi.fn<clients.AssistantClient["sendMessage"]>(async () => ({ messageId: "same-tick-message", status: "pending", streamUrl: "/_elsa/assistant/sessions/same-tick-session/stream" })),
      listSessions: vi.fn(), listProposals: vi.fn(), withdrawMessage: vi.fn(), resolveClientInvocation: vi.fn(),
      getSession: vi.fn(), updateAutonomy: vi.fn(),
      approveProposal: vi.fn(), denyProposal: vi.fn(), executeProposal: vi.fn(), acknowledgeClient: vi.fn(), submitFeedback: vi.fn(), cancelTurn: vi.fn()
    };
    vi.spyOn(clients, "createAssistantClient").mockReturnValue(client);
    vi.spyOn(streams, "subscribeAssistantSessionStream").mockImplementation((_context, _url, emit) => { emit({ type: "message-completed", messageId: "same-tick-message" }); return { close() {} }; });
    vi.stubGlobal("fetch", vi.fn(async (input: RequestInfo | URL) => {
      if (String(input).endsWith("/capabilities")) return Response.json({capabilities:[{id:"elsa.api.assistant",contractVersion:"1",links:[]}]});
      if (String(input).includes("/_elsa/studio/modules")) return Response.json({ hostVersion: "1.0.0", sdkVersion: "1.0.0", modules: [], diagnostics: [] });
      if (String(input).includes("/_elsa/module-management/registry")) return Response.json({ modules: [], diagnostics: [] });
      return Response.json({ status: "Healthy" });
    }));
    const container = document.createElement("div"); document.body.appendChild(container);
    const root = createRoot(container); flushSync(() => root.render(<App />));
    try {
      await vi.waitFor(() => expect(api).toBeDefined()); await settle();
      flushSync(() => {
        api.assistant.dispatchPrompt({ requestId: "same-tick-first", message: "First intent", mode: "enqueue" });
        api.assistant.dispatchPrompt({ requestId: "same-tick-second", message: "Second intent", mode: "enqueue" });
      });
      await settle();
      expect(results.map(result => result.requestId).sort()).toEqual(replacement ? ["replacement", "same-tick-first", "same-tick-second"] : ["same-tick-first", "same-tick-second"]);
      const submitted = vi.mocked(client.sendMessage).mock.calls.map(([, body]) => body.requestId);
      expect(new Set(submitted).size).toBe(submitted.length);
    } finally { flushSync(() => root.unmount()); container.remove(); }
  });

  it.each(["same dock", "close/reopen", "registry reconciliation", "immediate registry reconciliation"])("does not repeat consumed intent after %s, and admits a new request", async transition => {
    const registries: ElsaStudioModuleApi[] = [];
    let releaseRegistry: (() => void) | undefined;
    vi.spyOn(loader, "registerStudioModuleInstances").mockImplementation(async (_modules, api) => {
      registries.push(api);
      api.assistant.capabilities.add({ id: "sample.inspect", displayName: "Inspect", description: "Read the selected resource.", kind: "answer", risk: "read-only", surfaces: ["*"] });
      if (registries.length === 2 && transition === "registry reconciliation") await new Promise<void>(resolve => { releaseRegistry = resolve; });
      return;
    });
    const client: clients.AssistantClient = {
      bootstrap: vi.fn<clients.AssistantClient["bootstrap"]>(async () => ({ enabled: true, providerStatus: "available", modes: ["explain"], capabilities: [{ id: "sample.inspect", displayName: "Inspect", description: "Read.", kind: "answer", risk: "read-only", surfaces: ["*"], requiredPermissions: [] }], provider: { providerId: "protocol", isAvailable: true, status: "available", providerKind: "provider-sdk-binding", supportedOperations: ["chat"], riskProfile: "read-only", metadata: {} }, policy: { contextVisibility: true, defaultAutonomyMode: "auto-read-only", maxAutonomyMode: "full-auto", allowedAutonomyModes: ["manual", "auto-read-only", "full-auto"] } })),
      createSession: vi.fn<clients.AssistantClient["createSession"]>(async () => ({ sessionId: crypto.randomUUID(), status: "active", contextAttachments: [] })),
      sendMessage: vi.fn<clients.AssistantClient["sendMessage"]>(async session => ({ messageId: "message", status: "pending", streamUrl: `/_elsa/assistant/sessions/${session}/stream` })),
      listSessions: vi.fn(), listProposals: vi.fn(), withdrawMessage: vi.fn(), resolveClientInvocation: vi.fn(),
      getSession: vi.fn(), updateAutonomy: vi.fn(),
      approveProposal: vi.fn(), denyProposal: vi.fn(), executeProposal: vi.fn(), acknowledgeClient: vi.fn(), submitFeedback: vi.fn(), cancelTurn: vi.fn()
    };
    vi.spyOn(clients, "createAssistantClient").mockReturnValue(client);
    vi.spyOn(streams, "subscribeAssistantSessionStream").mockImplementation((_context, _url, emit) => {
      emit({ type: "message-completed", messageId: "message" });
      return { close() {} };
    });
    vi.stubGlobal("fetch", vi.fn(async (input: RequestInfo | URL) => {
      const url = String(input);
      if (url.endsWith("/capabilities")) return Response.json({capabilities:[{id:"elsa.api.assistant",contractVersion:"1",links:[]}]});
      if (url.includes("/_elsa/studio/modules")) return Response.json({ hostVersion: "1.0.0", sdkVersion: "1.0.0", modules: [], diagnostics: [] });
      if (url.includes("/_elsa/module-management/registry")) return Response.json({ modules: [], diagnostics: [] });
      return Response.json({ status: "Healthy" });
    }));
    const container = document.createElement("div"); document.body.appendChild(container);
    const root = createRoot(container);
    flushSync(() => root.render(<App />));
    try {
      await vi.waitFor(() => expect(registries).toHaveLength(1));
      await settle();
      flushSync(() => registries[0].assistant.dispatchPrompt({ requestId: "first-request", message: "Inspect the selected resource.", mode: "enqueue" }));
      await vi.waitFor(() => expect(client.sendMessage).toHaveBeenCalledTimes(1));
      await settle();
      if (transition === "close/reopen") {
        flushSync(() => container.querySelector<HTMLButtonElement>('button[aria-label="Close assistant"]')!.click());
        expect(container.querySelector('[aria-label="Assistant"]')).toBeNull();
        const launcher = container.querySelector<HTMLButtonElement>(".assistant-launcher")!;
        expect(document.activeElement).toBe(launcher);
        flushSync(() => launcher.click());
        await vi.waitFor(() => expect(document.activeElement).toBe(container.querySelector('[aria-label="Assistant"]')));
      } else if (transition.includes("registry reconciliation")) {
        const oldDock=container.querySelector('[aria-label="Assistant"]')!;
        flushSync(() => window.dispatchEvent(new CustomEvent("elsa:backend-capabilities-changed",{detail:{key:registries[0].backendSession!.key,refreshed:true}})));
        if(transition === "registry reconciliation") {
          await vi.waitFor(() => expect(releaseRegistry).toBeTypeOf("function"));
          await vi.waitFor(() => expect(container.querySelector('[aria-label="Assistant"]')).toBeNull());
          releaseRegistry!();
        }
        await vi.waitFor(()=>expect(oldDock.isConnected).toBe(false));
      }
      await vi.waitFor(() => expect(container.querySelector('[aria-label="Assistant"]')).not.toBeNull());
      await settle();
      expect(client.sendMessage).toHaveBeenCalledTimes(1);
      flushSync(() => registries.at(-1)!.assistant.dispatchPrompt({ requestId: "fresh-request", message: "Inspect again on request.", mode: "enqueue" }));
      await vi.waitFor(() => expect(client.sendMessage).toHaveBeenCalledTimes(2));
      expect(vi.mocked(client.sendMessage).mock.calls.map(([, body]) => body.requestId)).toEqual(["first-request", "fresh-request"]);
    } finally {
      releaseRegistry?.();
      flushSync(() => root.unmount()); container.remove();
    }
  });
});

async function settle() {
  for (let index = 0; index < 12; index++) await new Promise(resolve => setTimeout(resolve, 0));
}
