import { useState } from "react";
import { useQuery, useQueryClient } from "@tanstack/react-query";
import { useStudioWorkspaceWhenActive, type StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import {
  StudioAlert, StudioButton, StudioCheckboxField, StudioDetailPage, StudioField, StudioListContainer, StudioListRow, StudioPageSection
} from "@elsa-workflows/studio-ui";
import { getActivityDefinitionDependencyPage } from "../activity-definitions/activityDefinitionDependenciesApi";
import { displayActivityDefinitionVersion } from "../activity-definitions/activityDefinitionDraftManagementShared";
import { listAllActivityDefinitionVersions } from "../activity-definitions/activityDefinitionLifecycleApi";
import { observeActivityDefinitions } from "../activity-definitions/activityDefinitionObservability";
import {
  isActivityDefinitionEnumValue,
  type ActivityDefinitionDependencyItem,
  type ActivityDefinitionManagementView
} from "../activity-definitions/activityDefinitionTypes";
import { activityDesignKeys, listActivityDefinitions } from "../activity-definitions/activityDesignApi";
import { upgradeErrorMessage } from "./activityUpgradeModel";
import { createActivityUpgradePlan } from "./activityUpgradesApi";
import type { ActivityUpgradeRoot, ActivityUpgradeRootKind } from "./activityUpgradeTypes";
import { useMayManageActivities } from "../shared/useMayManageActivities";
import { compareVersions } from "../shared/semver";
import { upgradePlanPath } from "./upgradePaths";
import { useDefinitionNames } from "./useDefinitionNames";

type Navigate = (path: string) => void;

export interface UpgradeChoice {
  definitionId: string;
  fromVersionId?: string | null;
  toVersionId?: string | null;
}

export function NewUpgradePage({ context, navigate, choice, onChoose }: {
  context: StudioEndpointContext;
  navigate: Navigate;
  choice: UpgradeChoice;
  onChoose(choice: UpgradeChoice): void;
}) {
  const queryClient = useQueryClient();
  const readOnly = !useMayManageActivities();
  const { definitionId } = choice;
  const definitions = useQuery({
    queryKey: [...activityDesignKeys.definitionCollections, "upgradeable"],
    queryFn: ({ signal }) => listUpgradeableDefinitions(context, signal)
  });
  const versions = useQuery({
    queryKey: [...activityDesignKeys.definition(definitionId), "all-versions"],
    queryFn: async ({ signal }) => (await listAllActivityDefinitionVersions(context, definitionId, signal))
      .map(item => item.version)
      .sort((left, right) => compareVersions(right.version, left.version)),
    enabled: definitionId !== ""
  });
  // Someone comes here after publishing a version, so the newest two are the likely choice.
  const all = versions.data ?? [];
  const targets = all.filter(version => isActivityDefinitionEnumValue(version.lifecycle, "Active"));
  const to = choice.toVersionId ?? targets.find(version => version.versionId !== choice.fromVersionId)?.versionId ?? "";
  const from = choice.fromVersionId ?? all[all.findIndex(version => version.versionId === to) + 1]?.versionId ?? "";
  const failed = definitions.isError ? definitions : versions.isError ? versions : null;

  return <StudioDetailPage title="Activity upgrades" subject="activity upgrades"
    description={readOnly ? "See which workflows and activities use a version of an activity. You don't have permission to upgrade them."
      : "Move the workflows and activities that use an activity to another version of it."}
    loading={definitions.isFetching || versions.isFetching}
    error={failed ? upgradeErrorMessage(failed.error, "list the activities") : null}
    onRefresh={async () => { await Promise.all([definitions.refetch(), queryClient.invalidateQueries({ queryKey: activityDesignKeys.definitionResources }), from ? queryClient.invalidateQueries({ queryKey: usersKey(from) }) : null]); }}>
    {definitions.data ? <>
      <StudioPageSection title="Activity" description="Activities with more than one published version.">
        {definitions.data.length === 0 ? <p>No activity has a second version to move to yet.</p> : <>
          <StudioField label="Activity">
            <select value={definitionId} onChange={event => onChoose({ definitionId: event.target.value })}>
              <option value="" disabled>Choose an activity</option>
              {definitions.data.map(({ definition }) => <option key={definition.definitionId} value={definition.definitionId}>{definition.displayName}</option>)}
            </select>
          </StudioField>
          {versions.data ? <div className="activity-upgrade-versions">
            <StudioField label="From version"><select value={from} onChange={event => onChoose({ definitionId, fromVersionId: event.target.value, toVersionId: to })}>
              <option value="" disabled>Choose a version</option>
              {all.map(version => <VersionOption key={version.versionId} version={version} disabled={version.versionId === to} />)}
            </select></StudioField>
            <StudioField label="To version"><select value={to} onChange={event => onChoose({ definitionId, fromVersionId: from, toVersionId: event.target.value })}>
              <option value="" disabled>Choose a version</option>
              {targets.map(version => <VersionOption key={version.versionId} version={version} disabled={version.versionId === from} />)}
            </select></StudioField>
          </div> : null}
        </>}
      </StudioPageSection>
      {from && to ? <UsageSection key={`${from}|${to}`} context={context} fromVersionId={from} toVersionId={to} navigate={navigate} readOnly={readOnly} /> : null}
    </> : null}
  </StudioDetailPage>;
}

function VersionOption({ version, disabled }: { version: { versionId: string; version: string; lifecycle: string }; disabled: boolean }) {
  const active = isActivityDefinitionEnumValue(version.lifecycle, "Active");
  return <option value={version.versionId} disabled={disabled}>{displayActivityDefinitionVersion(version.version)}{active ? "" : ` (${version.lifecycle.toLowerCase()})`}</option>;
}

function UsageSection({ context, fromVersionId, toVersionId, navigate, readOnly }: {
  context: StudioEndpointContext;
  fromVersionId: string;
  toVersionId: string;
  navigate: Navigate;
  readOnly: boolean;
}) {
  // A plan can be ready while this screen's workspace tab is in the background; opening it then waits for the tab.
  const whenActive = useStudioWorkspaceWhenActive();
  const usage = useQuery({
    queryKey: usersKey(fromVersionId),
    // An upgrade changes what uses the version, and leads back here.
    refetchOnMount: "always",
    queryFn: ({ signal }) => listUsers(context, fromVersionId, signal)
  });
  const users = usage.data ?? [];
  const names = useDefinitionNames(context, users.flatMap(user => [user.owner, ...user.path]));
  const [selection, setSelection] = useState<Set<string> | null>(null);
  const [checking, setChecking] = useState(false);
  const [error, setError] = useState<string | null>(null);

  const fixedReason = (user: ActivityUser) => {
    const definition = names.get(user.owner.definitionId);
    if (definition?.readOnly) return "It comes from an installed package, so it can't be changed here.";
    if (user.root.kind !== "WorkflowVersion") return null;
    // A workflow opens its newest draft only, so a second one would hide what the author is working on.
    if (definition?.hasDraft) return "It already has a draft. Upgrade and publish that instead.";
    // Its draft would undo what the newer versions changed.
    return definition?.newestVersionId && definition.newestVersionId !== user.root.id ? "The workflow has a newer version, which would be undone." : null;
  };
  const selectable = users.filter(user => !fixedReason(user));
  // A published version only changes through a new draft, so it is left to the user to ask for that.
  const selected = selectable.filter(user => selection ? selection.has(user.key) : user.root.kind.endsWith("Draft"));
  const select = (keys: string[]) => setSelection(new Set(keys));

  async function review() {
    setChecking(true);
    setError(null);
    observeActivityDefinitions({ event: "upgrade-plan", surface: "upgrades", outcome: "pending" });
    try {
      const plan = await createActivityUpgradePlan(context, {
        replacements: [{ fromVersionId, toVersionId }],
        roots: selected.map(user => user.root),
        // Without these, the server refuses what uses the activity through another one, and what is published.
        includeTransitiveDependents: true,
        createDraftsForPublishedDependents: true
      });
      observeActivityDefinitions({ event: "upgrade-plan", surface: "upgrades", outcome: "ready" });
      whenActive(() => navigate(upgradePlanPath(plan.planId)));
    } catch (cause) {
      observeActivityDefinitions({ event: "upgrade-plan", surface: "upgrades", outcome: "failed" });
      setError(upgradeErrorMessage(cause, "prepare the upgrade"));
    } finally { setChecking(false); }
  }

  return <>
    <StudioPageSection title="Used by" description={readOnly ? undefined : "Choose what to upgrade. A published version stays as it is and gets a new draft."}>
      {usage.isError ? <StudioAlert tone="danger"><div className="studio-page-alert">
        <span>{upgradeErrorMessage(usage.error, "list what uses this version")}</span>
        <StudioButton disabled={usage.isFetching} onClick={() => void usage.refetch()}>Try again</StudioButton>
      </div></StudioAlert> : null}
      {usage.isPending ? <p role="status">Loading usages…</p> : null}
      {usage.isSuccess && users.length === 0 ? <p role="status">Nothing uses this version.</p> : null}
      {users.length > 0 ? <>
        {readOnly ? null : <StudioCheckboxField label={`${selected.length} of ${selectable.length} selected`} disabled={selectable.length === 0}
          checked={selected.length > 0 && selected.length === selectable.length} indeterminate={selected.length > 0 && selected.length < selectable.length}
          onChange={() => select(selected.length === selectable.length ? [] : selectable.map(user => user.key))} />}
        <StudioListContainer role="list">
          {users.map(user => {
            const name = names.get(user.owner.definitionId);
            const fixed = readOnly ? null : fixedReason(user);
            const needed = !readOnly && !selected.includes(user) && selected.some(item => item.uses.has(user.root.id));
            const through = user.path.map(item => names.get(item.definitionId)?.name).filter(Boolean).join(", ");
            return <StudioListRow key={user.key} className="activity-upgrade-user"
              title={readOnly ? name?.name ?? user.owner.definitionId : <StudioCheckboxField label={name?.name ?? user.owner.definitionId} disabled={fixed !== null} checked={selected.includes(user)}
                onChange={checked => select(checked ? [...selected.map(item => item.key), user.key] : selected.filter(item => item !== user).map(item => item.key))} />}
              subtitle={`${describeUser(user)}${through ? `, through ${through}` : ""}${fixed ? `. ${fixed}` : needed ? ". Gets upgraded too, because something you chose uses it." : ""}`} />;
          })}
        </StudioListContainer>
      </> : null}
    </StudioPageSection>
    {error ? <StudioAlert tone="danger">{error}</StudioAlert> : null}
    {users.length > 0 && !readOnly ? <div className="studio-page-actions">
      <StudioButton variant="primary" aria-disabled={checking || selected.length === 0} onClick={() => { if (!checking && selected.length > 0) void review(); }}>
        {checking ? "Preparing…" : "Review upgrade"}
      </StudioButton>
    </div> : null}
  </>;
}

const usersKey = (versionId: string) => [...activityDesignKeys.fullDefinitionVersion(versionId), "used-by"];

interface ActivityUser {
  key: string;
  root: ActivityUpgradeRoot;
  owner: ActivityDefinitionDependencyItem["owner"];
  /** The activities between this user and the activity to upgrade, by the shortest way. */
  path: ActivityDefinitionDependencyItem["path"];
  /** The ids of the activities between them by any way: these are upgraded together with this user. */
  uses: Set<string>;
}

function describeUser({ owner }: ActivityUser) {
  const what = owner.kind.startsWith("Workflow") ? "Workflow" : "Activity";
  return owner.kind.endsWith("Draft") ? `${what} draft` : `${what} version ${displayActivityDefinitionVersion(owner.version ?? "")}`;
}

async function listUpgradeableDefinitions(context: StudioEndpointContext, signal: AbortSignal) {
  const items: ActivityDefinitionManagementView[] = [];
  let cursor: string | null | undefined;
  do {
    const page = await listActivityDefinitions(context, { limit: 100, cursor }, signal);
    items.push(...page.items);
    cursor = page.hasMore ? page.continuation : null;
  } while (cursor);
  return items.filter(item => item.lifecycle.versionCount > 1)
    .sort((left, right) => left.definition.displayName.localeCompare(right.definition.displayName));
}

/** Everything that uses a version, directly or through other activities. The server lists one row per place of use. */
async function listUsers(context: StudioEndpointContext, versionId: string, signal: AbortSignal): Promise<ActivityUser[]> {
  const users = new Map<string, ActivityUser>();
  let cursor: string | null | undefined;
  do {
    const page = await getActivityDefinitionDependencyPage(context, { versionId, direction: "inbound", transitive: true, include: ["versions", "drafts"], cursor }, signal);
    for (const { owner, path } of page.items) {
      const id = owner.draftId ?? owner.versionId;
      const key = `${owner.kind}:${id}`;
      const between = path.filter(item => item.versionId !== versionId && (item.draftId ?? item.versionId) !== id);
      if (!id) continue;
      const known = users.get(key);
      const uses = new Set([...known?.uses ?? [], ...between.map(item => item.draftId ?? item.versionId ?? "")]);
      users.set(key, { key, root: { kind: owner.kind as ActivityUpgradeRootKind, id }, owner, path: known && known.path.length <= between.length ? known.path : between, uses });
    }
    cursor = page.nextCursor;
  } while (cursor);
  return [...users.values()].sort((left, right) => left.path.length - right.path.length);
}
