import { useEffect, useState } from "react";
import { keepPreviousData, useQuery } from "@tanstack/react-query";
import { Activity } from "lucide-react";
import { localDateTimeToIso, resolveStudioTimeZone, useStudioPagedCollection, useStudioRouteLocation, useStudioTimeZone, type StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import { CopyableIdentifier, StatusChip, StudioAlert, StudioButton, StudioCollectionPage, StudioTimestamp, type OverflowMenuItem } from "@elsa-workflows/studio-ui";
import { formatRunKind } from "../editor/editorHelpers";
import { executablePath } from "../executables/executableShared";
import { RunWorkflowPicker } from "../run-workflow/RunWorkflowPicker";
import { getDialogs } from "../shared/dialogs";
import { StudioLink } from "../shared/StudioLink";
import { formatDuration } from "../shared/workflowFormatting";
import { WorkflowStatusBadge } from "../shared/WorkflowStatusBadge";
import type { WorkflowInstanceSummary } from "../workflow-model/workflowTypes";
import { loadDefinitionDisplayNames } from "./definitionDisplayNames";
import { isCancellableWorkflowStatus } from "./operations/runCancellationApi";
import { useRunCancellation } from "./operations/useRunCancellation";
import { readRunListLocation, replaceRunListLocation, runListPath, type RunListLocation } from "./runListLocation";
import { deleteWorkflowInstance, listWorkflowInstances, supportsWorkflowInstanceDeletion, supportsWorkflowInstanceHealthFilter } from "./runtimeApi";
import { hasUnattributedChildDefinition } from "./workflowInstanceInspection";

type Run = WorkflowInstanceSummary & { id: string };

const partSize = 50;
/** As many as a confirmation can name and still be read. */
const namedRuns = 5;
const noNames: ReadonlyMap<string, string> = new Map();
const statuses = ["Pending", "Running", "Suspended", "Completed", "Faulted", "Cancelled"].map(value => ({ value, label: value }));
const views = [{ id: "all", label: "All" }, { id: "active", label: "Needs attention" }, { id: "blocking", label: "Needs intervention" }];

export function WorkflowRuns({ context, navigate }: { context: StudioEndpointContext; navigate(path: string): void }) {
  const timeZone = useStudioTimeZone();
  const address = useStudioRouteLocation();
  const [location, setLocation] = useState(() => readRunListLocation(address.search));
  const [selected, setSelected] = useState<ReadonlySet<string>>(new Set());
  const [deleted, setDeleted] = useState<ReadonlySet<string>>(new Set());
  const [deleting, setDeleting] = useState(false);
  const [deletion, setDeletion] = useState<{ count: number; failures: { name: string; reason: string }[] } | null>(null);
  const cancellation = useRunCancellation(context);

  useEffect(() => {
    const update = () => { setLocation(readRunListLocation(window.location.search)); setSelected(new Set()); };
    window.addEventListener("popstate", update);
    return () => window.removeEventListener("popstate", update);
  }, []);
  const show = (change: Partial<RunListLocation>) => {
    // Clearing every filter calls this once for each, before the state follows.
    const next = { ...readRunListLocation(window.location.search), ...change };
    setLocation(next);
    setSelected(new Set());
    replaceRunListLocation(next);
  };

  const deletable = useQuery({ queryKey: ["workflow-run-deletion", context.baseUrl], retry: false, queryFn: () => supportsWorkflowInstanceDeletion(context) }).data ?? false;
  const countsIncidents = useQuery({ queryKey: ["workflow-run-health", context.baseUrl], retry: false, queryFn: () => supportsWorkflowInstanceHealthFilter(context) }).data;
  // A host that does not count incidents can neither show nor filter by them, also when a link asks for it.
  const applied = countsIncidents === false ? { ...location, incidentHealth: "" } : location;
  const list = useStudioPagedCollection(["workflow-runs", context.baseUrl, applied.incidentHealth, resolveStudioTimeZone(timeZone), runListPath(applied)], async (cursor, signal) => {
    const request = { ...applied, from: toUtc(location.from), to: toUtc(location.to), take: partSize };
    let page = await listWorkflowInstances(context, { ...request, cursor }, signal);
    // The server searches a limited number of runs at a time, which can leave a whole part empty.
    while (!page.items.length && page.nextCursor) page = await listWorkflowInstances(context, { ...request, cursor: page.nextCursor }, signal);
    return { items: page.items.map(run => ({ ...run, id: run.workflowExecutionId })), next: page.nextCursor };
  });
  const runs = list.items.filter(run => !deleted.has(run.id));
  const definitionIds = [...new Set(runs.filter(run => !hasUnattributedChildDefinition(run)).map(run => run.definitionId))].sort();
  const names = useQuery({
    queryKey: ["workflow-run-names", context.baseUrl, definitionIds], enabled: definitionIds.length > 0, placeholderData: keepPreviousData,
    queryFn: ({ signal }) => loadDefinitionDisplayNames(context, definitionIds, signal)
  }).data ?? noNames;
  const nameOf = (run: Run) => hasUnattributedChildDefinition(run) ? "Child run" : names.get(run.definitionId) ?? run.definitionId;
  const labelOf = (run: Run) => `${nameOf(run)} (${run.id})`;

  const summarize = (targets: Run[]) => [...targets.slice(0, namedRuns).map(labelOf), ...(targets.length > namedRuns ? [`and ${targets.length - namedRuns} more`] : [])].join("\n");

  const canManage = (run: Run) => run.canManage !== false;
  const busy = deleting || cancellation.pending !== null;
  const clearFeedback = () => { setDeletion(null); cancellation.clearFeedback(); };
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
    setDeletion({ count: removed.length, failures });
    setDeleting(false);
    await list.onRefresh();
  };
  const cancel = async (run: Run) => {
    clearFeedback();
    const outcome = await cancellation.cancel(run.id);
    if (outcome === "cancelled" || outcome === "failed") await list.onRefresh();
  };
  const getActions = (run: Run): OverflowMenuItem[] => [
    { id: "executable", label: "Open executable", onSelect: () => navigate(executablePath(run.artifactId)) },
    ...(cancellation.supported && canManage(run) && isCancellableWorkflowStatus(run.status)
      ? [{ id: "cancel", label: "Cancel run", destructive: true, disabled: busy, onSelect: () => { void cancel(run); } }] : []),
    ...(deletable && canManage(run)
      ? [{ id: "delete", label: "Delete", destructive: true, disabled: busy, onSelect: () => { void remove([run]); } }] : [])
  ];

  const filter = (name: keyof RunListLocation, label: string) => ({ label, value: location[name], onChange: (value: string) => show({ [name]: value }) });
  return <StudioCollectionPage title="Runs" description="Runs of published workflows. A test run opens from the editor that started it."
    resource={{ singular: "run", plural: "runs" }} {...list} items={runs} getKey={run => run.id} onOpen={open}
    views={countsIncidents ? { value: location.incidentHealth || "all", options: views, onChange: id => show({ incidentHealth: id === "all" ? "" : id }) } : undefined}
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
    selection={deletable ? {
      selected, onChange: setSelected, getLabel: labelOf, canSelect: canManage,
      actions: chosen => <StudioButton variant="danger" disabled={busy} onClick={() => void remove(chosen)}>{deleting ? "Deleting…" : "Delete"}</StudioButton>
    } : undefined}
    rowActions={{ getLabel: labelOf, getItems: getActions }}
    notice={deletion ? <DeletionResult {...deletion} />
      : cancellation.feedback ? <StudioAlert tone={cancellation.feedback.tone === "error" ? "danger" : "info"}>{cancellation.feedback.text}</StudioAlert> : undefined}
    empty={{ icon: <Activity size={20} />, description: "Run a published workflow to see it here." }}
    columns={[
      { id: "workflow", header: "Workflow", render: run => <StudioLink className="studio-row-link" href={pathOf(run)} navigateToStudioPath={() => open(run)}>{nameOf(run)}</StudioLink> },
      { id: "started", header: "Started", render: run => <StudioTimestamp value={run.startedAt ?? run.createdAt} format="date-time" /> },
      { id: "status", header: "Status", kind: "status", render: run => <WorkflowStatusBadge status={run.status} subStatus={run.subStatus} /> },
      ...(countsIncidents ? [{ id: "health", header: "Health", render: (run: Run) => <RunHealth run={run} /> }] : []),
      { id: "duration", header: "Duration", priority: "low", render: run => formatDuration(run.startedAt ?? run.createdAt, run.completedAt ?? run.updatedAt) },
      { id: "id", header: "Run ID", priority: "low", render: run => <CopyableIdentifier label="Run ID" labelPlacement="external" value={run.id} /> }
    ]} />;
}

function DeletionResult({ count, failures }: { count: number; failures: { name: string; reason: string }[] }) {
  const runs = (value: number) => `${value} ${value === 1 ? "run" : "runs"}`;
  return <StudioAlert tone={failures.length ? "danger" : "info"}>
    {count > 0 ? `${runs(count)} deleted. ` : null}{failures.length > 0 ? `${runs(failures.length)} could not be deleted.` : null}
    {failures.length > 0 ? <ul>{failures.map(failure => <li key={failure.name}>{failure.name}: {failure.reason}</li>)}</ul> : null}
  </StudioAlert>;
}

/** The server can leave the numbers out, which must not read as healthy. */
function RunHealth({ run: { activeIncidentCount: active, blockingIncidentCount: blocking } }: { run: Run }) {
  if (typeof active !== "number" || typeof blocking !== "number") return <>Unknown</>;
  if (blocking > 0) return <StatusChip tone="danger">Needs intervention</StatusChip>;
  return active > 0 ? <StatusChip tone="warning">{`${active} active`}</StatusChip> : <>Healthy</>;
}

function toUtc(value: string) {
  return value ? new Date(localDateTimeToIso(value)).toISOString() : undefined;
}
