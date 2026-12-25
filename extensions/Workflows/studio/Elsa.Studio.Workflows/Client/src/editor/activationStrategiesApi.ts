import type { StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import { capabilityIds, resolveCapabilityLink } from "../shared/capabilities";
import type { ActivationStrategy } from "../workflow-model/workflowTypes";

export async function listActivationStrategies(context: StudioEndpointContext): Promise<ActivationStrategy[]> {
  const path = await resolveCapabilityLink(context, capabilityIds.runtime, "runtime-activation-strategies");
  const { items } = await context.http.getJson<{ items: ActivationStrategy[] }>(path);
  return items;
}
