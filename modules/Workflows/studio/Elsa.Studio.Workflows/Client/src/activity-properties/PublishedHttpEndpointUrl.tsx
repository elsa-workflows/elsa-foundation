import { useEffect, useState } from "react";
import { Copy } from "lucide-react";
import type { StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import { StudioButton } from "@elsa-workflows/studio-ui";
import { copyTextToClipboard } from "../editor/editorHelpers";
import type { LiveWorkflowPublication } from "../editor/workflowPublicationStatus";
import { loadPublishedHttpEndpoint } from "../test-runs/http/loadPublishedHttpEndpoint";
import { resolveWorkflowHttpAddress } from "../test-runs/http/workflowHttpAddress";

type PublishedAddress = {
  url: string;
  methods: string[];
  isTemplate: boolean;
};

export function PublishedHttpEndpointUrl({ context, publication, activityId, showChannel }: {
  context: StudioEndpointContext;
  publication: LiveWorkflowPublication;
  activityId: string;
  showChannel: boolean;
}) {
  const [address, setAddress] = useState<PublishedAddress | null>(null);
  const [failed, setFailed] = useState(false);
  const [attempt, setAttempt] = useState(0);
  const [feedback, setFeedback] = useState("");
  useEffect(() => {
    let active = true;
    setAddress(null);
    setFailed(false);
    setFeedback("");
    void (async () => {
      try {
        const endpoint = await loadPublishedHttpEndpoint(context, publication.artifactId, activityId, publication);
        if (!active || !endpoint) return;
        const resolved = await resolveWorkflowHttpAddress(context, endpoint.routeTemplate);
        if (active) setAddress({
          url: resolved.publicUrl ?? resolved.connectedUrl,
          methods: endpoint.supportedMethods,
          isTemplate: resolved.isTemplate
        });
      } catch {
        if (active) setFailed(true);
      }
    })();
    return () => { active = false; };
  }, [context, publication, activityId, attempt]);

  if (!address && !failed) return null;

  const label = showChannel ? `Published URL in ${publication.slotName}` : "Published URL";
  async function copyUrl(url: string) {
    try {
      await copyTextToClipboard(url);
      setFeedback("URL copied.");
    } catch {
      setFeedback("Could not copy the URL. Try again.");
    }
  }

  return <section className="wf-published-http-url" aria-label={label}>
    <strong>{label}</strong>
    {address ? <>
      <span className="wf-muted">{address.methods.join(", ")}</span>
      <code>{address.url}</code>
      {address.isTemplate ? <small>Replace the route placeholders with values before sending a request.</small> : null}
      {!address.methods.includes("GET") ? <small>Use an HTTP client to send this request.</small> : null}
      <div className="wf-published-http-url-actions">
        <StudioButton onClick={() => void copyUrl(address.url)}>
          <Copy size={14} aria-hidden />
          {address.isTemplate ? "Copy URL template" : "Copy URL"}
        </StudioButton>
        <span role="status">{feedback}</span>
      </div>
    </> : <>
      <small>Studio couldn’t read the published address.</small>
      <StudioButton onClick={() => setAttempt(value => value + 1)}>Retry</StudioButton>
    </>}
  </section>;
}
