import React, { useEffect, useRef, useState } from "react";
import { StatusChip, StudioAlert, StudioButton, StudioField, StudioPageSection, TechnicalDetails } from "@elsa-workflows/studio-ui";
import { FactTable } from "../FactTable";
import { cleanUp, type CleanupReport, type RetentionPolicy } from "./moduleManagementApi";
import type { PackageActions } from "./PackageFeedsPage";

/** The server cleans up on its own, by rules that only its configuration can change. */
export function ServerCleanupSection({ policy }: { policy: RetentionPolicy }) {
  if (policy.status !== undefined) return null;
  const rules = [
    policy.retainLastNVersions === null ? null : `the last ${versions(policy.retainLastNVersions)} of each package`,
    policy.retainYoungerThanDays === null ? null : `every version younger than ${policy.retainYoungerThanDays} days`
  ].filter(Boolean);
  return <StudioPageSection title="Cleanup"><p className="package-note">The server keeps {rules.length ? rules.join(", and ") : "all versions"}.</p></StudioPageSection>;
}

/** Deletes versions that Studio no longer uses. The number to keep is saved with the page. */
export function PackageCleanupSection({ actions: { api, registry, canManage, run, confirm, busy }, count, dirty, onCountChange }: {
  actions: PackageActions;
  count: string;
  dirty: boolean;
  /** Left out for a user who can't change the number. */
  onCountChange?(count: string): void;
}) {
  const [report, setReport] = useState<CleanupReport | null>(null);
  const resultRef = useRef<HTMLDivElement>(null);
  // The result appears below the button, often outside the visible part of the page.
  useEffect(() => { if (report) resultRef.current?.scrollIntoView?.({ block: "nearest" }); }, [report]);
  const keepsAll = count === "";
  const blocked = busy || dirty || keepsAll;
  const deletable = report?.mode === "Preview" ? report.candidates.filter(item => item.classification === "Eligible") : [];
  const ready = report !== null && isReady(report);

  const preview = () => run("The cleanup could not be previewed.", async () => {
    setReport(null);
    setReport(await cleanUp(api.host.http));
  });

  const execute = (agreed: CleanupReport) => run("The cleanup did not run.", async () => {
    const confirmed = await confirm({
      title: "Delete unused versions?", tone: "danger", confirmLabel: "Delete",
      message: `Studio deletes ${versions(deletable.length, "unused ")}. It checks again first, and keeps a version that is in use by then.`
    });
    if (!confirmed) return;
    setReport(null);
    const result = await cleanUp(api.host.http, agreed);
    setReport(result);
    if (result.status === "Completed") api.notifications?.notify({ level: "success", title: `${versions(deletedIn(result))} deleted.` });
  });

  return <StudioPageSection title="Cleanup" description="After an update, the old version of a package stays on disk. Cleanup deletes old versions that Studio no longer uses."
    actions={canManage && registry.capabilities.canPrunePackages ? <StudioButton aria-disabled={blocked} onClick={() => { if (!blocked) void preview(); }}>Preview cleanup</StudioButton> : null}>
    {registry.retentionPolicy.status !== "Supported" && onCountChange ? <StudioAlert tone="warning">The configured cleanup rules are from an older version and no longer work. Save a number here to replace them.</StudioAlert> : null}
    <StudioField label="Old versions to keep of each package" description={onCountChange ? "Leave this empty to keep them all. Save a change before you preview the cleanup." : undefined}>
      <input inputMode="numeric" value={count} readOnly={!onCountChange} placeholder="All" onChange={event => onCountChange?.(event.target.value.trim())} />
    </StudioField>
    {report && !dirty ? <div ref={resultRef} className="package-cleanup-report" role="region" aria-label="Cleanup result">
      <StudioAlert tone={report.mode === "Preview" ? ready ? "info" : "warning" : report.status === "Completed" ? "success" : "warning"}>{summaryOf(report, deletable.length)}</StudioAlert>
      {report.candidates.length ? <FactTable label="Cleanup result" headers={["Package", "Version", "Result"]}
        rows={report.candidates.map(item => [item.install.packageId, item.install.version, <Outcome report={report} item={item} />])} /> : null}
      {ready && deletable.length ? <StudioButton variant="danger" aria-disabled={busy} onClick={() => { if (!busy) void execute(report); }}>Delete {versions(deletable.length)}</StudioButton> : null}
      <CleanupDetails report={report} />
    </div> : null}
  </StudioPageSection>;
}

const versions = (count: number, kind = "") => count === 1 ? `1 ${kind}version` : `${count} ${kind}versions`;
const deletedIn = (report: CleanupReport) => report.candidates.filter(item => item.physicalOutcome === "Deleted").length;

/** Whether Studio knows enough to delete. It can recover from use records that a stopped process left behind. */
function isReady(report: CleanupReport) {
  const protectionKnown = report.protectionKnowledge === "Known"
    || (report.diagnostics.length > 0 && report.diagnostics.every(item => item.code === "StaleGraphUseRequiresRecovery"));
  return report.mode === "Preview" && report.status === "Preview" && report.inventoryComplete && report.rootIdentity !== null && report.enrollmentEpoch !== null && protectionKnown;
}

function summaryOf(report: CleanupReport, deletable: number) {
  if (report.mode === "Preview") {
    if (report.diagnostics.some(item => item.code === "EnrollmentRequired")) return "Cleanup is not set up yet. An administrator must first prepare the package store on the Studio host.";
    if (!isReady(report)) return "Studio can't clean up safely, because it does not know for sure which versions are in use. Ask an administrator to look at the technical details.";
    return deletable ? `${versions(deletable)} can be deleted. Nothing is deleted yet.` : "There is nothing to clean up.";
  }
  if (report.status === "Completed") return `${versions(deletedIn(report))} deleted.`;
  return deletedIn(report) ? `The cleanup stopped after it deleted ${versions(deletedIn(report))}. Preview it again to see what is left.` : "The cleanup stopped before it deleted anything. Preview it again.";
}

function Outcome({ report, item }: { report: CleanupReport; item: CleanupReport["candidates"][number] }) {
  if (item.physicalOutcome === "Deleted") return <StatusChip tone="success">Deleted</StatusChip>;
  if (item.classification === "Eligible") return report.mode === "Preview" ? <StatusChip tone="warning">Can be deleted</StatusChip> : <StatusChip tone="danger">Not deleted</StatusChip>;
  return <StatusChip tone="neutral">Kept</StatusChip>;
}

function CleanupDetails({ report }: { report: CleanupReport }) {
  const lines = [
    ...report.diagnostics.map(item => `${item.code}: ${item.message}`),
    ...report.inventoryIssues.map(item => `${item.relativePath || "Package store"}: ${item.reason}`),
    ...report.candidates.flatMap(({ install, reasons, diagnostic }) => [...reasons, diagnostic?.message].filter(Boolean).map(reason => `${install.packageId} ${install.version}: ${reason}`))
  ];
  return lines.length ? <TechnicalDetails><ul>{lines.map((line, index) => <li key={index}>{line}</li>)}</ul></TechnicalDetails> : null;
}
