import { useId } from "react";
import { Repeat2 } from "lucide-react";
import { StudioButton } from "@elsa-workflows/studio-ui";
import type { ActivityNode } from "../workflow-model/workflowTypes";
import { displayActivityDefinitionVersion } from "../activity-definitions/activityDefinitionDraftManagementShared";
import { isActivityDefinitionEnumValue } from "../activity-definitions/activityDefinitionTypes";
import type { ActivityDefinitionVersionView, RecommendedActivityDefinition } from "../activity-definitions/activityDefinitionTypes";
import { StudioLink } from "../shared/StudioLink";
import { useMayEditActivities } from "../shared/useMayManageActivities";

/** Which version of its activity this step uses, and the ways to another one. */
export function ActivityVersion({ node, definitionId, semanticVersion, version, status, recommendation, onChangeVersion }: {
  node: ActivityNode;
  definitionId: string;
  semanticVersion?: string | null;
  version?: ActivityDefinitionVersionView | null;
  status: "idle" | "loading" | "ready" | "failed";
  recommendation?: RecommendedActivityDefinition | null;
  onChangeVersion?(activity: ActivityNode, version: ActivityDefinitionVersionView): void;
}) {
  const headingId = useId();
  const mayEdit = useMayEditActivities();
  const upgrade = recommendation?.isAvailable
    && recommendation.definitionId === (version?.definition.definitionId ?? definitionId)
    && recommendation.versionId !== node.activityVersionId ? recommendation : null;
  const versionId = version?.versionId ?? node.activityVersionId;
  const sourceUrl = `/workflows/activity-definitions?definition=${encodeURIComponent(definitionId)}&section=versions&version=${encodeURIComponent(versionId)}`;
  const madeInStudio = version && isActivityDefinitionEnumValue(version.definition.contentAuthority.kind, "Design");
  const name = version?.version ?? semanticVersion;
  return <section className="wf-activity-version" aria-labelledby={headingId}>
    <h4 id={headingId}>Version{name ? ` ${displayActivityDefinitionVersion(name)}` : ""}</h4>
    {version && !isActivityDefinitionEnumValue(version.lifecycle, "Active") ? <p className="wf-muted">This version is {version.lifecycle.toLowerCase()}.</p> : null}
    {status === "loading" ? <p className="wf-muted" role="status">Loading the version…</p> : null}
    {status === "failed" ? <p className="wf-muted" role="status">The details of this version aren't available to you.</p> : null}
    {upgrade ? <p className="wf-upgrade-available">Version {displayActivityDefinitionVersion(upgrade.version)} is recommended.</p> : null}
    <div className="wf-activity-version-actions">
      <StudioButton size="sm" disabled={!version || !onChangeVersion} onClick={() => { if (version) onChangeVersion?.(node, version); }}>
        <Repeat2 size={14} aria-hidden="true" /> Change version…
      </StudioButton>
      <StudioLink href={sourceUrl}>Open the activity</StudioLink>
      {madeInStudio && mayEdit ? <StudioLink href={`${sourceUrl}&createDraftFrom=${encodeURIComponent(versionId)}`}>Edit it in a new draft</StudioLink> : null}
    </div>
  </section>;
}
