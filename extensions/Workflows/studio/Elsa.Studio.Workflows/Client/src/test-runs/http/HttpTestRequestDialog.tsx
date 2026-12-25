import { useCallback, useEffect, useId, useRef, useState } from "react";
import { AlertCircle, LoaderCircle } from "lucide-react";
import type { StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import { StudioButton, StudioDialog, StudioDialogFooter, StudioResultState, StudioField } from "@elsa-workflows/studio-ui";
import { copyTextToClipboard } from "../../editor/editorHelpers";
import { EditableCombobox } from "../../shared/EditableCombobox";
import { HttpRequestHeadersEditor } from "./HttpRequestHeadersEditor";
import { makeHttpTestRequestHeaders, type HttpTestRequestHeader } from "./httpTestRequestHeaders";
import { HttpMessageBodyEditor } from "./HttpMessageBodyEditor";
import { HttpTestResponse, type HttpTestResult } from "./HttpTestResponse";
import { getExecutable, getExecutableInputSources } from "../../runs/runtimeApi";
import {
  describeHttpEndpointAcceptedResponse,
  findPublishedHttpEndpoint,
  formatHttpTestRequestAsCurl,
  getWorkflowHttpBasePath,
  makeInitialHttpTestEndpointPath,
  publishedHttpEndpointInputsUnavailableMessage,
  publishedHttpEndpointLiteralsMissingMessage,
  readHttpEndpointResponseMetadata,
  readHttpEndpointExecutionId,
  resolveHttpTestEndpointPath,
  type PublishedHttpEndpoint
} from "./httpTestRequest";
import "./HttpTestRequestDialog.css";

type HttpTestLoadFailure = "missing-literals" | "publish-required" | "error" | "";

const contentTypeSuggestions = [
  "application/json",
  "text/plain",
  "text/html",
  "application/xml",
  "application/x-www-form-urlencoded",
  "application/octet-stream"
];

const exampleJson = `{
  "name": "Ada Lovelace"
}`;
// Leave room for the default 30-second server deadline to return its HTTP 408 response.
const requestTimeoutMs = 35_000;

export function HttpTestRequestDialog({
  context,
  open,
  artifactId,
  authoredActivityId,
  onClose,
  onPublishDraft,
  onOpenPublishedVersion,
  publicationUnavailableReason,
  standalone
}: {
  context: StudioEndpointContext;
  open: boolean;
  artifactId: string | null;
  authoredActivityId: string;
  onClose(): void;
  onPublishDraft?(): void;
  onOpenPublishedVersion?(): void;
  publicationUnavailableReason?: string;
  standalone?: { route: string; method: string; mount: string; mode: "WorkflowResponse" | "AsyncFanOut"; readDeliveries: boolean };
}) {
  const formId = useId();
  const activeRequest = useRef<AbortController | null>(null);
  const sending = useRef(false);
  const [loading, setLoading] = useState(false);
  const [loadError, setLoadError] = useState("");
  const [loadFailure, setLoadFailure] = useState<HttpTestLoadFailure>("");
  const [endpoint, setEndpoint] = useState<PublishedHttpEndpoint | null>(null);
  const [workflowHttpBasePath, setWorkflowHttpBasePath] = useState<string | null>(null);
  const [path, setPath] = useState("");
  const [method, setMethod] = useState("");
  const [query, setQuery] = useState("");
  const [requestBody, setRequestBody] = useState(exampleJson);
  const [contentType, setContentType] = useState("application/json");
  const [requestHeaders, setRequestHeaders] = useState<HttpTestRequestHeader[]>([]);
  const [requestError, setRequestError] = useState("");
  const [copyStatus, setCopyStatus] = useState("");
  const [result, setResult] = useState<HttpTestResult | null>(null);
  const [isSending, setIsSending] = useState(false);

  const close = useCallback(() => {
    const request = activeRequest.current;
    activeRequest.current = null;
    sending.current = false;
    setIsSending(false);
    request?.abort();
    onClose();
  }, [onClose]);

  useEffect(() => {
    if (!open) {
      activeRequest.current?.abort();
      return;
    }
    let active = true;
    setEndpoint(null);
    setWorkflowHttpBasePath(null);
    setLoadError("");
    setLoadFailure("");
    setRequestError("");
    setCopyStatus("");
    setResult(null);
    setRequestHeaders([]);
    setQuery("");
    if (standalone) {
      setLoading(false);
      setWorkflowHttpBasePath(standalone.mount);
      setEndpoint({ authoredActivityId: "", routeTemplate: standalone.route, supportedMethods: [standalone.method], responseMode: standalone.mode === "AsyncFanOut" ? "async" : "sync" });
      setPath(standalone.route);
      setMethod(standalone.method);
      setRequestBody("");
      setContentType("application/json");
      return () => { active = false; };
    }
    if (!artifactId) {
      setLoadError("Publish this workflow before testing its HTTP endpoint.");
      setLoadFailure("publish-required");
      return () => { active = false; };
    }

    setLoading(true);
    void (async () => {
      try {
        const [executable, configuredBasePath] = await Promise.all([
          getExecutable(context, artifactId),
          getWorkflowHttpBasePath(context)
        ]);
        if (!active) return;
        setWorkflowHttpBasePath(configuredBasePath);
        const sourceReferenceId = executable.chosenReference?.sourceReferenceId;
        if (!sourceReferenceId) throw new Error(publishedHttpEndpointInputsUnavailableMessage);

        const inputSources = await getExecutableInputSources(context, artifactId, sourceReferenceId).catch(() => {
          throw new Error(publishedHttpEndpointInputsUnavailableMessage);
        });
        if (!active) return;
        const selected = findPublishedHttpEndpoint(executable, authoredActivityId, inputSources);
        if (!selected) {
          setLoadError(publishedHttpEndpointLiteralsMissingMessage);
          setLoadFailure("missing-literals");
          return;
        }
        setEndpoint(selected);
        setPath(makeInitialHttpTestEndpointPath(selected.routeTemplate));
        setMethod(selected.supportedMethods.includes("POST") ? "POST" : selected.supportedMethods[0]);
        setRequestBody(exampleJson);
        setContentType("application/json");
      } catch (error) {
        if (active) {
          setLoadError(error instanceof Error ? error.message : "Studio could not load the published workflow endpoint.");
          setLoadFailure("error");
        }
      } finally {
        if (active) setLoading(false);
      }
    })();

    return () => { active = false; };
  }, [artifactId, authoredActivityId, context, open, standalone]);

  useEffect(() => () => {
    activeRequest.current?.abort();
    activeRequest.current = null;
  }, []);

  const bodyDisabled = method === "GET" || method === "HEAD";

  const buildRequest = (mount: string) => {
    const route = standalone ? standalone.route : path;
    const requestRoute = standalone && query.trim() ? `${route}?${new URLSearchParams(query).toString()}` : route;
    return {
      path: resolveHttpTestEndpointPath(context.baseUrl, requestRoute, mount),
      headers: makeHttpTestRequestHeaders(requestHeaders, bodyDisabled ? null : contentType, context.headers),
      body: bodyDisabled || requestBody === "" ? undefined : requestBody
    };
  };

  const copyRequest = async (format: "url" | "curl") => {
    if (!workflowHttpBasePath || !method) return;
    setCopyStatus("");
    setRequestError("");
    try {
      const request = buildRequest(workflowHttpBasePath);
      const url = new URL(request.path, context.baseUrl).href;
      await copyTextToClipboard(format === "url" ? url : formatHttpTestRequestAsCurl(url, method, request.headers, request.body));
      setCopyStatus(format === "url" ? "URL copied." : "cURL copied without Studio's sign-in.");
    } catch (error) {
      setRequestError(error instanceof Error ? error.message : "Could not copy the request. Try again.");
    }
  };

  const sendRequest = async () => {
    if (sending.current || !endpoint || !workflowHttpBasePath || !method) return;
    setCopyStatus("");
    setResult(null);
    const send = context.http.requestResponse;
    if (!send) {
      setRequestError("This Studio connection cannot send requests while preserving the backend response. Refresh Studio and try again.");
      return;
    }

    let request: ReturnType<typeof buildRequest>;
    try {
      request = buildRequest(workflowHttpBasePath);
    } catch (error) {
      setRequestError(error instanceof Error ? error.message : "Enter a valid path on the configured backend.");
      return;
    }

    const controller = new AbortController();
    activeRequest.current = controller;
    sending.current = true;
    setIsSending(true);
    setRequestError("");
    let timedOut = false;
    const timeout = window.setTimeout(() => {
      timedOut = true;
      controller.abort();
    }, requestTimeoutMs);

    try {
      // `context.http` keeps Studio's configured auth and credentials transport. This endpoint returns
      // workflow output, so retain the raw response instead of passing it through the JSON API parser.
      const response = await send.call(context.http, request.path, {
        method,
        headers: request.headers,
        body: request.body,
        cache: "no-store",
        retryOnUnauthorized: false,
        signal: controller.signal,
        // The dialog timer also covers reading the response body. Give the SDK's request timer a little
        // extra room so the dialog can present one consistent timeout for the full exchange.
        timeoutMs: requestTimeoutMs + 1_000,
        redirect: "manual"
      });
      if (response.type === "opaqueredirect") {
        throw new Error("The workflow redirected this request, but the browser does not expose the redirect response. Studio does not follow workflow redirects.");
      }
      const body = await response.text();
      if (activeRequest.current !== controller) return;
      const responseMetadata = !standalone && response.status === 202 ? readHttpEndpointResponseMetadata(body) : null;
      let deliveryId: string | undefined;
      if (standalone?.mode === "AsyncFanOut" && standalone.readDeliveries && response.status === 202) {
        try {
          const receipt = JSON.parse(body);
          if (typeof receipt.deliveryId === "string" && receipt.deliveryId && ["Accepted", "PartiallyAccepted"].includes(receipt.admission)) deliveryId = receipt.deliveryId;
        } catch { /* The raw response remains visible. */ }
      }
      setResult({
        status: response.status,
        statusText: response.statusText,
        contentType: response.headers.get("content-type") || "",
        headers: [...response.headers.entries()],
        body,
        responseReason: responseMetadata?.reason,
        deliveryId,
        standalone: Boolean(standalone),
        workflowExecutionId: response.headers.get("x-elsa-workflow-instance-id")?.trim()
          || (responseMetadata ? readHttpEndpointExecutionId(body) : null),
        acceptedMessage: response.status === 202
          ? standalone ? standalone.mode === "AsyncFanOut" ? "Delivery accepted. Subscriber workflows may still be running." : null : describeHttpEndpointAcceptedResponse(responseMetadata)
          : null
      });
    } catch (error) {
      if (activeRequest.current === controller && timedOut) {
        setRequestError(`The HTTP request took longer than ${requestTimeoutMs / 1000} seconds. The published workflow may still be running.`);
      } else if (activeRequest.current === controller && !controller.signal.aborted) {
        setRequestError(error instanceof Error ? error.message : "Studio could not send the HTTP request.");
      }
    } finally {
      window.clearTimeout(timeout);
      if (activeRequest.current === controller) {
        activeRequest.current = null;
        sending.current = false;
        setIsSending(false);
      }
    }
  };

  if (!open) return null;

  const currentRequestPath = path.trim();

  return (
    <StudioDialog open title={standalone ? "Try HTTP trigger" : "Send an HTTP test request"} closeLabel="Close test request" size="wide" className="wf-http-test-dialog"
      description={standalone ? "This sends a live request to the enabled trigger and can start workflows. Review the request before sending." : "Uses the published endpoint’s methods and settings. Publish draft changes before testing them."} onClose={close}
      onEscapeKeyDown={event => {
        if (event.target instanceof Element && event.target.closest('[role="combobox"][aria-expanded="true"], .cm-content')) event.preventDefault();
      }}
      footer={endpoint ? <StudioDialogFooter onCancel={close} cancelLabel="Close"
        leading={<>
          <StudioButton disabled={!currentRequestPath} onClick={() => void copyRequest("url")}>Copy URL</StudioButton>
          <StudioButton disabled={!currentRequestPath} onClick={() => void copyRequest("curl")}>Copy cURL</StudioButton>
          <span className="wf-http-test-copy-status" role="status">{copyStatus}</span>
        </>}
        confirmLabel={isSending ? "Sending request…" : "Send request"} confirmDisabled={!currentRequestPath || isSending}
        confirmProps={{ form: formId }} /> : undefined}>
      <div className="wf-http-test-body">
        {loading ? <p className="wf-http-test-state" role="status"><LoaderCircle size={16} className="wf-http-test-spinner" /> Loading published endpoint…</p> : null}
        {loadError && (loadFailure === "missing-literals" || loadFailure === "publish-required") ? (
          <StudioResultState
            headingLevel={3}
            tone="danger"
            icon={<AlertCircle size={18} aria-hidden="true" />}
            title={loadFailure === "publish-required" ? publicationUnavailableReason ? "Published endpoint unavailable" : "Publish this workflow" : "Cannot build a test request"}
            description={loadFailure === "publish-required" && publicationUnavailableReason ? publicationUnavailableReason : loadError}
            actions={httpTestRecoveryAction({ loadFailure, onPublishDraft, onOpenPublishedVersion, publicationUnavailableReason })}
          />
        ) : null}
        {loadError && loadFailure === "error" ? <p className="wf-http-test-error" role="alert">{loadError}</p> : null}

        {endpoint ? (
          <form id={formId} onSubmit={event => { event.preventDefault(); void sendRequest(); }}>
            <div className="wf-http-test-request-line">
              <StudioField className="wf-form-field wf-http-test-method" label={<><span>Method</span></>}><select aria-label="HTTP method" value={method} disabled={isSending} onChange={event => setMethod(event.target.value)}>
                  {endpoint.supportedMethods.map(supportedMethod => <option key={supportedMethod} value={supportedMethod}>{supportedMethod}</option>)}
                </select></StudioField>
              <div className="wf-form-field wf-http-test-path">
                <span>Request path</span>
                <div className="wf-http-test-path-input">
                  <StudioField label="Workflow HTTP mount"><input
                    className="wf-http-test-mount"
                    aria-label="Workflow HTTP mount"
                    value={workflowHttpBasePath ?? ""}
                    size={(workflowHttpBasePath?.length ?? 0) + 1}
                    readOnly
                    spellCheck={false}
                  /></StudioField>
                  <StudioField label="Endpoint path"><input
                    aria-label="Endpoint path"
                    aria-describedby="http-test-path-hint"
                    value={path}
                    readOnly={Boolean(standalone)}
                    disabled={isSending}
                    autoCapitalize="off"
                    autoCorrect="off"
                    spellCheck={false}
                    onChange={event => setPath(event.target.value)}
                    placeholder="/orders/1"
                  /></StudioField>
                </div>
              </div>
            </div>
            <p id="http-test-path-hint" className="wf-http-test-hint">{standalone ? "The configured trigger route and method are fixed." : "Edit the endpoint path. The HTTP mount is fixed by the server."}</p>
            {standalone ? <StudioField label="Query parameters" description="Optional query string in name=value format."><input value={query} disabled={isSending} onChange={event => setQuery(event.target.value)} placeholder="name=value" /></StudioField> : null}

            <HttpRequestHeadersEditor rows={requestHeaders} disabled={isSending} onChange={setRequestHeaders} />

            {standalone && bodyDisabled ? <p className="wf-http-test-hint">GET and HEAD requests do not send a body.</p> : <>
            <EditableCombobox
                className="wf-form-field wf-http-test-content-type"
                label="Request content type"
                value={contentType}
                suggestions={contentTypeSuggestions}
                disabled={bodyDisabled || isSending}
                onChange={setContentType}
                spellCheck={false}
              />
            <div className="wf-form-field wf-http-test-body-editor">
              <span>Request body</span>
              <HttpMessageBodyEditor
                label="Request body"
                contentType={contentType}
                value={requestBody}
                readOnly={bodyDisabled || isSending}
                onChange={setRequestBody}
              />
              {bodyDisabled ? <small>GET and HEAD requests do not send a body.</small> : <small>You can edit this example to test your own request.</small>}
            </div>
            </>}
          </form>
        ) : null}

        {requestError ? <p className="wf-http-test-error" role="alert">{requestError}</p> : null}
        {result ? <HttpTestResponse result={result} context={context} /> : null}
      </div>
    </StudioDialog>
  );
}

function httpTestRecoveryAction({
  loadFailure,
  onPublishDraft,
  onOpenPublishedVersion,
  publicationUnavailableReason
}: {
  loadFailure: HttpTestLoadFailure;
  onPublishDraft?(): void;
  onOpenPublishedVersion?(): void;
  publicationUnavailableReason?: string;
}) {
  if (onPublishDraft && !publicationUnavailableReason) {
    return <StudioButton variant="primary" onClick={onPublishDraft}>Publish draft</StudioButton>;
  }
  if (onOpenPublishedVersion && loadFailure === "missing-literals") {
    return <StudioButton variant="primary" onClick={onOpenPublishedVersion}>Open published version</StudioButton>;
  }
  return null;
}
