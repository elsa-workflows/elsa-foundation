import type { StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import { capabilityIds, hasCapabilityLink, resolveCapabilityLink } from "../../shared/capabilities";
import { getWorkflowHttpBasePath, resolveHttpTestEndpointPath } from "./httpTestRequest";

export async function resolveWorkflowHttpAddress(context: StudioEndpointContext, route: string) {
  const mount = await getWorkflowHttpBasePath(context);
  const template = route.trim().replace(/^\/+|\/+$/g, "");
  const parameters: string[] = [];
  let marker = "elsa-route-parameter-";
  while (template.includes(marker)) marker += "-";
  // A constraint can contain path syntax or escaped braces. Validate the literal URL segments
  // with each placeholder replaced, then restore the authored template for display and copy.
  const path = template.replace(/\{(?:[^{}]|\{\{[^{}]*\}\})+\}/g, parameter => {
    const index = parameters.length;
    parameters.push(parameter);
    return `${marker}${index}-`;
  });
  const resolved = resolveHttpTestEndpointPath(context.baseUrl, path, mount);
  const suffix = resolved.slice(mount.length).replace(new RegExp(`${marker}(\\d+)-`, "g"),
    (token, index: string) => parameters[Number(index)] ?? token);
  const isTemplate = parameters.length > 0;
  const connectedUrl = new URL(mount, new URL(context.baseUrl).origin).href + suffix;
  const advertised = await hasCapabilityLink(context, capabilityIds.workflowHttpEndpoints, "workflow-http-address");
  if (!advertised) return { mount, connectedUrl, publicUrl: null, isTemplate };
  const link = await resolveCapabilityLink(context, capabilityIds.workflowHttpEndpoints, "workflow-http-address");
  const { publicBaseUrl } = await context.http.getJson<{ publicBaseUrl: string | null }>(link);
  if (!publicBaseUrl) throw new Error("The configured public HTTP address is unavailable.");
  const url = new URL(publicBaseUrl);
  if (!["http:", "https:"].includes(url.protocol) || url.username || url.password || url.search || url.hash)
    throw new Error("The configured public HTTP address is invalid.");

  // The configured public address includes its own gateway and workflow mount.
  return { mount, connectedUrl, publicUrl: url.href.replace(/\/+$/, "") + suffix, isTemplate };
}
