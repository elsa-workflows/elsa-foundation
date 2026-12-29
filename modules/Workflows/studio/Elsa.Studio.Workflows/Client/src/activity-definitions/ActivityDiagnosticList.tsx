import { AlertCircle, AlertTriangle, Info, LocateFixed } from "lucide-react";
import type { StudioActivityDiagnostic, StudioActivityDiagnosticFocusResult } from "@elsa-workflows/studio-sdk";
import { activityDiagnosticSeverity } from "./activityDiagnosticSeverity";

type DiagnosticTone = "error" | "warning" | "info";

export function ActivityDiagnosticList({
  diagnostics,
  onFocus,
  label = "Structured diagnostics"
}: {
  diagnostics: StudioActivityDiagnostic[];
  onFocus(diagnostic: StudioActivityDiagnostic, trigger: HTMLButtonElement): Promise<StudioActivityDiagnosticFocusResult>;
  label?: string;
}) {
  return <ol className="ad-diagnostic-list" aria-label={label}>
    {diagnostics.map((diagnostic, index) => <DiagnosticItem
      key={`${safeDiagnosticCode(diagnostic.code)}:${index}`}
      diagnostic={diagnostic}
      onFocus={onFocus}
    />)}
  </ol>;
}

function DiagnosticItem({
  diagnostic,
  onFocus
}: {
  diagnostic: StudioActivityDiagnostic;
  onFocus(diagnostic: StudioActivityDiagnostic, trigger: HTMLButtonElement): Promise<StudioActivityDiagnosticFocusResult>;
}) {
  const code = safeDiagnosticCode(diagnostic.code);
  const severity = safeSeverity(diagnostic.severity);
  const context = diagnosticContext(diagnostic);
  const action = diagnostic.metadata?.actionLabel?.trim();

  return <li tabIndex={-1} className={`ad-diagnostic-item is-${severity}`}>
    <div className="ad-diagnostic-item-heading">
      <span className="ad-diagnostic-severity">{severityIcon(severity)} {severityLabel(severity)}</span>
      <code className="ad-diagnostic-code">{code}</code>
    </div>
    <p>{diagnostic.message}</p>
    {diagnostic.remediation ? <p className="ad-diagnostic-guidance"><strong>Guidance:</strong> {diagnostic.remediation}</p> : null}
    <span className="ad-diagnostic-subject">{context}</span>
    <button
      type="button"
      aria-label={action && action.length <= 80 ? action : `Focus ${code}`}
      onClick={event => void onFocus(diagnostic, event.currentTarget)}
    >
      <LocateFixed size={15} aria-hidden /> {action && action.length <= 80 ? action : "Go to setting"}
    </button>
  </li>;
}

function safeSeverity(severity: string): DiagnosticTone {
  if (activityDiagnosticSeverity(severity) === "Error") return "error";
  if (activityDiagnosticSeverity(severity) === "Warning") return "warning";
  return "info";
}

function severityIcon(severity: DiagnosticTone) {
  if (severity === "error") return <AlertCircle size={15} aria-hidden />;
  if (severity === "warning") return <AlertTriangle size={15} aria-hidden />;
  return <Info size={15} aria-hidden />;
}

function severityLabel(severity: DiagnosticTone) {
  return severity.charAt(0).toUpperCase() + severity.slice(1);
}

export function safeDiagnosticCode(code: string) {
  return /^[a-z0-9][a-z0-9._-]{0,127}$/.test(code) ? code : "activity.validation.issue";
}

function diagnosticContext(diagnostic: StudioActivityDiagnostic) {
  const revision = typeof diagnostic.subject.revision === "number" ? ` · revision ${diagnostic.subject.revision}` : "";
  const dependencyCount = diagnostic.location?.dependencyPath?.length ?? 0;
  const originCount = diagnostic.location?.nodeOrigin?.length ?? 0;
  const dependency = dependencyCount ? ` · dependency path with ${dependencyCount} authorized step${dependencyCount === 1 ? "" : "s"}` : "";
  const origin = originCount ? ` · ${originCount} origin segment${originCount === 1 ? "" : "s"}` : "";
  return `${diagnostic.subject.kind}${revision}${dependency}${origin}`;
}
