import { useStudioRouteLocation, useStudioTimeZone, useStudioUnsavedChanges, useStudioWorkspaceTitle, type ElsaStudioModuleApi } from "@elsa-workflows/studio-sdk";
import React, { useCallback, useEffect, useMemo, useRef, useState } from "react";
import { History as HistoryIcon } from "lucide-react";
import { OverflowMenu, StudioAlert, StudioButton, StudioDetailPage, StudioDialog, StudioDialogFooter, StudioPageSection, StudioResultState, StudioShellBreadcrumbs, StudioTimestamp } from "@elsa-workflows/studio-ui";
import { actor, basicProvider, hasTaskOperation, read, mutate, message, statusOf, type TaskActor, type TaskItem } from "./taskApi";
import { resolveTaskFieldControl } from "./fieldControls";
import { TaskStatus } from "./TaskStatus";
import { taskPerson } from "./taskPeople";
import { TaskTargetPicker, type TaskTarget } from "./TaskTargetPicker";
import { readTaskBrowseLocation, taskCollectionPath } from "./taskNavigation";

export function TaskDetailPage({ api, id, navigate }: { api: ElsaStudioModuleApi; id: string; navigate(path: string): void }) {
  const location = useStudioRouteLocation();
  const backPath = taskCollectionPath(readTaskBrowseLocation(location.search), id);
  const scope = api.backendSession ?? api.backend;
  const [authorization, setAuthorization] = useState<{ scope: typeof scope; identity?: TaskActor; error?: string }>();
  const identity = authorization?.scope === scope ? authorization.identity : undefined;
  const error = authorization?.scope === scope ? authorization.error ?? "" : "";
  const [revision, setRevision] = useState(0);
  useEffect(() => {
    let current = true;
    // Activity reconnects effects on tab return. Keep the authorized child and its response while revalidating
    // this immutable connection; a new connection or actor must not inherit another scope's local response.
    void actor(api).then(who => { if (current) setAuthorization({ scope, identity: who }); }, failure => {
      if (current) setAuthorization(previous => ({ scope, identity: ![401, 403].includes(statusOf(failure)) && previous?.scope === scope ? previous.identity : undefined, error: message(failure) }));
    });
    return () => { current = false; };
  }, [api, scope, revision]);
  if (identity && (identity.canRead || identity.canManage)) return <TaskDetail key={JSON.stringify([id, identity.userId])} api={api} id={id} identity={identity} onBack={() => navigate(backPath)}
    accessNotice={error ? <StudioAlert tone="danger">Could not refresh task access: {error}<StudioButton onClick={() => setRevision(value => value + 1)}>Retry access</StudioButton></StudioAlert> : undefined} />;
  return <StudioDetailPage title="User task" subject="task" breadcrumbs={<StudioShellBreadcrumbs items={[{ label: "User tasks", onClick: () => navigate(backPath) }]} current="User task" />}
    error={identity ? "You do not have permission to view this task." : error} onRefresh={identity ? undefined : () => setRevision(value => value + 1)} />;
}

