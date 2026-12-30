import { Suspense, useEffect, useId, useMemo, useState } from "react";
import { Activity, CalendarClock, Workflow } from "lucide-react";
import { lazyComponent, preloadWhenIdle, useStudioRouteLocation, useStudioWorkspaceWhenActive, type ElsaStudioModuleApi } from "@elsa-workflows/studio-sdk";
import {
  CopyableIdentifier,
  OverflowMenu,
  StatusChip,
  TechnicalDetails,
  StudioAlert,
  StudioButton,
  StudioPage,
  StudioPageHeader,
  StudioShellBreadcrumbs,
  StudioTabPanel,
  StudioTabs
} from "@elsa-workflows/studio-ui";
import { StudioLink } from "../shared/StudioLink";
import { triggerClient, type TriggerClient } from "./api";
import { serializeTriggerPayload } from "./json";
import { ChangeReviewDialog } from "./ChangeReview";
import { DeliveriesSection, DeliveryDetails } from "./Deliveries";
import { EditTriggerDialog } from "./EditTriggerDialog";
import { SubscriptionsSection } from "./Subscriptions";
import { TriggersPage } from "./TriggersPage";
import { Findings, Loading, RequestError, ScheduleFailure, actionReason, allowed, label, triggersPath, useTriggerLoad, useTriggerScope } from "./shared";
import { resolveTriggerTypeSummary, triggerStateTone } from "./triggerTypePresentation";
import type { ActorView, TriggerCommand, TriggerSchedule, TriggerView } from "./types";
import "./styles.css";

const StandaloneHttpEntryPoint = lazyComponent(() => import("./HttpEntryPoint").then(module => ({ default: module.StandaloneHttpEntryPoint })));

export type TriggerRouteView = "list" | "create" | "details" | "delivery";
export function TriggersRoute({ api, view, navigate }: { api: ElsaStudioModuleApi; view: TriggerRouteView; navigate(path: string): void }) {
  const location = useStudioRouteLocation();
  const scope = useTriggerScope(api);
  useEffect(() => preloadWhenIdle(StandaloneHttpEntryPoint), []);
  let id = "";
  try { id = view === "details" || view === "delivery" ? decodeURIComponent(location.pathname.split("/").at(-1) ?? "") : ""; }
  catch { return <StudioPage><RequestError error={new Error("The trigger address is invalid.")} /></StudioPage>; }
  const initialEdit = view === "details" && location.searchParams.get("edit") === "configuration";
  return <ScopedTriggerRoute key={`${scope}:${view}:${id}`} api={api} view={view} id={id} initialEdit={initialEdit} navigate={navigate} />;
}
function ScopedTriggerRoute({ api, view, id, initialEdit, navigate }: { api: ElsaStudioModuleApi; view: TriggerRouteView; id: string; initialEdit: boolean; navigate(path: string): void }) {
  const client = useMemo(() => triggerClient(api.backend), [api.backend]);
  if (view === "delivery") return <DeliveryDetails api={api} client={client} deliveryId={id} navigate={navigate} />;
  if (view === "details") return <TriggerDetailsRoute api={api} client={client} id={id} initialEdit={initialEdit} navigate={navigate} />;
  return <TriggersPage api={api} client={client} initialCreateOpen={view === "create"} navigate={navigate} />;
}
function TriggerDetailsRoute(props: Omit<Parameters<typeof TriggerDetails>[0], "actor">) {
  const { client } = props;
  const { result, reload } = useTriggerLoad(signal => client.actor(signal), "actor");
  if (result.state !== "loaded") return <StudioPage className="wf-trigger-page"><StudioPageHeader title="Triggers" />{result.state === "loading" ? <Loading label="Loading trigger access" /> : <RequestError error={result.error} retry={reload} />}</StudioPage>;
  return <TriggerDetails {...props} actor={result.value} />;
}

