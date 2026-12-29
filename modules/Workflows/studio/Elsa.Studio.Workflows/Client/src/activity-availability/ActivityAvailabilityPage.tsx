import { useMemo, useState } from "react";
import { StudioHttpError, useStudioUnsavedChanges, type StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import {
  StudioButton, StudioCheckboxField, StudioDetailPage, StudioListContainer, StudioListRow, StudioPageSection, StudioRadioGroup
} from "@elsa-workflows/studio-ui";
import {
  useActivityAvailabilityDiagnostics,
  useActivityAvailabilitySettings,
  useSaveActivityAvailabilitySettings,
  useWorkflowActivities
} from "../activity-definitions/activityDesignApi";
import { getDialogs } from "../shared/dialogs";
import { getNotifications, useNotificationGuard } from "../shared/notifications";
import { useMayManageActivities } from "../shared/useMayManageActivities";
import {
  createAvailabilityDraft,
  getAvailabilityModePayload,
  getUnresolvedAvailabilityEntries,
  isActivityTypeReference,
  isAvailabilityDraftDirty,
  isManagementEntry,
  isRuleTargetEnabled,
  setRuleTargetEnabled,
  toggleListValue,
  type AvailabilityDraft
} from "./activityAvailability";
import { ActivityAvailabilityList } from "./ActivityAvailabilityList";
import type { ActivityAvailabilityDiagnosticEntry } from "../workflow-model/workflowTypes";

export function ActivityAvailabilityPage({ context }: { context: StudioEndpointContext }) {
  const captureNotificationGuard = useNotificationGuard(context);
  const settingsQuery = useActivityAvailabilitySettings(context);
  const diagnosticsQuery = useActivityAvailabilityDiagnostics(context);
  const catalogQuery = useWorkflowActivities(context, { availability: "All" });
  const saveMutation = useSaveActivityAvailabilitySettings(context);
  const readOnly = !useMayManageActivities();
  const [edited, setEdited] = useState<AvailabilityDraft | null>(null);

  const settings = settingsQuery.data;
  const diagnostics = diagnosticsQuery.data;
  const saved = useMemo(() => createAvailabilityDraft(settings), [settings]);
  const draft = edited ?? saved;
  const dirty = edited !== null && isAvailabilityDraftDirty(edited, settings);
  const saving = saveMutation.isPending;
  const unresolved = useMemo(() => getUnresolvedAvailabilityEntries(diagnostics), [diagnostics]);
  useStudioUnsavedChanges({ dirty, saving, dialogs: getDialogs(), subject: "page" });

  const save = () => {
    const canNotify = captureNotificationGuard();
    saveMutation.mutate({
      scope: settings?.scope ?? "host-default",
      mode: getAvailabilityModePayload(draft.mode),
      rules: { activityTypes: draft.activityTypes, sets: draft.sets }
    }, {
      onSuccess: () => {
        setEdited(null);
        if (canNotify()) getNotifications().notify({ level: "success", title: "Activity availability saved" });
      }
    });
  };

  return <StudioDetailPage title="Activity availability" subject="activity availability"
    description={readOnly ? "The activities that people can add to workflows. You don't have permission to change them."
      : "Choose which activities people can add to workflows. Activities that a workflow already contains stay in it."}
    loading={settingsQuery.isFetching || diagnosticsQuery.isFetching}
    error={settingsQuery.isError || diagnosticsQuery.isError ? "Check that the server is running and that you may manage activities." : null}
    save={readOnly ? undefined : {
      dirty,
      saving,
      error: saveMutation.isError ? saveErrorMessage(saveMutation.error) : null,
      onSave: save,
      onDiscard: () => { setEdited(null); saveMutation.reset(); }
    }}
    onRefresh={async () => { await Promise.all([settingsQuery.refetch(), diagnosticsQuery.refetch(), catalogQuery.refetch()]); }}>
    {settings && diagnostics ? <>
      <StudioPageSection title="Starting point" description={readOnly ? undefined : "Another starting point clears the choices below."}>
        <StudioRadioGroup label="Starting point" disabled={readOnly} value={draft.mode} onChange={mode => setEdited(mode === saved.mode ? saved : { mode, activityTypes: [], sets: [] })} options={[
          { value: "AllExcept", label: "Every activity is available, except the ones you turn off" },
          { value: "Only", label: "No activity is available, except the ones you turn on" }
        ]} />
      </StudioPageSection>
      {unresolved.length > 0 ? <StudioPageSection title="Missing activities" description="These choices name an activity or set that is no longer installed.">
        <StudioListContainer>
          {unresolved.map(entry => <MissingReferenceRow key={`${entry.layer}-${entry.referenceKind}-${entry.referenceName}`} entry={entry} draft={draft} onChange={readOnly ? undefined : setEdited} />)}
        </StudioListContainer>
      </StudioPageSection> : null}
      {diagnostics.sets.length > 0 ? <StudioPageSection title="Sets" description="A set turns a group of activities on or off together. The server configuration defines the sets.">
        <div className="activity-availability-sets">
          {diagnostics.sets.map(set => <StudioCheckboxField key={set.name} label={`${set.name} (${set.activityTypeKeys.length})`}
            checked={isRuleTargetEnabled(draft, "sets", set.name)} disabled={readOnly}
            onChange={enabled => setEdited(setRuleTargetEnabled(draft, "sets", set.name, enabled))} />)}
        </div>
      </StudioPageSection> : null}
      <ActivityAvailabilityList diagnostics={diagnostics} catalog={catalogQuery.data?.activities} draft={draft} onChange={readOnly ? undefined : setEdited} />
    </> : null}
  </StudioDetailPage>;
}

function saveErrorMessage(error: unknown) {
  return error instanceof StudioHttpError && [401, 403].includes(error.status)
    ? "You don't have permission to change activity availability."
    : "The changes could not be saved. They are still on this page, so you can try again.";
}

/** The row stays until the change is saved, so that the removal can be undone and the focus isn't lost. */
function MissingReferenceRow({ entry, draft, onChange }: {
  entry: ActivityAvailabilityDiagnosticEntry;
  draft: AvailabilityDraft;
  /** Left out for a user who may only view the settings. */
  onChange?(draft: AvailabilityDraft): void;
}) {
  const name = entry.referenceName ?? "";
  const isActivity = isActivityTypeReference(entry);
  const list = isActivity ? "activityTypes" : "sets";
  const kept = draft[list].includes(name);
  return <StudioListRow className="activity-availability-missing" title={name}
    subtitle={!isManagementEntry(entry) ? "Named by the server configuration" : !kept ? "Will be removed when you save" : isActivity ? "Activity" : "Set"}
    trailing={onChange && isManagementEntry(entry) ? <StudioButton aria-label={`${kept ? "Remove" : "Keep"} ${name}`}
      onClick={() => onChange({ ...draft, [list]: toggleListValue(draft[list], name) })}>{kept ? "Remove" : "Keep"}</StudioButton> : undefined} />;
}