export function TaskDetail({ api, id, identity, onBack, accessNotice }: { api: ElsaStudioModuleApi; id: string; identity: TaskActor; onBack(): void; accessNotice?: React.ReactNode }) {
  useStudioTimeZone();
  const [task, setTask] = useState<TaskItem>(); const [data, setData] = useState<Record<string, unknown>>({});
  const [errors, setErrors] = useState<Record<string, string>>({}); const [failure, setFailure] = useState("");
  const [loading, setLoading] = useState(true); const [loadError, setLoadError] = useState("");
  const [busy, setBusy] = useState(false); const [stale, setStale] = useState(false);
  const [target, setTarget] = useState<TaskTarget | null>(null);
  const [historyOpen, setHistoryOpen] = useState(false); const [reassignOpen, setReassignOpen] = useState(false); const [reassignError, setReassignError] = useState("");
  const assigneeField = useRef<HTMLSelectElement>(null);
  const taskTools = useRef<HTMLDivElement>(null);
  const responseRef = useRef<HTMLDivElement>(null);
  const [answered, setAnswered] = useState(false);
  useEffect(() => {
    if (!answered) return;
    setAnswered(false);
    responseRef.current?.querySelector<HTMLElement>('[aria-invalid="true"]')?.focus();
  }, [answered]);
  const owner = useMemo(() => ({ api, id }), [api, id]);
  const currentOwner = useRef(owner); currentOwner.current = owner;
  useStudioWorkspaceTitle(task?.title, "User task");
  const edited = useRef(false); const busyRef = useRef(false); const sequence = useRef(0);
  const attempt = useRef<{ action: string; data: Record<string, unknown>; requestId: string; revision: number } | null>(null);
  const recordAllowsActions = task?.supportsActions !== false;
  const backendAllowsResponse = hasTaskOperation(api, "complete");
  const supportsResponse = recordAllowsActions && backendAllowsResponse;
  const supportsClaim = recordAllowsActions && hasTaskOperation(api, "claim");
  const supportsRelease = recordAllowsActions && hasTaskOperation(api, "release");
  const supportsReassign = recordAllowsActions && hasTaskOperation(api, "reassign") && hasTaskOperation(api, "targets");
  const readOnly = !(supportsResponse || supportsClaim || supportsRelease || supportsReassign);
  const load = useCallback(async () => {
    const current = ++sequence.current;
    try {
      const next = await read(api, id); if (current !== sequence.current) return;
      setTask(next); setLoadError(""); setFailure(""); setStale(false);
      if (next.decision) edited.current = false;
      if (!edited.current) setData(next.decision?.response.data ?? next.prefill ?? {});
      // A newer unaccepted revision proves the previous conditional write cannot still win.
      if (next.decision || next.status === "Completed" || next.status === "Cancelled" ||
          (attempt.current && next.revision > attempt.current.revision)) attempt.current = null;
    } catch (caught) {
      if (current !== sequence.current) return;
      const missing = statusOf(caught) === 404;
      // Without the task, a response can't be sent again or changed, so nothing is left to protect.
      if (missing) { setTask(undefined); attempt.current = null; edited.current = false; }
      setLoadError(missing ? "It may no longer be assigned to you or available to your group." : message(caught));
      setStale(true);
    } finally { if (current === sequence.current) setLoading(false); }
  }, [api, id]);
  const refresh = useCallback(() => { setLoading(true); return load(); }, [load]);
  useEffect(() => { void refresh(); return () => { sequence.current++; }; }, [refresh]);
  useEffect(() => { if (!supportsResponse || task?.status !== "CompletionPending") return; const timer = setInterval(() => void load(), 2000); return () => clearInterval(timer); }, [task?.status, load, supportsResponse]);
  const act = async (operation: string, action?: string) => {
    if (!task || !recordAllowsActions || busyRef.current || !hasTaskOperation(api, operation)) return;
    busyRef.current = true; setBusy(true); setFailure(""); setErrors({}); const operationSequence = ++sequence.current; setLoading(false);
    const retrying = operation === "complete" && attempt.current !== null;
    try {
      let request: Record<string, unknown> = { requestId: crypto.randomUUID() };
      if (operation === "complete") {
        const next = attempt.current ?? { action: action!, data: structuredClone(data), requestId: crypto.randomUUID(), revision: task.revision };
        attempt.current = next; request = next;
      }
      if (operation === "reassign") request = { ...request, ...target };
      const result = await mutate(api, task, operation, request);
      if (currentOwner.current !== owner) return;
      if (sequence.current !== operationSequence) { await refresh(); return; }
      setTask(result); if (result.decision) { setData(result.decision.response.data); edited.current = false; }
      // A successful write confirms this request. Runtime delivery may remain pending independently.
      attempt.current = null;
      if (operation === "complete") edited.current = false;
      if (result.status !== "CompletionPending") api.notifications?.notify({ level: "success", title: "Task updated." });
      if (operation === "reassign") { setReassignError(""); setReassignOpen(false); }
    } catch (caught) {
      if (currentOwner.current !== owner) return;
      // A read that began before, such as on return to the tab, would clear the reason.
      sequence.current++; setLoading(false);
      const status = statusOf(caught);
      if (status >= 400 && status < 500 && !retrying) attempt.current = null;
      const reason = status === 409 ? "This task changed. Refresh to review its current state; your entered values are preserved." : message(caught);
      if (operation === "reassign") setReassignError(reason);
      else setFailure(reason);
      if (status === 409 || status === 403 || status === 404) setStale(true);
      const payload = typeof caught === "object" && caught !== null && "payload" in caught ? caught.payload : null;
      if (payload && typeof payload === "object" && "errors" in payload && payload.errors && typeof payload.errors === "object") setErrors(payload.errors as Record<string, string>);
    } finally { busyRef.current = false; setBusy(false); setAnswered(true); }
  };
  // Leaving waits for an unconfirmed response: only this page can send the same one again.
  const sending = busy || Boolean(attempt.current);
  useStudioUnsavedChanges({ dirty: edited.current && !task?.decision, saving: sending, dialogs: api.dialogs, subject: "response" });
  const page = {
    title: task?.title ?? "User task", subject: "task", loading, error: loadError,
    // The answer of an action is newer than that of a read during it.
    onRefresh: async () => { if (!busyRef.current) await refresh(); },
    breadcrumbs: <StudioShellBreadcrumbs items={[{ label: "User tasks", onClick: onBack, disabled: sending }]} current={task?.title ?? "User task"} />
  };
  if (!task) return <StudioDetailPage {...page} />;
  const terminal = task.status === "Completed" || task.status === "Cancelled";
  const pending = task.status === "CompletionPending";
  const own = task.assigneeId === identity.userId || task.claimantId === identity.userId;
  const unavailableFieldControls = task.form?.provider === basicProvider
    ? task.form.fields.map(field => ({ field, result: resolveTaskFieldControl(field, api.userTaskFieldControls) })).filter(item => item.result.status !== "available")
    : [];
  const canComplete = supportsResponse && identity.canAct && own && !terminal && !pending && !stale && unavailableFieldControls.length === 0;
  const renderers = task.form ? api.userTaskForms?.list().filter(item => item.provider === task.form?.provider) ?? [] : [];
  const Renderer = renderers.length === 1 ? renderers[0].component : null;
  const claimable = supportsClaim && !own && Boolean(task.groupId) && task.status === "Open" && identity.canAct;
  const releasable = supportsRelease && task.claimantId === identity.userId && task.status === "Claimed" && identity.canAct;
  const respondable = supportsResponse && own && !terminal && !pending && task.actions.length > 0;
  const manageable = supportsReassign && identity.canManage && !terminal && !pending;
  const recorded = supportsResponse && pending;
  const unconfirmed = Boolean(attempt.current) && !busy;
  return <StudioDetailPage {...page} status={<TaskStatus status={task.status} />}
    actions={<div ref={taskTools} className="user-task-detail-tools">
      <StudioButton aria-controls="user-task-history-dialog" aria-expanded={historyOpen} onClick={() => setHistoryOpen(true)}><HistoryIcon size={16} aria-hidden="true" />History</StudioButton>
      {manageable ? <OverflowMenu ariaLabel="Task actions" items={[{ id: "reassign", label: "Reassign task", onSelect: () => { setTarget(null); setReassignError(""); setReassignOpen(true); }, disabled: stale || sending }]} /> : null}
    </div>}
    notice={recorded || failure || unconfirmed ? <>
      {recorded ? <StudioAlert tone="info">Your response is recorded. The workflow will continue when delivery completes. You can leave this page.</StudioAlert> : null}
      {failure ? <StudioAlert tone="danger">{failure}</StudioAlert> : null}
      {unconfirmed ? <StudioAlert tone="warning">Your response may not have arrived. {stale ? "Refresh" : "Retry it, or refresh"} the task to check. You can leave once it is confirmed.</StudioAlert> : null}
    </> : undefined}>
    {accessNotice}
    {readOnly && !terminal ? <StudioAlert tone="info">{recordAllowsActions ? "This backend provides read-only access to task records." : "This task record is read-only."}</StudioAlert> : null}
    {task.description ? <p className="user-task-description">{task.description}</p> : null}
    {(task.form || claimable || releasable || respondable) ? <StudioPageSection title={readOnly ? "Task form" : "Your response"}>
      {task.form ? Renderer ? <div ref={responseRef} className="user-tasks user-task-response" data-final={terminal || undefined}><Renderer form={task.form} value={data} onChange={next => { edited.current = true; setData(next); if (Object.keys(errors).length > 0) setFailure(""); setErrors(previous => Object.fromEntries(Object.entries(previous).filter(([key]) => Object.is(data[key], next[key])))); }} readOnly={!canComplete || sending} errors={errors} /></div>
        : <StudioResultState tone="danger" title="Form integration unavailable" description={readOnly ? "Install the matching integration to view this form." : "Install the matching form integration before completing this task."} /> : null}
      {supportsResponse && unavailableFieldControls.length ? <StudioAlert tone="danger">This task form cannot be completed because these field controls are unavailable: {unavailableFieldControls.map(item => `${item.field.label} (${item.result.reason ?? item.result.status})`).join("; ")}. Install the contributing module or contact the Studio administrator.</StudioAlert> : null}
      {(claimable || releasable || respondable) && <div className="user-task-response-actions">
        {claimable ? <StudioButton disabled={busy || stale} onClick={() => void act("claim")}>Claim task</StudioButton> : null}
        {releasable ? <StudioButton disabled={stale || sending} onClick={() => void act("release")}>Release task</StudioButton> : null}
        {respondable ? task.actions.map((action, index) => <StudioButton variant={index === 0 ? "primary" : "default"} key={action} disabled={!canComplete || busy || Boolean(task.form && !Renderer) || Boolean(attempt.current && attempt.current.action !== action)} onClick={() => void act("complete", action)}>{attempt.current?.action === action ? `Retry ${action}` : action}</StudioButton>) : null}
      </div>}
    </StudioPageSection> : null}
    <StudioDialog open={historyOpen} id="user-task-history-dialog" title="Task history" onClose={() => setHistoryOpen(false)}
      footer={<StudioDialogFooter cancelLabel="Close" onCancel={() => setHistoryOpen(false)} />}>
      <ol className="user-task-history-list">{task.history.map((entry, index) => <li key={`${entry.at}-${index}`}><strong>{entry.operation}{entry.action ? ` · ${entry.action}` : ""}</strong><span> · {taskPerson(identity, entry.actorId, entry.actorName)} · <StudioTimestamp value={entry.at} /></span></li>)}</ol>
    </StudioDialog>
    {manageable ? <StudioDialog open={reassignOpen} title="Reassign task" description="Choose a user or group to assign this task to."
      initialFocusRef={assigneeField} dismissDisabled={busy} dismissOnOutsideClick={false} onClose={() => setReassignOpen(false)}
      onCloseAutoFocus={event => {
        event.preventDefault();
        taskTools.current?.querySelector<HTMLButtonElement>('[aria-label="Task actions"]')?.focus();
      }}
      footer={<StudioDialogFooter onCancel={() => setReassignOpen(false)} cancelDisabled={busy} confirmType="button"
        confirmDisabled={!target || stale || sending} onConfirm={() => void act("reassign")} confirmLabel="Reassign" />}>
      {reassignError ? <StudioAlert tone="danger">{reassignError}</StudioAlert> : null}
      <TaskTargetPicker api={api} value={target} fieldRef={assigneeField} disabled={stale || sending}
        onChange={next => { setTarget(next); setReassignError(""); }} />
    </StudioDialog> : null}
  </StudioDetailPage>;
}
