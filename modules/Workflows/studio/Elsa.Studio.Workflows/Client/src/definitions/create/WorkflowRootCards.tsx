import { GitBranch, ListOrdered } from "lucide-react";
import { StudioChoiceCardGroup, type StudioChoiceCardOption } from "@elsa-workflows/studio-ui";
import type { ActivityCatalogItem } from "../../workflow-model/workflowTypes";
import { findCompositionActivity, getCompositionKind, getCreateRootActivity } from "../../editor/editorHelpers";
import { createWorkflowRootOptions, type CreateWorkflowKind } from "../../editor/editorTypes";

// The Flowchart / Sequence title + hint block shared by the two "choose a container" surfaces:
// CreateWorkflowDialog's radio card and the empty-slot picker's action button. Keeping the copy in one
// place means both stay in sync with createWorkflowRootOptions.
function RootOptionBody({ label, hint }: { label: string; hint: string }) {
  return (
    <>
      <span className="wf-root-card-title">{label}</span>
      <span className="wf-root-card-hint">{hint}</span>
    </>
  );
}

function rootIcon(kind: CreateWorkflowKind) {
  return kind === "flowchart" ? <GitBranch size={15} /> : <ListOrdered size={15} />;
}

// Radio-group variant used inside the Create Workflow dialog (one root activity is selected).
export function WorkflowRootRadioCards({ catalog, value, onChange, availabilityKnown = true }: {
  catalog: ActivityCatalogItem[];
  value: string | null;
  onChange(value: string): void;
  availabilityKnown?: boolean;
}) {
  const available = catalog.filter(activity => activity.available !== false && activity.authoringTemplate);
  const selected = getCreateRootActivity(value, catalog);
  const selectedKind = selected ? getCompositionKind(selected) : "";
  const activityByKind = new Map<CreateWorkflowKind, ActivityCatalogItem>();

  const choiceOptions: StudioChoiceCardOption<CreateWorkflowKind>[] = createWorkflowRootOptions.map(option => {
    const activity = findCompositionActivity(available, option.value);
    if (activity) activityByKind.set(option.value, activity);
    const reason = availabilityKnown ? getRootAvailabilityReason(catalog, option.value, option.label) : undefined;
    return {
      value: option.value,
      title: option.label,
      icon: rootIcon(option.value),
      disabled: !availabilityKnown || !activity,
      description: reason ? (
        <>
          <span>{option.hint}</span>
          <span className="wf-root-card-unavailable"> {reason}</span>
        </>
      ) : option.hint
    };
  });

  return (
    <StudioChoiceCardGroup
      label="Root activity"
      value={selectedKind as CreateWorkflowKind}
      options={choiceOptions}
      columns={2}
      onChange={kind => {
        const activity = activityByKind.get(kind);
        if (activity) onChange(activity.activityVersionId);
      }}
    />
  );
}

function getRootAvailabilityReason(catalog: ActivityCatalogItem[], kind: CreateWorkflowKind, label: string) {
  const candidates = catalog.filter(activity => getCompositionKind(activity) === kind);
  if (!candidates.length) return `${label} isn't included in this activity catalog.`;
  if (candidates.some(activity => activity.available !== false && activity.authoringTemplate)) return undefined;
  if (candidates.some(activity => activity.available !== false)) {
    return `${label} has no available authoring template in this catalog.`;
  }
  const suppliedReason = candidates.find(activity => activity.availabilityReason?.trim())?.availabilityReason?.trim();
  return suppliedReason ?? `${label} is listed but unavailable in this activity catalog.`;
}

// Button variant used by the empty-slot picker (clicking a card immediately drops that container into
// the current slot). Reuses the same card visual as the dialog.
export function WorkflowRootButtonCards({ onPick }: { onPick(value: CreateWorkflowKind): void }) {
  return (
    <div className="wf-root-cards" role="group" aria-label="Fill this slot">
      {createWorkflowRootOptions.map(option => (
        <button
          key={option.value}
          type="button"
          className="wf-root-card"
          aria-label={option.label}
          onClick={() => onPick(option.value)}
        >
          <RootOptionBody label={option.label} hint={option.hint} />
        </button>
      ))}
    </div>
  );
}