function TriggerDetails({
  api,
  client,
  actor,
  id,
  initialEdit = false,
  navigate
}: {
  api: ElsaStudioModuleApi;
  client: TriggerClient;
  actor: ActorView;
  id: string;
  initialEdit?: boolean;
  navigate(path: string): void;
}) {
  const { result, latest, reload } = useTriggerLoad(async signal => { const [trigger, types] = await Promise.all([client.read(id, signal), client.types(signal)]); return { trigger, types }; }, id);
  const [editing, setEditing] = useState(initialEdit);
  const [requestOpen, setRequestOpen] = useState(false);
  const [command, setCommand] = useState<TriggerCommand>();
  const [activeTab, setActiveTab] = useState<"overview" | "subscriptions" | "deliveries" | "configuration">(initialEdit ? "configuration" : "overview");
  const tabsBaseId = useId();

  const refreshing = result.state === "loading";
  // The header keeps the trigger during a refresh, so that its buttons stay in place.
  const { trigger, types } = latest ?? {};
  const descriptor = types?.items.find(item => item.typeKey === trigger?.typeKey && item.schemaVersion === trigger.schemaVersion);
  const presentations = api.triggerTypePresentations?.list() ?? [];
  const editors = api.triggerConfigurationEditors?.list() ?? [];
  const typePresentation = trigger
    ? resolveTriggerTypeSummary(trigger.typeKey, trigger.schemaVersion, types?.items ?? [], presentations, editors)
    : undefined;
  const TypeIcon = typePresentation?.icon;
  const canEdit = Boolean(descriptor && trigger && allowed(trigger.actions, "SaveConfiguration"));
  const whenActive = useStudioWorkspaceWhenActive();

  const applied = () => {
    const deleted = command?.kind === "DeleteTrigger";
    setCommand(undefined);
    setEditing(false);
    if (deleted) whenActive(() => navigate(triggersPath));
    else reload();
  };

  const lifecycleAction = trigger?.desiredState === "Enabled"
    ? { kind: "PauseTrigger" as const, label: "Pause new starts", variant: "default" as const }
    : { kind: "EnableTrigger" as const, label: "Enable trigger", variant: "primary" as const };
  const configurationEntries = trigger ? Object.entries(trigger.configuration) : [];

  return (
    <StudioPage className="wf-trigger-page">
      <StudioPageHeader
        title={trigger?.name || "Trigger details"}
        breadcrumbs={<StudioShellBreadcrumbs items={[{ href: triggersPath, label: "Triggers" }]} current={trigger?.name || "Trigger details"}
          renderLink={item => <StudioLink href={item.href} navigateToStudioPath={navigate}>{item.label}</StudioLink>} />}
        compact
        description={trigger?.description || undefined}
        refresh={{
          id: `standalone-trigger-${id}`,
          label: "Refresh trigger",
          onRefresh: reload,
          refreshing,
          active: !requestOpen && !editing && !command,
          autoRefresh: true
        }}
        actions={
          <>
            {trigger ? (
              <>
                <StudioButton
                  variant={lifecycleAction.variant}
                  disabled={refreshing || !allowed(trigger.actions, lifecycleAction.kind)}
                  title={actionReason(trigger.actions, lifecycleAction.kind)}
                  onClick={() => setCommand({ kind: lifecycleAction.kind })}
                >
                  {lifecycleAction.label}
                </StudioButton>
                {allowed(trigger.actions, "DeleteTrigger") ? <OverflowMenu
                  ariaLabel="More trigger actions"
                  items={[{ id: "delete", label: "Delete trigger", destructive: true, disabled: refreshing, onSelect: () => setCommand({ kind: "DeleteTrigger" }) }]}
                /> : null}
              </>
            ) : null}
          </>
        }
      >
        {trigger ? <div className="wf-trigger-callout-endpoint">
          {typePresentation && TypeIcon ? <span className="wf-trigger-type-badge" data-accent={typePresentation.accent}>
            <TypeIcon size={15} aria-hidden /><span>{typePresentation.displayName}</span>
          </span> : <span className="wf-trigger-type-badge">{descriptor?.displayName || trigger.typeKey}</span>}
          <StatusChip tone={triggerStateTone(trigger.effectiveState)}>{label(trigger.effectiveState)}</StatusChip>
          {trigger.effectiveState !== trigger.desiredState && trigger.effectiveState !== "EnabledUnavailable" ? <span className="wf-trigger-muted-inline">Desired: {label(trigger.desiredState)}</span> : null}
        </div> : null}
      </StudioPageHeader>
      {result.state === "loading" ? (
        <Loading label="Loading trigger details" />
      ) : result.state === "error" ? (
        <RequestError error={result.error} retry={reload} />
      ) : trigger ? (
        <>
          {trigger.effectiveState === "EnabledUnavailable" ? (
            <StudioAlert tone="warning">Enabled, with unavailable source or subscriber capabilities. New work cannot be accepted. Review the findings or pause the trigger.</StudioAlert>
          ) : null}
          {!descriptor ? (
            <StudioAlert tone="warning">The configuration module for {trigger.typeKey} version {trigger.schemaVersion} is unavailable. Saved configuration is preserved; install a compatible module to edit it.</StudioAlert>
          ) : null}

          <div className="wf-trigger-workspace">
            <StudioTabs
              baseId={tabsBaseId}
              ariaLabel="Trigger workspace sections"
              compact
              activeTab={activeTab}
              onSelect={tab => setActiveTab(tab as typeof activeTab)}
              tabs={[
                { id: "overview", label: "Overview" },
                { id: "subscriptions", label: "Subscriptions", icon: <Workflow size={14} />, count: trigger.subscriptionCount },
                { id: "deliveries", label: "Deliveries", icon: <Activity size={14} /> },
                { id: "configuration", label: "Configuration" }
              ]}
            />
            <StudioTabPanel baseId={tabsBaseId} index={0} hidden={activeTab !== "overview"} className="wf-trigger-tab-panel">
              <section className="wf-trigger-card" aria-label="Trigger overview">
                {trigger.http ? <Suspense fallback={<Loading label="Loading HTTP entry point" />}><StandaloneHttpEntryPoint key={`${trigger.id}:${trigger.revision}`} context={api.backend} trigger={trigger} onRequestOpenChange={setRequestOpen} /></Suspense> : null}
                {trigger.schedule ? <ScheduleSummary schedule={trigger.schedule} /> : null}
                <Findings items={trigger.findings} />
                <div className="wf-trigger-card-header">
                  <div><h3>Workflows</h3><p className="wf-trigger-muted">{trigger.eligibleSubscriptionCount} eligible / {trigger.subscriptionCount} associated</p></div>
                  <StudioButton onClick={() => { setActiveTab("subscriptions"); document.getElementById(`${tabsBaseId}-tab-1`)?.focus(); }}>View subscriptions</StudioButton>
                </div>
                <div className="wf-trigger-card-header">
                  <h3>Delivery history</h3>
                  <StudioButton onClick={() => { setActiveTab("deliveries"); document.getElementById(`${tabsBaseId}-tab-2`)?.focus(); }}>View deliveries</StudioButton>
                </div>
              </section>
            </StudioTabPanel>
            <StudioTabPanel baseId={tabsBaseId} index={1} hidden={activeTab !== "subscriptions"} className="wf-trigger-tab-panel">
              <SubscriptionsSection api={api} client={client} actor={actor} trigger={trigger} onChanged={reload} />
            </StudioTabPanel>
            <StudioTabPanel baseId={tabsBaseId} index={2} hidden={activeTab !== "deliveries"} className="wf-trigger-tab-panel">
              {activeTab === "deliveries" ? (
                allowed(trigger.actions, "ReadDeliveries")
                  ? <DeliveriesSection client={client} trigger={trigger} navigate={navigate} />
                  : <StudioAlert>Delivery evidence is unavailable for this resource in the current backend or access scope.</StudioAlert>
              ) : null}
            </StudioTabPanel>
            <StudioTabPanel baseId={tabsBaseId} index={3} hidden={activeTab !== "configuration"} className="wf-trigger-tab-panel">
              <div className="wf-trigger-card">
              <section aria-label="Saved trigger configuration" className="wf-trigger-card-section">
                <div className="wf-trigger-card-header">
                  <h3>Configuration</h3>
                  <StudioButton disabled={!canEdit} title={actionReason(trigger.actions, "SaveConfiguration")} onClick={() => setEditing(true)}>Edit configuration</StudioButton>
                </div>
                {configurationEntries.length > 0 ? (
                  <dl className="wf-trigger-facts">
                    {configurationEntries.map(([key, value]) => {
                      const field = descriptor?.configurationFields.find(item => item.key === key);
                      return (
                        <div className="wf-trigger-fact-row" key={key}>
                          <dt>{field?.label || key}</dt>
                          <dd>{field?.sensitive ? "Protected value / reference" : typeof value === "string" ? value : serializeTriggerPayload(value)}</dd>
                        </div>
                      );
                    })}
                  </dl>
                ) : (
                  <p className="wf-trigger-muted">No saved configuration fields.</p>
                )}
              </section>
                <TechnicalDetails>
                  <dl className="wf-trigger-facts">
                    <dt>Trigger ID</dt><dd><CopyableIdentifier label="Trigger ID" value={trigger.id} /></dd>
                    <dt>Configuration owner</dt><dd>{trigger.origin.kind === "Provider" ? trigger.origin.sourceId || "Provider" : "Studio"}{trigger.origin.configurationReadOnly ? " · Read-only" : ""}</dd>
                    <dt>Revision</dt><dd>{trigger.revision}</dd>
                    {trigger.http ? <><dt>Reservation state</dt><dd>{label(trigger.http.reservationState)}</dd></> : null}
                  </dl>
                </TechnicalDetails>
              </div>
            </StudioTabPanel>
          </div>

          {editing && canEdit && descriptor ? (
            <EditTriggerDialog
              api={api}
              client={client}
              trigger={trigger}
              descriptor={descriptor}
              editors={editors}
              typePresentation={typePresentation}
              onClose={() => setEditing(false)}
              onApplied={() => {
                setEditing(false);
                reload();
              }}
            />
          ) : null}

          {command ? (
            <ChangeReviewDialog
              api={api}
              client={client}
              trigger={trigger}
              command={command}
              onCancel={() => setCommand(undefined)}
              onApplied={applied}
            />
          ) : null}
        </>
      ) : null}
    </StudioPage>
  );
}

