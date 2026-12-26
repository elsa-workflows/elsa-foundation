import { useState } from "react";
import { useQuery } from "@tanstack/react-query";
import { Zap } from "lucide-react";
import { useStudioPagedCollection, type ElsaStudioModuleApi } from "@elsa-workflows/studio-sdk";
import { StatusChip, StudioCollectionPage, StudioTimestamp, useStudioListSearch } from "@elsa-workflows/studio-ui";
import { StudioLink } from "../shared/StudioLink";
import type { TriggerClient } from "./api";
import { CreateTriggerDialog } from "./CreateTriggerDialog";
import { Findings, actionReason, allowed, errorMessage, label, triggerPath, triggersPath, useTriggerLoad } from "./shared";
import { resolveTriggerTypeSummary, triggerStateTone } from "./triggerTypePresentation";
import type { TriggerView } from "./types";

export function TriggersPage({ api, client, initialCreateOpen, navigate }: {
  api: ElsaStudioModuleApi; client: TriggerClient; initialCreateOpen: boolean; navigate(path: string): void;
}) {
  const [search, setSearch] = useStudioListSearch();
  const [createOpen, setCreateOpen] = useState(initialCreateOpen);
  const { result: actor, reload: reloadActor } = useTriggerLoad(signal => client.actor(signal), "actor");
  const canManage = actor.state === "loaded" && actor.value.canManage;
  const term = search.trim();
  const triggers = useStudioPagedCollection(["triggers", api.backend.baseUrl, term], async (cursor, signal) => {
    let page = await client.list({ search: term, after: cursor }, signal);
    // The server leaves out triggers that this user may not see, which can empty a whole part.
    while (!page.items.length && page.next) page = await client.list({ search: term, after: page.next }, signal);
    return page;
  });
  const types = useQuery({
    queryKey: ["trigger-types", api.backend.baseUrl], queryFn: ({ signal }) => client.types(signal), enabled: triggers.items.length > 0, retry: false
  }).data?.items;
  const presentations = api.triggerTypePresentations?.list();
  const editors = api.triggerConfigurationEditors?.list();

  return <>
    <StudioCollectionPage title="Triggers" description="Shared entry points and the workflows they start. A trigger inside a workflow is shown in that workflow only."
      resource={{ singular: "trigger", plural: "triggers" }} getKey={trigger => trigger.id} {...triggers}
      search={{ value: search, onChange: setSearch }}
      create={canManage ? { onCreate: () => setCreateOpen(true) } : undefined}
      onOpen={trigger => navigate(triggerPath(trigger.id))}
      rowActions={{ getLabel: trigger => trigger.name, getItems: trigger => [{
        id: "edit", label: "Edit configuration", disabled: !allowed(trigger.actions, "SaveConfiguration"), title: actionReason(trigger.actions, "SaveConfiguration"),
        onSelect: () => navigate(`${triggerPath(trigger.id)}?edit=configuration`)
      }] }}
      incomplete={actor.state === "error" && !triggers.error ? { message: `What you may do here could not be checked. ${errorMessage(actor.error)}`, onRetry: reloadActor } : undefined}
      empty={{ icon: <Zap size={20} />, description: `This page lists triggers that are set up here, not the HTTP, event or schedule activities inside your workflows.${canManage ? " Create one to start several workflows from the same trigger." : ""}` }}
      columns={[
        { id: "name", header: "Name", render: trigger => <StudioLink className="studio-row-link" href={triggerPath(trigger.id)} navigateToStudioPath={navigate}>{trigger.name}</StudioLink>,
          detail: trigger => trigger.origin.configurationReadOnly || trigger.findings.length > 0 ? <>
            {trigger.origin.configurationReadOnly ? "Source-managed" : null}
            <Findings items={trigger.findings} variant="inline" />
          </> : null },
        { id: "type", header: "Type", render: trigger => {
          const { icon: Icon, accent, displayName } = resolveTriggerTypeSummary(trigger.typeKey, trigger.schemaVersion, types, presentations, editors);
          return <span className="wf-trigger-type-badge" data-accent={accent}><Icon size={14} aria-hidden />{displayName}</span>;
        } },
        { id: "entry-point", header: "Entry point", priority: "low", render: trigger => <TriggerEntryPoint trigger={trigger} /> },
        { id: "workflows", header: "Workflows", kind: "number", priority: "low", render: ({ eligibleSubscriptionCount: eligible, subscriptionCount: total }) =>
          eligible === total ? total : `${eligible} of ${total} ready` },
        { id: "state", header: "State", kind: "status", render: trigger => <StatusChip tone={triggerStateTone(trigger.effectiveState)}>{label(trigger.effectiveState)}</StatusChip> }
      ]} />
    {createOpen && actor.state === "loaded" ? <CreateTriggerDialog api={api} client={client} actor={actor.value}
      onClose={() => { setCreateOpen(false); if (initialCreateOpen) navigate(triggersPath); }}
      onCreated={trigger => { setCreateOpen(false); navigate(triggerPath(trigger.id)); }} /> : null}
  </>;
}

function TriggerEntryPoint({ trigger: { http, schedule } }: { trigger: TriggerView }) {
  if (http) return <>{http.proposedEndpoint || "No route"}{http.reservationState === "Reserved" ? null : ` (${label(http.reservationState)})`}</>;
  return schedule?.nextDueUtc ? <>Next: <StudioTimestamp value={schedule.nextDueUtc} format="date-time" /></> : null;
}
