import { describe, expect, it, vi } from "vitest";
import { createEndpointContext } from "../../../sdk";
import { subscribeAssistantSessionStream } from "../assistantStream";
import type { AssistantStreamEvent } from "../assistantTypes";

describe("Assistant stream", () => {
  it.each(["contextAdmitted", 16])("normalizes current disclosure metadata and opaque payload for kind=%s", async kind => {
    const events: AssistantStreamEvent[] = [];
    const attachment = { Id: "admitted", ModuleId: "Sample", Source: "Sample", Label: "Current owner context", ContentType: "sample", Sensitivity: 1, Scope: "screen", Origin: 2, Target: { ModuleId: "Sample", ResourceType: "sample", ResourceId: "one", Revision: "r2" }, Content: { OpaqueDomainKey: { value: 42 } } };
    const fetch = vi.fn(async () => new Response(streamFrom([`data: ${JSON.stringify({ Kind: kind, Payload: { Attachments: [attachment], Diagnostics: [{ ContributorId: "optional-source", Code: "unavailable", Message: "Optional context is unavailable.", Required: false }] } })}\n\n`]), { status: 200 }));
    subscribeAssistantSessionStream(createEndpointContext("https://foundation.example/"), "/stream", event => events.push(event), error => { throw error; }, { fetch: fetch as typeof globalThis.fetch });
    await flushPromises();
    expect(events).toEqual([{ type: "context-admitted", attachments: [expect.objectContaining({ id: "admitted", moduleId: "Sample", label: "Current owner context", sensitivity: "internal", origin: "authoritativeRead", target: expect.objectContaining({ moduleId: "Sample", resourceType: "sample", resourceId: "one", revision: "r2" }), content: { OpaqueDomainKey: { value: 42 } } })], diagnostics: [{ contributorId: "optional-source", code: "unavailable", message: "Optional context is unavailable.", required: false }] }]);
  });

  it("clears current evidence when a disclosure event has no admitted payload", async () => {
    const events: AssistantStreamEvent[] = [];
    const fetch = vi.fn(async () => new Response(streamFrom([`data: ${JSON.stringify({ kind: "contextAdmitted" })}\n\n`]), { status: 200 }));
    subscribeAssistantSessionStream(createEndpointContext("https://foundation.example/"), "/stream", event => events.push(event), error => { throw error; }, { fetch: fetch as typeof globalThis.fetch });
    await flushPromises();
    expect(events).toEqual([{ type: "context-admitted", attachments: [], diagnostics: [] }]);
  });

  it("recognizes the actual camel-case review pause without inventing completion", async () => {
    const events: AssistantStreamEvent[] = [];
    const fetch = vi.fn(async () => new Response(streamFrom([
      `data: ${JSON.stringify({ kind: "proposalCreated", proposalId: "proposal", payload: { title: "Review" } })}\n\n`,
      `data: ${JSON.stringify({ kind: "toolApprovalRequested" })}\n\n`
    ]), { status: 200 }));
    subscribeAssistantSessionStream(createEndpointContext("https://foundation.example/"), "/stream", event => events.push(event), error => { throw error; }, { fetch: fetch as typeof globalThis.fetch, defaultMessageId: "msg" });
    await flushPromises();
    expect(events.map(event => event.type)).toEqual(["proposal-created", "review-requested"]);
    expect(events[1]).toEqual({ type: "review-requested", messageId: "msg" });
  });

  it("omits ambient cookies for anonymous SSE and aborts its subscription",async()=>{
    const request=vi.fn(async(_input:RequestInfo|URL,_init?:RequestInit)=>new Response(streamFrom([]),{status:200}));
    const subscription=subscribeAssistantSessionStream(createEndpointContext("https://foundation.example/shell/"),"/_elsa/assistant/stream",()=>{},()=>{},{fetch:request});
    await flushPromises();
    expect(request.mock.calls[0][1]?.credentials).toBe("omit");
    subscription.close();expect(request.mock.calls[0][1]?.signal?.aborted).toBe(true);
  });

  it("attaches endpoint access tokens to stream requests", async () => {
    const fetch = vi.fn<typeof globalThis.fetch>(async () => new Response(streamFrom([
      `data: ${JSON.stringify({ type: "message-completed", messageId: "msg_01" })}\n\n`
    ]), { status: 200 }));

    subscribeAssistantSessionStream(
      {
        ...createEndpointContext("https://foundation.example/", { headers: { "X-Elsa-Tenant": "tenant-a" } }),
        accessTokenFactory: vi.fn(async () => "access-token-1")
      },
      "/_elsa/assistant/sessions/agt_01/stream",
      () => {},
      error => { throw error; },
      { fetch: fetch as typeof globalThis.fetch });
    await flushPromises();

    const init = fetch.mock.calls[0]?.[1] as RequestInit;
    const headers = new Headers(init.headers);
    expect(headers.get("Accept")).toBe("text/event-stream, application/x-ndjson, application/json");
    expect(headers.get("Authorization")).toBe("Bearer access-token-1");
    expect(headers.get("X-Elsa-Tenant")).toBe("tenant-a");
    expect(init.credentials).toBe("include");
  });

  it("normalizes backend SSE events", async () => {
    const events: AssistantStreamEvent[] = [];
    const fetch = vi.fn(async () => new Response(streamFrom([
      `data: ${JSON.stringify({ id: "evt_01", kind: "Started" })}\n\n`,
      `data: ${JSON.stringify({ id: "evt_02", kind: "MessageDelta", content: "Hello" })}\n\n`,
      `data: ${JSON.stringify({ id: "evt_03", kind: "Completed" })}\n\n`
    ]), { status: 200 }));

    subscribeAssistantSessionStream(
      createEndpointContext("https://foundation.example/"),
      "/_elsa/assistant/sessions/agt_01/stream",
      event => events.push(event),
      error => { throw error; },
      { fetch: fetch as typeof globalThis.fetch, defaultMessageId: "msg_01" });
    await flushPromises();

    expect(events).toEqual([
      { type: "message-started", messageId: "msg_01", role: "assistant" },
      { type: "message-delta", messageId: "msg_01", content: "Hello" },
      { type: "message-completed", messageId: "msg_01" }
    ]);
  });

  it("preserves documented Studio message identifiers", async () => {
    const events: AssistantStreamEvent[] = [];
    const fetch = vi.fn(async () => new Response(streamFrom([
      `data: ${JSON.stringify({ type: "message-delta", messageId: "msg_01", content: "Hello" })}\n\n`,
      `data: ${JSON.stringify({ type: "proposal-created", proposalId: "prop_01", messageId: "msg_01" })}\n\n`,
      `data: ${JSON.stringify({ type: "message-completed", messageId: "msg_01" })}\n\n`
    ]), { status: 200 }));

    subscribeAssistantSessionStream(
      createEndpointContext("https://foundation.example/"),
      "/_elsa/assistant/sessions/agt_01/stream",
      event => events.push(event),
      error => { throw error; },
      { fetch: fetch as typeof globalThis.fetch, defaultMessageId: "msg_01" });
    await flushPromises();

    expect(events).toEqual([
      { type: "message-delta", messageId: "msg_01", content: "Hello" },
      { type: "proposal-created", proposalId: "prop_01", messageId: "msg_01", proposal: undefined },
      { type: "message-completed", messageId: "msg_01" }
    ]);
  });

  it("normalizes Core assistant stream events", async () => {
    const events: AssistantStreamEvent[] = [];
    const fetch = vi.fn(async () => new Response(streamFrom([
      `data: ${JSON.stringify({ id: "evt_01", type: "conversation.started", data: {} })}\n\n`,
      `data: ${JSON.stringify({ id: "evt_02", type: "assistant.delta", data: { content: "Hello" } })}\n\n`,
      `data: ${JSON.stringify({ id: "evt_03", type: "tool.result", data: { toolName: "workflow.getDefinition", summary: "Loaded workflow" } })}\n\n`,
      `data: ${JSON.stringify({ id: "evt_04", type: "conversation.completed", data: {} })}\n\n`
    ]), { status: 200 }));

    subscribeAssistantSessionStream(
      createEndpointContext("https://foundation.example/"),
      "/_elsa/assistant/sessions/agt_01/stream",
      event => events.push(event),
      error => { throw error; },
      { fetch: fetch as typeof globalThis.fetch, defaultMessageId: "msg_01" });
    await flushPromises();

    expect(events).toEqual([
      { type: "message-started", messageId: "msg_01", role: "assistant" },
      { type: "message-delta", messageId: "msg_01", content: "Hello" },
      { type: "progress", label: "Loaded workflow" },
      { type: "message-completed", messageId: "msg_01" }
    ]);
  });

  it("tolerates standard SSE event and id fields", async () => {
    const events: AssistantStreamEvent[] = [];
    const fetch = vi.fn(async () => new Response(streamFrom([
      "event: assistant.delta\nid: evt_01\ndata: {\"content\":\"Hello\"}\n\n",
      "event: conversation.completed\nid: evt_02\ndata: {}\n\n"
    ]), { status: 200 }));

    subscribeAssistantSessionStream(
      createEndpointContext("https://foundation.example/"),
      "/_elsa/assistant/sessions/agt_01/stream",
      event => events.push(event),
      error => { throw error; },
      { fetch: fetch as typeof globalThis.fetch, defaultMessageId: "msg_01" });
    await flushPromises();

    expect(events).toEqual([
      { type: "message-delta", messageId: "msg_01", content: "Hello" },
      { type: "message-completed", messageId: "msg_01" }
    ]);
  });

  it("buffers multi-line data-only SSE frames until the frame separator", async () => {
    const events: AssistantStreamEvent[] = [];
    const fetch = vi.fn(async () => new Response(streamFrom([
      "data: {\"type\":\"message-delta\",\n",
      "data: \"messageId\":\"msg_01\",\"content\":\"Hello\"}\n\n"
    ]), { status: 200 }));

    subscribeAssistantSessionStream(
      createEndpointContext("https://foundation.example/"),
      "/_elsa/assistant/sessions/agt_01/stream",
      event => events.push(event),
      error => { throw error; },
      { fetch: fetch as typeof globalThis.fetch, defaultMessageId: "msg_01" });
    await flushPromises();

    expect(events).toEqual([
      { type: "message-delta", messageId: "msg_01", content: "Hello" }
    ]);
  });

  it("preserves generic typed module results without domain decoding", async () => {
    const events: AssistantStreamEvent[] = [];
    const result = { toolCallId: "call", toolName: "sample_read", succeeded: true, content: "Observed sample.", payload: { typeId: "sample.result", schemaVersion: "2", data: { value: 42 } } };
    const fetch = vi.fn(async () => new Response(streamFrom([`data: ${JSON.stringify({ Kind: 7, ResultKind: 2, Payload: result })}\n\n`]), { status: 200 }));
    subscribeAssistantSessionStream(createEndpointContext("https://foundation.example/"), "/stream", event => events.push(event), error => { throw error; }, { fetch, defaultMessageId: "message" });
    await flushPromises();
    expect(events).toEqual([{ type: "module-result", messageId: "message", result }]);
  });

  it("normalizes PascalCase typed error events", async () => {
    const events: AssistantStreamEvent[] = [];
    const fetch = vi.fn(async () => new Response(streamFrom([
      `data: ${JSON.stringify({
        Id: "evt_error",
        Kind: 5,
        ResultKind: 4,
        Error: { Message: "Workflow draft is stale." }
      })}\n\n`
    ]), { status: 200 }));

    subscribeAssistantSessionStream(
      createEndpointContext("https://foundation.example/"),
      "/_elsa/assistant/sessions/agt_01/stream",
      event => events.push(event),
      error => { throw error; },
      { fetch: fetch as typeof globalThis.fetch, defaultMessageId: "msg_01" });
    await flushPromises();

    expect(events).toEqual([
      { type: "error", message: "Workflow draft is stale." }
    ]);
  });

  it("ignores malformed stream frames without failing the subscription", async () => {
    const events: AssistantStreamEvent[] = [];
    const errors: Error[] = [];
    const fetch = vi.fn(async () => new Response(streamFrom([
      "not json\n",
      `data: ${JSON.stringify({ type: "message-delta", messageId: "msg_01", content: "Hello" })}\n\n`,
      "data: {\"type\":\"message-delta\"\n\n",
      `data: ${JSON.stringify({ type: "message-completed", messageId: "msg_01" })}\n\n`,
      "{\"type\":\"message-delta\""
    ]), { status: 200 }));

    subscribeAssistantSessionStream(
      createEndpointContext("https://foundation.example/"),
      "/_elsa/assistant/sessions/agt_01/stream",
      event => events.push(event),
      error => errors.push(error),
      { fetch: fetch as typeof globalThis.fetch, defaultMessageId: "msg_01" });
    await flushPromises();

    expect(errors).toEqual([]);
    expect(events).toEqual([
      { type: "message-delta", messageId: "msg_01", content: "Hello" },
      { type: "message-completed", messageId: "msg_01" }
    ]);
  });

  it("normalizes the agentic turn loop events with numeric enums and PascalCase payloads", async () => {
    const events: AssistantStreamEvent[] = [];
    const fetch = vi.fn(async () => new Response(streamFrom([
      `data: ${JSON.stringify({ Id: "evt_00", Kind: 0, Payload: { TurnId: "turn_01", MaxSteps: 8 } })}\n\n`,
      `data: ${JSON.stringify({ Id: "evt_01", Kind: 8, Payload: { StepIndex: 0, MaxSteps: 8 } })}\n\n`,
      `data: ${JSON.stringify({ Id: "evt_02", Kind: 10, ProposalId: "call-1", Payload: { ToolCallId: "call-1", ToolName: "echo", Arguments: "{}", Risk: 0, RequiresApproval: false } })}\n\n`,
      `data: ${JSON.stringify({ Id: "evt_03", Kind: 11, ProposalId: "call-1", Payload: { ToolCallId: "call-1", ToolName: "echo", Arguments: "{}", Risk: 0, RequiresApproval: false } })}\n\n`,
      `data: ${JSON.stringify({ Id: "evt_04", Kind: 12, ProposalId: "call-1", Payload: { ToolCallId: "call-1", ToolName: "echo", Succeeded: true, Summary: "echo:hello" } })}\n\n`,
      `data: ${JSON.stringify({ Id: "evt_05", Kind: 14, Content: "Incorporating follow-up: more", Payload: { StepIndex: 1, MaxSteps: 8 } })}\n\n`,
      `data: ${JSON.stringify({ Id: "evt_06", Kind: 9, Payload: { StepIndex: 0, MaxSteps: 8 } })}\n\n`,
      `data: ${JSON.stringify({ Id: "evt_07", Kind: 15, Payload: { TurnId: "turn_01", MaxSteps: 8 } })}\n\n`
    ]), { status: 200 }));

    subscribeAssistantSessionStream(
      createEndpointContext("https://foundation.example/"),
      "/_elsa/assistant/sessions/agt_01/stream",
      event => events.push(event),
      error => { throw error; },
      { fetch: fetch as typeof globalThis.fetch, defaultMessageId: "msg_01" });
    await flushPromises();

    expect(events).toEqual([
      { type: "turn-started", turnId: "turn_01", maxSteps: 8 },
      { type: "step-started", stepIndex: 0, maxSteps: 8 },
      { type: "tool-call-requested", toolCallId: "call-1", toolName: "echo", arguments: "{}", requiresApproval: false },
      { type: "tool-call-started", toolCallId: "call-1", toolName: "echo" },
      { type: "tool-call-completed", toolCallId: "call-1", toolName: "echo", succeeded: true, summary: "echo:hello" },
      { type: "progress", label: "Incorporating follow-up: more" },
      { type: "step-completed", stepIndex: 0, maxSteps: 8 },
      { type: "turn-cancelled", turnId: "turn_01" }
    ]);
  });
});

