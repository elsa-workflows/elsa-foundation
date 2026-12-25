import { useState } from "react";
import { useQueries } from "@tanstack/react-query";
import { useStudioWorkspaceWhenActive, type StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import { StudioAlert, StudioButton, StudioListContainer, StudioListRow, StudioPageSection } from "@elsa-workflows/studio-ui";
import { displayActivityDefinitionVersion } from "../activity-definitions/activityDefinitionDraftManagementShared";
import { listAllActivityDefinitionVersions } from "../activity-definitions/activityDefinitionLifecycleApi";
import { activityDesignKeys, getActivityDefinitionVersion } from "../activity-definitions/activityDesignApi";
import { StudioLink } from "../shared/StudioLink";
import { upgradeErrorMessage } from "./activityUpgradeModel";
import { refreshActivityUpgradePlan } from "./activityUpgradesApi";
import type { ActivityUpgradeApplyResult } from "./activityUpgradeTypes";
import { draftPath } from "./UpgradePlanPage";
import { upgradePlanPath } from "./upgradePaths";
import type { DefinitionName } from "./useDefinitionNames";

/** The next steps use new versions of activities that so far are only drafts, so their user publishes those first. */
export function PublishDraftsSection({ context, planId, results, names, navigate }: {
  context: StudioEndpointContext;
  planId: string;
  results: ActivityUpgradeApplyResult[];
  names: Map<string, DefinitionName>;
  navigate(path: string): void;
}) {
  const whenActive = useStudioWorkspaceWhenActive();
  const [continuing, setContinuing] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const drafts = results.flatMap(result => result.awaitingPublications.map(draft => ({ ...draft, receiptId: result.receiptId!, appliedAt: result.appliedAt })));
  const published = useQueries({
    queries: drafts.map(draft => ({
      queryKey: [...activityDesignKeys.definition(draft.definitionId), "published-from", draft.draftId],
      // The user publishes in the activity's own editor and comes back here.
      refetchOnMount: "always" as const,
      refetchOnWindowFocus: "always" as const,
      queryFn: ({ signal }: { signal: AbortSignal }) => findPublishedVersion(context, draft, signal)
    }))
  });
  const versions = published.map(query => query.data);
  const failed = published.find(query => query.isError);

  async function proceed() {
    setContinuing(true);
    setError(null);
    try {
      const plan = await refreshActivityUpgradePlan(context, planId, results.map(({ receiptId }) => ({
        receiptId: receiptId!,
        publishedDrafts: drafts.flatMap((draft, index) => draft.receiptId === receiptId ? [{ draftId: draft.draftId, publishedVersionId: versions[index]!.versionId }] : [])
      })));
      whenActive(() => navigate(upgradePlanPath(plan.planId)));
    } catch (cause) { setError(upgradeErrorMessage(cause, "prepare the next steps")); }
    finally { setContinuing(false); }
  }

  const ready = versions.every(Boolean);
  const checking = published.some(query => query.isFetching);
  return <StudioPageSection title="Publish before you continue" description="The next steps use a new version of these activities. Test and publish their drafts, then continue here."
    actions={<>
      <StudioButton aria-disabled={checking} onClick={() => { if (!checking) published.forEach(query => void query.refetch()); }}>Check again</StudioButton>
      <StudioButton variant="primary" aria-disabled={!ready || continuing} onClick={() => { if (ready && !continuing) void proceed(); }}>{continuing ? "Preparing…" : "Continue"}</StudioButton>
    </>}>
    <StudioListContainer role="list">
      {drafts.map((draft, index) => {
        const version = versions[index];
        return <StudioListRow key={draft.draftId} title={names.get(draft.definitionId)?.name ?? draft.definitionId}
          subtitle={version ? `Version ${displayActivityDefinitionVersion(version.version)} is published` : published[index].isPending ? "Checking…" : "Not published yet"}
          trailing={<StudioLink className="studio-button" data-variant="default" data-size="sm" href={draftPath({ ...draft, kind: draft.draftKind }, planId)} navigateToStudioPath={navigate}>Open the draft</StudioLink>} />;
      })}
    </StudioListContainer>
    {failed ? <StudioAlert tone="danger">{upgradeErrorMessage(failed.error, "list the published versions")}</StudioAlert> : null}
    {error ? <StudioAlert tone="danger">{error}</StudioAlert> : null}
  </StudioPageSection>;
}

/** Another draft of the same activity can be published in the meantime, and the list doesn't say which draft a version came from. */
async function findPublishedVersion(context: StudioEndpointContext, draft: { definitionId: string; draftId: string; appliedAt: string }, signal: AbortSignal) {
  const since = (await listAllActivityDefinitionVersions(context, draft.definitionId, signal)).filter(({ version }) => Date.parse(version.publishedAt) > Date.parse(draft.appliedAt));
  const versions = await Promise.all(since.map(({ version }) => getActivityDefinitionVersion(context, version.versionId, signal)));
  return versions.find(version => version.sourceDraftId === draft.draftId) ?? null;
}
