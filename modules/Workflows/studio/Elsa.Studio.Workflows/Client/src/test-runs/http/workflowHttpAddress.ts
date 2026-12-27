import type { StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import { capabilityIds, hasCapabilityLink, resolveCapabilityLink } from "../../shared/capabilities";
import { getWorkflowHttpBasePath, resolveHttpTestEndpointPath } from "./httpTestRequest";

export async function resolveWorkflowHttpAddress(context: StudioEndpointContext, route: string) {
  const mount = await getWorkflowHttpBasePath(context);
  const isTemplate = /\{[^{}]+\}/.test(route);
  // Keep the optional marker in an ASP.NET parameter inside the path during URL parsing.
  const path = resolveHttpTestEndpointPath(context.baseUrl, route.trim().replace(/\/+$/, "").replace(/\{[^{}]+\}/g, encodeURIComponent), mount);
  const display = (address: string) => isTemplate ? address.replace(/%7B[^/]*?%7D/gi, decodeURIComponent) : address;
  const connectedUrl = display(new URL(path, new URL(context.baseUrl).origin).href);
  const advertised = await hasCapabilityLink(context, capabilityIds.workflowHttpEndpoints, "workflow-http-address");
  if (!advertised) return { mount, connectedUrl, publicUrl: null, isTemplate };
  const link = await resolveCapabilityLink(context, capabilityIds.workflowHttpEndpoints, "workflow-http-address");
  const { publicBaseUrl } = await context.http.getJson<{ publicBaseUrl: string | null }>(link);
  if (!publicBaseUrl) throw new Error("The configured public HTTP address is unavailable.");
  const url = new URL(publicBaseUrl);
  if (!["http:", "https:"].includes(url.protocol) || url.username || url.password || url.search || url.hash)
    throw new Error("The configured public HTTP address is invalid.");

  // The configured public address includes its own gateway and workflow mount.
  url.pathname = url.pathname.replace(/\/+$/, "") + path.slice(mount.length).split("?", 1)[0];
  return { mount, connectedUrl, publicUrl: display(url.href), isTemplate };
}