function streamFrom(chunks: string[]) {
  const encoder = new TextEncoder();
  return new ReadableStream<Uint8Array>({
    start(controller) {
      for (const chunk of chunks) {
        controller.enqueue(encoder.encode(chunk));
      }

      controller.close();
    }
  });
}

async function flushPromises() {
  await new Promise(resolve => setTimeout(resolve, 0));
}

// Preview (#3441): explicit provider notices and coded stream refusals.
describe("Assistant stream recovery outcomes", () => {
  it("keeps a provider notice and a refusal's code instead of treating them as transient progress or bare text", async () => {
    const events: AssistantStreamEvent[] = [];
    const fetch = vi.fn(async () => new Response(streamFrom([
      // The server's AssistantProviderNotice(Code, Label); the label is the notice's text even without event content.
      `data: ${JSON.stringify({ kind: "progress", payload: { code: "assistant.provider.github_copilot.conversation_reset", label: "GitHub Copilot could not resume this session's earlier conversation." } })}\n\n`,
      `data: ${JSON.stringify({ Kind: "progress", Content: "Reading context" })}\n\n`,
      `data: ${JSON.stringify({ Kind: "error", Error: { Code: "assistant.context.disclosure_budget_exceeded", Message: "Session limit reached." } })}\n\n`
    ]), { status: 200 }));
    subscribeAssistantSessionStream(createEndpointContext("https://foundation.example/"), "/stream", event => events.push(event), error => { throw error; }, { fetch: fetch as typeof globalThis.fetch });
    await flushPromises();
    expect(events).toEqual([
      { type: "provider-notice", code: "assistant.provider.github_copilot.conversation_reset", message: "GitHub Copilot could not resume this session's earlier conversation." },
      { type: "progress", label: "Reading context" },
      { type: "error", code: "assistant.context.disclosure_budget_exceeded", message: "Session limit reached." }
    ]);
  });

  it.each(["snapshots", "bytes"])("keeps the %s session limit detail and drops an unknown one", async limit => {
    const events: AssistantStreamEvent[] = [];
    const fetch = vi.fn(async () => new Response(streamFrom([
      `data: ${JSON.stringify({ kind: "error", error: { code: "assistant.context.disclosure_budget_exceeded", message: "Session limit reached.", statusCode: 409, limit } })}\n\n`,
      `data: ${JSON.stringify({ kind: "error", error: { code: "assistant.context.disclosure_budget_exceeded", message: "Session limit reached.", limit: "rows" } })}\n\n`,
      // One disclosure that does not fit, or is larger than any session: not a session limit, so no limit is kept.
      `data: ${JSON.stringify({ kind: "error", error: { code: "assistant.context.disclosure_budget_exceeded", message: "Session limit reached.", limit: "snapshot-does-not-fit" } })}\n\n`,
      `data: ${JSON.stringify({ kind: "error", error: { code: "assistant.context.disclosure_budget_exceeded", message: "Session limit reached.", limit: "snapshot-too-large" } })}\n\n`
    ]), { status: 200 }));
    subscribeAssistantSessionStream(createEndpointContext("https://foundation.example/"), "/stream", event => events.push(event), error => { throw error; }, { fetch: fetch as typeof globalThis.fetch });
    await flushPromises();
    expect(events).toEqual([
      { type: "error", code: "assistant.context.disclosure_budget_exceeded", message: "Session limit reached.", limit },
      { type: "error", code: "assistant.context.disclosure_budget_exceeded", message: "Session limit reached." },
      { type: "error", code: "assistant.context.disclosure_budget_exceeded", message: "Session limit reached." },
      { type: "error", code: "assistant.context.disclosure_budget_exceeded", message: "Session limit reached." }
    ]);
  });
});
