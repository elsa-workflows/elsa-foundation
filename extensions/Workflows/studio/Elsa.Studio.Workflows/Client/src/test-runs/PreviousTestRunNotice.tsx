import { StudioAlert, StudioButton } from "@elsa-workflows/studio-ui";
import type { useTestRunRestoration } from "./useTestRunRestoration";

/** Offers the test run of before the page was reloaded. */
export function PreviousTestRunNotice({ restoration, onShow, onOpenRun }: {
  restoration: ReturnType<typeof useTestRunRestoration>;
  onShow(): void;
  onOpenRun(workflowExecutionId: string): void;
}) {
  const { receipt } = restoration;
  if (!receipt) return null;
  return <div className="wf-previous-test-run" role="group" aria-label="Previous Test Run">
    <StudioAlert tone={restoration.message ? "warning" : undefined}>{restoration.expired
      ? "Your previous test run has expired."
      : restoration.message || "You have a previous test run of this workflow."}</StudioAlert>
    <div className="wf-runtime-actions">
      {restoration.expired ? null : <StudioButton size="sm" disabled={restoration.pending} onClick={onShow}>{restoration.pending ? "Checking…" : "Show it"}</StudioButton>}
      {receipt.workflowExecutionId && !restoration.expired ? <StudioButton size="sm" onClick={() => onOpenRun(receipt.workflowExecutionId!)}>Open run</StudioButton> : null}
      <StudioButton size="sm" variant="ghost" onClick={restoration.dismiss}>Dismiss</StudioButton>
    </div>
  </div>;
}