export function ScheduleSummary({ schedule }: { schedule: TriggerSchedule }) {
  const inactive = schedule.isActive === false;
  return (
    <section className="wf-trigger-callout" aria-label="Schedule">
      <div className="wf-trigger-callout-header">
        <span className="wf-trigger-callout-title">
          <CalendarClock size={15} aria-hidden />
          <h3>Schedule</h3>
        </span>
        <StatusChip tone={inactive ? "neutral" : schedule.isOverdue ? "warning" : "success"}>
          {inactive ? "Inactive" : schedule.isOverdue ? "Overdue" : "Active"}
        </StatusChip>
      </div>
      <p>
        {inactive ? "Saved cursor UTC: " : "Next firing UTC: "}
        {schedule.nextDueUtc || "Not scheduled"} · {schedule.timezone || "UTC"}
        {schedule.offset ? ` (${schedule.offset})` : ""}
      </p>
      {inactive ? (
        <p className="wf-trigger-muted">No firing is scheduled while this schedule is inactive.</p>
      ) : schedule.isOverdue ? (
        <p className="wf-trigger-muted">An overdue occurrence remains retained until accepted.</p>
      ) : null}
      <ScheduleFailure reason={schedule.failureReason} isActive={schedule.isActive} />
      {schedule.nextRetryAt ? (
        <p className="wf-trigger-muted">
          {inactive ? "Last recorded retry time: " : "Recovery eligible after: "}
          {schedule.nextRetryAt}
        </p>
      ) : null}
      {(schedule.missedPolicy || schedule.pausePolicy) ? (
        <div className="wf-trigger-chip-group">
          {schedule.missedPolicy ? <span className="wf-trigger-policy-pill">After downtime: {label(schedule.missedPolicy)}</span> : null}
          {schedule.pausePolicy ? <span className="wf-trigger-policy-pill">After pause: {label(schedule.pausePolicy)}</span> : null}
        </div>
      ) : null}
    </section>
  );
}
