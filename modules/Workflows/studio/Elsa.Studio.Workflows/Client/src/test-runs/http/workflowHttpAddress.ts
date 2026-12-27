import type { StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import { capabilityIds, hasCapabilityLink, resolveCapabilityLink } from "../../shared/capabilities";
import { getWorkflowHttpBasePath } from "./httpTestRequest";

export async function resolveWorkflowHttpAddress(context: StudioEndpointContext, route: string) {
  const mount = await getWorkflowHttpBasePath(context);
  const template = route.trim().replace(/^\/+|\/+$/g, "");
  const parameters: string[] = [];
  let marker = "elsa-route-parameter-";
  while (template.includes(marker)) marker += "-";
  // ASP.NET uses doubled braces for literal braces. Keep placeholders out of URL encoding
  // so their constraints, optional markers and default values survive display and copy.
  const path = template.replace(/\{\{|\}\}|\{(?:[^{}]|\{\{[^{}]*\}\})+\}/g, token => {
    if (token === "{{" || token === "}}") return token[0];
    const index = parameters.length;
    parameters.push(token);
    return `${marker}${index}-`;
  });
  const segments = path.split("/");
  if (segments.some(segment => !segment || segment === "." || segment === ".."))
    throw new Error("The published workflow has an invalid endpoint path.");
  const suffix = `/${segments.map(encodeURIComponent).join("/")}`.replace(new RegExp(`${marker}(\\d+)-`, "g"),
    (token, index: string) => parameters[Number(index)] ?? token);
  const isTemplate = parameters.length > 0;
  const connectedUrl = new URL(mount, new URL(context.baseUrl).origin).href + suffix;
  const publicBase = await getPublicWorkflowHttpBaseUrl(context);
  const publicUrl = publicBase ? publicBase.href.replace(/\/+$/, "") + suffix : null;
  return { mount, connectedUrl, publicUrl, isTemplate };
}

export async function getPublicWorkflowHttpBaseUrl(context: StudioEndpointContext): Promise<URL | null> {
  const advertised = await hasCapabilityLink(context, capabilityIds.workflowHttpEndpoints, "workflow-http-address");
  if (!advertised) return null;
  const link = await resolveCapabilityLink(context, capabilityIds.workflowHttpEndpoints, "workflow-http-address");
  const { publicBaseUrl } = await context.http.getJson<{ publicBaseUrl: string | null }>(link);
  if (!publicBaseUrl) throw new Error("The configured public HTTP address is unavailable.");
  const url = new URL(publicBaseUrl);
  if (!["http:", "https:"].includes(url.protocol) || url.username || url.password || url.search || url.hash)
    throw new Error("The configured public HTTP address is invalid.");
  return url;
}
