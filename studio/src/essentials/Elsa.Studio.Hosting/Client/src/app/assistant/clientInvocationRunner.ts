import type { ElsaStudioModuleApi, StudioAssistantClientAcknowledgement, StudioAssistantPreparedInvocation } from "@elsa-workflows/studio-sdk";

/** In-memory delivery guard; it never turns a missing acknowledgement into a retry of the mutation. */
export function createClientInvocationRunner(api: ElsaStudioModuleApi) {
  const deliveries = new Map<string, { envelope: string; completion: Promise<StudioAssistantClientAcknowledgement> }>();
  return {
    run(invocation: StudioAssistantPreparedInvocation, signal?: AbortSignal): Promise<StudioAssistantClientAcknowledgement> {
      const envelope = stableJson(invocation);
      const previous = deliveries.get(invocation.invocationId);
      if (previous) {
        if (previous.envelope !== envelope) return Promise.reject(new Error("Conflicting client invocation delivery."));
        return previous.completion;
      }
      const completion = execute(invocation, signal);
      deliveries.set(invocation.invocationId, { envelope, completion });
      return completion;
    }
  };

  async function execute(invocation: StudioAssistantPreparedInvocation, signal?: AbortSignal): Promise<StudioAssistantClientAcknowledgement> {
    if (!invocation.client) throw new Error("Client invocation has no originating binding.");
    const base = { client: invocation.client, approvalDigest: invocation.approvalDigest };
    const refuse = (summary: string): StudioAssistantClientAcknowledgement => ({ ...base, outcome: "refused", summary });
    if (invocation.executionLocation !== "clientWorkingState" || invocation.client.clientId !== api.assistant.clientId) return refuse("The originating Studio context is unavailable.");
    if (signal?.aborted || Date.parse(invocation.expiresAt) <= Date.now() || !Number.isFinite(Date.parse(invocation.expiresAt))) return refuse("Client invocation was cancelled or expired before dispatch.");
    const contracts = api.assistant.toolContracts.list().filter(item => item.id === invocation.toolName && item.moduleId === invocation.moduleId);
    if (contracts.length !== 1) return refuse(contracts.length ? "Duplicate client tool registration." : "The owning module's client adapter for this change is not present. Nothing was applied.");
    const contract = contracts[0];
    if (contract.executionLocation !== "clientWorkingState" || contract.contractVersion !== invocation.toolContractVersion || !contract.executeClient || (contract.availability && contract.availability.status !== "available")) return refuse("Client tool contract or execution support is unavailable.");
    // Not yet dispatched: the owning module alone says whether its unsaved target still exists. Nothing is reconstructed.
    if (contract.clientTargetAvailability) {
      let target: Awaited<ReturnType<NonNullable<typeof contract.clientTargetAvailability>>> | undefined;
      try { target = await contract.clientTargetAvailability(invocation, signal); }
      catch { return refuse("The owning module could not confirm that this change's target still exists. Nothing was applied."); }
      // The owning module may take a while to answer: the deadline is checked again before anything is dispatched.
      if (signal?.aborted || Date.parse(invocation.expiresAt) <= Date.now()) return refuse("Client invocation was cancelled or expired before dispatch.");
      if (target?.status !== "available") return refuse(target?.reason?.trim() || "The owning module reports that this change's target no longer exists. Nothing was applied.");
    }
    try {
      return { ...base, ...await contract.executeClient(invocation, signal) };
    } catch (error) {
      // Once dispatched the runner cannot infer whether a module committed before losing its callback.
      return { ...base, outcome: "uncertain", summary: error instanceof Error ? error.message : "The owning resource could not confirm the dispatched change." };
    }
  }
}

function stableJson(value: unknown): string {
  if (Array.isArray(value)) return `[${value.map(stableJson).join(",")}]`;
  if (value && typeof value === "object") return `{${Object.keys(value).sort().map(key => `${JSON.stringify(key)}:${stableJson((value as Record<string, unknown>)[key])}`).join(",")}}`;
  return JSON.stringify(value) ?? "null";
}
