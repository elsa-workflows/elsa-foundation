import { lazy, Suspense, useMemo, useState } from "react";
import { Globe } from "lucide-react";
import { StudioAlert, StudioButton } from "@elsa-workflows/studio-ui";
import type { StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import { capabilityIds, hasCapabilityLink, resolveCapabilityLink } from "../api/capabilities";
import { copyTextToClipboard } from "../workflow-editor/editorHelpers";
import { getWorkflowHttpBasePath, resolveHttpTestEndpointPath } from "../workflow-editor/httpTestRequest";
import { allowed, label, useTriggerLoad } from "./shared";
import type { TriggerView } from "./types";

const HttpTestRequestDialog = lazy(() => import("../workflow-editor/HttpTestRequestDialog").then(module => ({ default: module.HttpTestRequestDialog })));

export async function resolveStandaloneHttpAddress(context: StudioEndpointContext, route: string) {
  const mount = await getWorkflowHttpBasePath(context);
  const path = resolveHttpTestEndpointPath(context.baseUrl, route, mount);
  const connectedUrl = new URL(path, new URL(context.baseUrl).origin).href;
  const advertised = await hasCapabilityLink(context, capabilityIds.workflowHttpEndpoints, "workflow-http-address");
  if (!advertised) return { mount, connectedUrl, publicUrl: null };
  const link = await resolveCapabilityLink(context, capabilityIds.workflowHttpEndpoints, "workflow-http-address");
  const { publicBaseUrl } = await context.http.getJson<{ publicBaseUrl: string | null }>(link);
  if (!publicBaseUrl) throw new Error("The configured public HTTP address is unavailable.");
  const url = new URL(publicBaseUrl);
  if (!["http:", "https:"].includes(url.protocol) || url.username || url.password || url.search || url.hash)
    throw new Error("The configured public HTTP address is invalid.");
  // The public mount is explicit, including any gateway path. Only display and copy this address.
  const routePath = path.slice(mount.length).split("?", 1)[0];
  url.pathname = url.pathname.replace(/\/+$/, "") + routePath;
  return { mount, connectedUrl, publicUrl: url.href };
}

export function StandaloneHttpEntryPoint({ context, trigger }: { context: StudioEndpointContext; trigger: TriggerView }) {
  const http = trigger.http!;
  const route = http.reservedEndpoint ?? http.proposedEndpoint ?? "";
  const method = typeof trigger.configuration.method === "string" ? trigger.configuration.method : "";
  const supportedMethod = ["GET", "POST", "PUT", "PATCH", "DELETE"].includes(method);
  const { result, reload } = useTriggerLoad(() => resolveStandaloneHttpAddress(context, route), `${context.baseUrl}:${trigger.id}:${trigger.revision}:${route}`);
  const [trying, setTrying] = useState(false);
  const [feedback, setFeedback] = useState("");
  const address = result.state === "loaded" ? result.value : null;
  const url = address ? address.publicUrl ?? address.connectedUrl : "";
  const canTry = Boolean(address && supportedMethod && trigger.effectiveState === "Enabled" && http.reservationState === "Reserved" &&
    http.reservedEndpoint === http.proposedEndpoint && !/[{}]/.test(route) && context.http.requestResponse);
  const readDeliveries = allowed(trigger.actions, "ReadDeliveries");
  const requestSource = useMemo(() => address ? { route, method, mount: address.mount, mode: http.mode, readDeliveries } : undefined,
    [address, route, method, http.mode, readDeliveries]);
  async function copy(kind: "url" | "curl") {
    try {
      const auth = trigger.configuration.sourceAccess === "Authenticated" ? " --header 'Authorization: Bearer <ACCESS_TOKEN>'" : "";
      const body = method !== "GET" ? " --header 'Content-Type: <CONTENT_TYPE>' --data '<REQUEST_BODY>'" : "";
      const text = kind === "url" ? url : `curl --request ${method} '${url.replace(/'/g, "%27")}'${auth}${body}`;
      await copyTextToClipboard(text);
      setFeedback(kind === "url" ? "URL copied." : "cURL copied. Add your own authorization and request fields as needed.");
    } catch {
      setFeedback("Could not copy. Try again.");
    }
  }
  return <section className="wf-trigger-callout" aria-label="HTTP mode and endpoint">
    <div className="wf-trigger-callout-header"><span className="wf-trigger-callout-title"><Globe size={15} aria-hidden /><h3>HTTP entry point</h3></span></div>
    {http.reservationState !== "Reserved" ? <p className="wf-trigger-muted">Reservation: {label(http.reservationState)}. {http.reservationState === "Unreserved" ? "Enable requires an endpoint reservation." : "Review the trigger findings."}</p> : null}
    {http.reservedEndpoint && http.reservedEndpoint !== http.proposedEndpoint ? <p className="wf-trigger-muted">Proposed route: {http.proposedEndpoint || "Unavailable"}</p> : null}
    {result.state === "loading" ? <p role="status">Resolving endpoint address…</p> : null}
    {result.state === "error" ? <StudioAlert tone="warning">The endpoint address is unavailable. <StudioButton onClick={reload}>Retry</StudioButton></StudioAlert> : null}
    {url ? <p className="wf-trigger-callout-endpoint"><strong>{method}</strong><code className="wf-trigger-code">{url}</code></p> : null}
    {address && !address.publicUrl ? <p className="wf-trigger-muted">Connected backend address. Configure a public HTTP base URL if callers use a different address.</p> : null}
    {address && address.publicUrl && address.publicUrl !== address.connectedUrl ? <p className="wf-trigger-muted">Try it sends through the selected Studio backend connection: <code className="wf-trigger-code">{address.connectedUrl}</code>.</p> : null}
    <div className="wf-trigger-callout-endpoint">
      <StudioButton variant="primary" disabled={!canTry} onClick={() => setTrying(true)}>Try it</StudioButton>
      <StudioButton disabled={!url} onClick={() => void copy("url")}>Copy URL</StudioButton>
      <StudioButton disabled={!url || !supportedMethod} onClick={() => void copy("curl")}>Copy cURL</StudioButton>
    </div>
    {feedback ? <p role="status">{feedback}</p> : null}
    {!canTry && address ? <p className="wf-trigger-muted">{/[{}]/.test(route) ? "Try it requires a concrete route." : "Try it is available when the configured route is enabled and reserved on this backend."}</p> : null}
    <p>{http.mode === "WorkflowResponse" ? "One workflow owns the response" : "Acknowledge and start subscribers"}</p>
    {http.mode === "AsyncFanOut" ? <p className="wf-trigger-muted">{http.admissionPolicy === "AcceptAvailable" ? "Accept available subscribers" : "Require all subscribers"}</p> : null}
    {trying && canTry && address ? <Suspense fallback={<p role="status">Loading request editor…</p>}><HttpTestRequestDialog context={context} open artifactId={null} authoredActivityId=""
      standalone={requestSource}
      onClose={() => setTrying(false)} /></Suspense> : null}
  </section>;
}
