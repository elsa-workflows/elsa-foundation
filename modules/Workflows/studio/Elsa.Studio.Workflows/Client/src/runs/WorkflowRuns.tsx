import { useEffect, useState } from "react";
import { keepPreviousData, useQuery } from "@tanstack/react-query";
import { Activity } from "lucide-react";
import { localDateTimeToIso, resolveStudioTimeZone, useStudioPagedCollection, useStudioRouteLocation, useStudioTimeZone, type StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import { CopyableIdentifier, StatusChip, StudioAlert, StudioButton, StudioCollectionPage, StudioTimestamp, type OverflowMenuItem, type StudioActiveFilterChip } from "@elsa-workflows/studio-ui";
import { formatRunKind } from "../editor/editorHelpers";
import { executablePath } from "../executables/executableShared";
import { RunWorkflowPicker } from "../run-workflow/RunWorkflowPicker";
import { getDialogs } from "../shared/dialogs";
import { StudioLink } from "../shared/StudioLink";
import { formatDuration } from "../shared/workflowFormatting";
import { WorkflowStatusBadge } from "../shared/WorkflowStatusBadge";
import type { WorkflowInstanceSummary } from "../workflow-model/workflowTypes";
import { loadDefinitionDisplayNames } from "./definitionDisplayNames";
import { requestRetryOfRuns, supportsRetryOfRuns, type RunRetryStatus } from "./operations/parkRecoveryApi";
import { isCancellableWorkflowStatus } from "./operations/runCancellationApi";
import { useRunCancellation } from "./operations/useRunCancellation";
import { readRunListLocation, replaceRunListLocation, runListPath, type RunListLocation } from "./runListLocation";
import { deleteWorkflowInstance, listWorkflowInstances, supportsWorkflowInstanceDeletion } from "./runtimeApi";
import { hasUnattributedChildDefinition } from "./workflowInstanceInspection";

type Run = WorkflowInstanceSummary & { id: string };

/** What an action on several runs did. "failed" says what became of the runs in "failures", such as "could not be deleted". */
interface RunsResult {
  done?: string;
  failed: string;
  failures: { name: string; reason: string }[];
}

const partSize = 50;
/** As many as a confirmation can name and still be read. */
const namedRuns = 5;
/** Long enough for most retried runs to show how it went. */
const retrySettles = 2000;
const noNames: ReadonlyMap<string, string> = new Map();
const statuses = ["Pending", "Running", "Suspended", "Completed", "Faulted", "Cancelled"].map(value => ({ value, label: value }));
const views = [{ id: "all", label: "All" }, { id: "attention", label: "Needs attention", empty: "No runs need your attention right now." }];

export function WorkflowRuns({ context, navigate }: { context: StudioEndpointContext; navigate(path: string): void }) {
  const timeZone = useStudioTimeZone();
  const address = useStudioRouteLocation();
  const [location, setLocation] = useState(() => readRunListLocation(address.search));
  const [selected, setSelected] = useState<ReadonlySet<string>>(new Set());
  const [deleted, setDeleted] = useState<ReadonlySet<string>>(new Set());
  const [deleting, setDeleting] = useState(false);
  const [retrying, setRetrying] = useState(false);
  /** Runs that the list may still show as they were before their retry. */
  const [retried, setRetried] = useState<ReadonlySet<string>>(new Set());
  const [result, setResult] = useState<RunsResult | null>(null);
  const cancellation = useRunCancellation(context);

  useEffect(() => {
    const update = () => { setLocation(readRunListLocation(window.location.search)); setSelected(new Set()); clearFeedback(); };
    window.addEventListener("popstate", update);
    return () => window.removeEventListener("popstate", update);
  }, []);
  const show = (change: Partial<RunListLocation>) => {
    // Clearing every filter calls this once for each, before the state follows.
    const next = { ...readRunListLocation(window.location.search), ...change };
    setLocation(next);
    setSelected(new Set());
    clearFeedback();
    replaceRunListLocation(next);
  };

  const deletable = useQuery({ queryKey: ["workflow-run-deletion", context.baseUrl], retry: false, queryFn: () => supportsWorkflowInstanceDeletion(context) }).data ?? false;
  const retryable = useQuery({ queryKey: ["workflow-runs-retry", context.baseUrl], retry: false, queryFn: () => supportsRetryOfRuns(context) }).data ?? false;
  const list = useStudioPagedCollection(["workflow-runs", context.baseUrl, location.needsAttention, resolveStudioTimeZone(timeZone), runListPath(location)], async (cursor, signal) => {
    const request = { ...location, from: toUtc(location.from), to: toUtc(location.to), take: partSize };
    let page = await listWorkflowInstances(context, { ...request, cursor }, signal);
    // The server searches a limited number of runs at a time, which can leave a whole part empty.
    while (!page.items.length && page.nextCursor) page = await listWorkflowInstances(context, { ...request, cursor: page.nextCursor }, signal);
    return { items: page.items.map(run => ({ ...run, id: run.workflowExecutionId })), next: page.nextCursor };
  });
  useEffect(() => {
    if (!retried.size) return;
    const timer = setTimeout(async () => {
      await list.onRefresh();
      // A later retry waits for its own refresh.
      setRetried(current => current === retried ? new Set() : current);
    }, retrySettles);
    return () => clearTimeout(timer);
  }, [retried]);
  const runs = list.items.filter(run => !deleted.has(run.id));
  const definitionIds = [...new Set([
    ...runs.filter(run => !hasUnattributedChildDefinition(run)).map(run => run.definitionId),
    ...(location.definitionId ? [location.definitionId] : [])
  ])].sort();
  const names = useQuery({
    queryKey: ["workflow-run-names", context.baseUrl, definitionIds], enabled: definitionIds.length > 0, placeholderData: keepPreviousData,
    queryFn: ({ signal }) => loadDefinitionDisplayNames(context, definitionIds, signal)
  }).data ?? noNames;
  const nameOf = (run: Run) => hasUnattributedChildDefinition(run) ? "Child run" : names.get(run.definitionId) ?? run.definitionId;
  const labelOf = (run: Run) => `${nameOf(run)} (${run.id})`;

  const summarize = (targets: Run[]) => [...targets.slice(0, namedRuns).map(labelOf), ...(targets.length > namedRuns ? [`and ${targets.length - namedRuns} more`] : [])].join("\n");

  const canManage = (run: Run) => run.canManage !== false;
  const waitsForRetry = (run: Run) => run.needsAttention === true && run.status !== "Faulted";
  const canRetry = (run: Run) => retryable && canManage(run) && waitsForRetry(run) && !retried.has(run.id);
  const busy = deleting || retrying || cancellation.pending !== null;
  const clearFeedback = () => { setResult(null); cancellation.clearFeedback(); };
  const pathOf = (run: Run) => `/workflows/instances/${encodeURIComponent(run.id)}?${new URLSearchParams({ returnTo: runListPath(location) })}`;
  const open = (run: Run) => navigate(pathOf(run));

  const remove = async (targets: Run[]) => {
    clearFeedback();
    if (!await getDialogs().confirm({
      title: targets.length === 1 ? `Delete the run of ${nameOf(targets[0])}?` : `Delete ${targets.length} runs?`,
      message: `${summarize(targets)}\n\nActive runs will be stopped before deletion. This action cannot be undone.`,
      confirmLabel: "Delete", tone: "danger"
    })) return;
    setDeleting(true);
    const removed: string[] = [];
    const failures: { name: string; reason: string }[] = [];
    for (const run of targets) {
      try { await deleteWorkflowInstance(context, run.id); removed.push(run.id); }
      catch (cause) { failures.push({ name: labelOf(run), reason: cause instanceof Error ? cause.message : String(cause) }); }
    }
    setDeleted(current => new Set([...current, ...removed]));
    setSelected(current => new Set([...current].filter(id => !removed.includes(id))));
    setResult({ done: removed.length ? `${countRuns(removed.length)} deleted.` : undefined, failed: "could not be deleted", failures });
    setDeleting(false);
    await list.onRefresh();
  };
  const cancel = async (run: Run) => {
    clearFeedback();
    const outcome = await cancellation.cancel(run.id);
    if (outcome === "cancelled" || outcome === "failed") await list.onRefresh();
  };
  const retry = async (targets: Run[]) => {
    clearFeedback();
    setRetrying(true);
    const { statuses, failure } = await requestRetryOfRuns(context, targets.map(run => run.id));
    const failures = targets.filter(run => statuses.get(run.id) !== "Requested")
      .map(run => ({ name: labelOf(run), reason: describeMissingRetry(statuses.get(run.id)) ?? `Not sent. ${failure}` }));
    const requested = targets.filter(run => statuses.get(run.id) === "Requested").map(run => run.id);
    setSelected(current => new Set([...current].filter(id => !requested.includes(id))));
    setRetried(current => new Set([...current, ...requested]));
    setResult({
      done: requested.length ? `Retry requested for ${countRuns(requested.length)}. Refresh the list to see how it went.` : undefined,
      failed: [...statuses.values()].includes("Unknown") ? "could not be confirmed as retried" : "could not be retried", failures
    });
    setRetrying(false);
    await list.onRefresh();
  };
  const getActions = (run: Run): OverflowMenuItem[] => [
    { id: "executable", label: "Open executable", onSelect: () => navigate(executablePath(run.artifactId)) },
    ...(canRetry(run) ? [{ id: "retry", label: "Retry failed activities", disabled: busy, onSelect: () => { void retry([run]); } }] : []),
    ...(cancellation.supported && canManage(run) && isCancellableWorkflowStatus(run.status)
      ? [{ id: "cancel", label: "Cancel run", destructive: true, disabled: busy, onSelect: () => { void cancel(run); } }] : []),
    ...(deletable && canManage(run)
      ? [{ id: "delete", label: "Delete", destructive: true, disabled: busy, onSelect: () => { void remove([run]); } }] : [])
  ];

  const filter = (name: keyof RunListLocation, label: string) => ({ label, value: location[name], onChange: (value: string) => show({ [name]: value }) });
  const activeChips: StudioActiveFilterChip[] = location.definitionId
    ? [{
      id: "workflow",
      label: `Workflow: ${names.get(location.definitionId) ?? location.definitionId}`,
      onRemove: () => show({ definitionId: "" })
    }]
    : [];
  return <StudioCollectionPage title="Runs" description={location.needsAttention
    ? "Runs that failed, and runs with a failed activity that somebody can retry. A run that completed despite an incident is not listed."
    : "Runs of published workflows. A test run opens from the editor that started it."}
    resource={{ singular: "run", plural: "runs" }} {...list} items={runs} getKey={run => run.id} onOpen={open}
    views={{ value: location.needsAttention ? "attention" : "all", options: views, onChange: id => show({ needsAttention: id === "attention" ? "true" : "" }) }}
    activeChips={activeChips}
    filters={[
      { ...filter("definitionId", "Workflow"), control: <RunWorkflowPicker context={context} definitionId={location.definitionId} onChange={definitionId => show({ definitionId })} /> },
      { ...filter("status", "Status"), options: statuses },
      // Only a link sets the kind, such as those on Home.
      ...(location.runKind ? [{ ...filter("runKind", "Kind"), options: [{ value: location.runKind, label: formatRunKind(location.runKind) }] }] : []),
      { ...filter("from", "From"), input: "datetime-local" as const, advanced: true },
      { ...filter("to", "To"), input: "datetime-local" as const, advanced: true },
      { ...filter("workflowExecutionId", "Run ID"), input: "text" as const, advanced: true },
      { ...filter("correlationId", "Correlation ID"), input: "text" as const, advanced: true },
      { ...filter("artifactId", "Executable ID"), input: "text" as const, advanced: true }
    ]}
    selection={deletable || retryable ? {
      selected, onChange: setSelected, getLabel: labelOf, canSelect: run => deletable ? canManage(run) : canRetry(run),
      actions: chosen => <>
        {chosen.some(canRetry) ? <StudioButton disabled={busy} onClick={() => void retry(chosen.filter(canRetry))}>{retrying ? "Retrying…"
          : chosen.every(canRetry) ? "Retry failed activities" : `Retry failed activities (${chosen.filter(canRetry).length} of ${countRuns(chosen.length)})`}</StudioButton> : null}
        {deletable ? <StudioButton variant="danger" disabled={busy} onClick={() => void remove(chosen)}>{deleting ? "Deleting…" : "Delete"}</StudioButton> : null}
      </>
    } : undefined}
    rowActions={{ getLabel: labelOf, getItems: getActions }}
    notice={result ? <RunsResultNotice {...result} />
      : cancellation.feedback ? <StudioAlert tone={cancellation.feedback.tone === "error" ? "danger" : "info"}>{cancellation.feedback.text}</StudioAlert> : undefined}
    empty={{ icon: <Activity size={20} />, description: "Run a published workflow to see it here." }}
    columns={[
      { id: "workflow", header: "Workflow", render: run => <StudioLink className="studio-row-link" href={pathOf(run)} navigateToStudioPath={() => open(run)}>{nameOf(run)}</StudioLink> },
      { id: "started", header: "Started", render: run => <StudioTimestamp value={run.startedAt ?? run.createdAt} format="short" /> },
      { id: "status", header: "Status", kind: "status", render: run => <>
        <WorkflowStatusBadge status={run.status} subStatus={run.subStatus} />
        {waitsForRetry(run) ? <> <StatusChip tone={retried.has(run.id) ? "info" : "warning"}>{retried.has(run.id) ? "Retry requested" : "Retry needed"}</StatusChip></> : null}
      </> },
      { id: "duration", header: "Duration", priority: "low", render: run => formatDuration(run.startedAt ?? run.createdAt, run.completedAt ?? run.updatedAt) },
      { id: "id", header: "Run ID", priority: "low", render: run => <CopyableIdentifier label="Run ID" labelPlacement="external" value={run.id} /> }
    ]} />;
}

function describeMissingRetry(status?: RunRetryStatus) {
  switch (status) {
    case "NothingToRetry": return "No failed activity waits for a retry anymore.";
    case "NotFound": return "The run no longer exists, or you can't manage it.";
    case "Busy": return "The server is busy. Try again in a moment.";
    case "Failed": return "The server ran into an unexpected error. Its log has the details.";
    case "Unknown": return "The server didn't answer. Check the run before you try again.";
    default: return undefined;
  }
}

function countRuns(count: number) {
  return `${count} ${count === 1 ? "run" : "runs"}`;
}

function RunsResultNotice({ done, failed, failures }: RunsResult) {
  return <StudioAlert tone={failures.length ? "danger" : "info"}>
    {done}{failures.length > 0 ? `${done ? " " : ""}${countRuns(failures.length)} ${failed}.` : null}
    {failures.length > 0 ? <ul>{failures.map(failure => <li key={failure.name}>{failure.name}: {failure.reason}</li>)}</ul> : null}
  </StudioAlert>;
}

function toUtc(value: string) {
  return value ? new Date(localDateTimeToIso(value)).toISOString() : undefined;
}
