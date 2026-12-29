import { useId, useMemo, useState } from "react";
import { ChevronDown, ChevronRight } from "lucide-react";
import {
  StatusChip, StudioIconButton, StudioCheckboxField, StudioFactList, StudioPageSection, StudioSearchInput, TechnicalDetails
} from "@elsa-workflows/studio-ui";
import { resolveActivityIcon } from "../activities/activityIcons";
import { renderActivityIcon } from "../activities/activityIconView";
import type { ActivityAvailabilityDiagnosticEntry, ActivityAvailabilityDiagnostics, ActivityCatalogItem } from "../workflow-model/workflowTypes";
import {
  computeEffectiveAvailability,
  getArgumentNames,
  getAvailabilityActivityEntries,
  getAvailabilityActivityName,
  getAvailabilityRuleKey,
  groupAvailabilityEntriesByCategory,
  newestVersionByTypeKey,
  setRuleTargetEnabled,
  type AvailabilityDraft,
  type EffectiveActivityAvailability
} from "./activityAvailability";
import "./activityAvailability.css";

export function ActivityAvailabilityList({ diagnostics, catalog, draft, onChange }: {
  diagnostics: ActivityAvailabilityDiagnostics;
  /** Adds icons, descriptions and versions, and may fail to load. */
  catalog: ActivityCatalogItem[] | undefined;
  draft: AvailabilityDraft;
  /** Left out for a user who may only view the settings. */
  onChange?(draft: AvailabilityDraft): void;
}) {
  const [search, setSearch] = useState("");
  const [offOnly, setOffOnly] = useState(false);
  const entries = useMemo(() => getAvailabilityActivityEntries(diagnostics), [diagnostics]);
  const catalogByKey = useMemo(() => newestVersionByTypeKey(catalog ?? []), [catalog]);
  const availability = useMemo(() => computeEffectiveAvailability(entries, diagnostics.sets, draft), [entries, diagnostics, draft]);
  const effective = (entry: ActivityAvailabilityDiagnosticEntry) => availability.get(getAvailabilityRuleKey(entry))!;

  const term = search.trim().toLowerCase();
  const shown = entries.filter(entry => (!offOnly || !effective(entry).enabled)
    && [getAvailabilityActivityName(entry), catalogByKey.get(entry.activityTypeKey ?? "")?.description, entry.activityTypeKey, entry.category].some(value => value?.toLowerCase().includes(term)));
  const available = entries.filter(entry => effective(entry).enabled).length;
  const setEnabled = (targets: ActivityAvailabilityDiagnosticEntry[], enabled: boolean) =>
    onChange?.(targets.reduce((next, entry) => setRuleTargetEnabled(next, "activityTypes", getAvailabilityRuleKey(entry), enabled), draft));

  return <StudioPageSection title="Activities" description={`${available} of ${entries.length} available`}>
    <div className="activity-availability-filters">
      <StudioSearchInput aria-label="Search activities" placeholder="Search activities" value={search} onChange={event => setSearch(event.target.value)}
        onKeyDown={event => { if (event.key === "Enter") event.preventDefault(); }} />
      <StudioCheckboxField label="Show only unavailable" checked={offOnly} onChange={setOffOnly} />
    </div>
    {shown.length === 0 ? <p role="status">{entries.length === 0 ? "No activities are installed." : "No activities match."}</p> : null}
    {groupAvailabilityEntriesByCategory(shown).map(group => {
      const changeable = group.entries.filter(entry => onChange && !effective(entry).lockedBy);
      const on = changeable.filter(entry => effective(entry).enabled).length;
      const title = `${group.category} (${group.entries.length})`;
      return <section key={group.category} className="activity-availability-group" aria-label={group.category}>
        <header>{changeable.length > 0
          ? <StudioCheckboxField label={title} checked={on === changeable.length} indeterminate={on > 0 && on < changeable.length}
            onChange={() => setEnabled(changeable, on < changeable.length)} />
          : title}</header>
        {group.entries.map(entry => <ActivityRow key={`${entry.activityTypeKey}|${entry.activityDefinitionId}`} entry={entry}
          availability={effective(entry)} catalogItem={catalogByKey.get(entry.activityTypeKey ?? "")} readOnly={!onChange} onChange={enabled => setEnabled([entry], enabled)} />)}
      </section>;
    })}
  </StudioPageSection>;
}

function ActivityRow({ entry, availability, catalogItem, readOnly, onChange }: {
  entry: ActivityAvailabilityDiagnosticEntry;
  availability: EffectiveActivityAvailability;
  catalogItem: ActivityCatalogItem | undefined;
  readOnly: boolean;
  onChange(enabled: boolean): void;
}) {
  const [open, setOpen] = useState(false);
  const detailsId = useId();
  const name = getAvailabilityActivityName(entry);
  const icon = resolveActivityIcon(catalogItem);
  const inputs = getArgumentNames(catalogItem?.inputs);
  const outputs = getArgumentNames(catalogItem?.outputs);
  return <div className="activity-availability-row">
    <StudioCheckboxField checked={availability.enabled} disabled={readOnly || availability.lockedBy !== null} onChange={onChange} label={<>
      <span className="wf-activity-icon" data-icon={icon} aria-hidden="true">{renderActivityIcon(icon, "activity")}</span>{name}
    </>} />
    {availability.lockedBy === "host-baseline" ? <StatusChip>Blocked by the server</StatusChip> : null}
    {availability.lockedBy === "set-rule" ? <StatusChip>{`Set: ${availability.governingSet}`}</StatusChip> : null}
    <StudioIconButton variant="ghost" size="sm" aria-label={`Details of ${name}`} aria-expanded={open} aria-controls={open ? detailsId : undefined}
      onClick={() => setOpen(!open)}>{open ? <ChevronDown size={16} aria-hidden="true" /> : <ChevronRight size={16} aria-hidden="true" />}</StudioIconButton>
    {availability.lockedBy === "host-baseline" ? <p data-blocked>{entry.reason}</p> : <p>{catalogItem?.description}</p>}
    {open ? <div id={detailsId} className="activity-availability-details">
      <StudioFactList>
        <div><dt>Type</dt><dd>{entry.activityTypeKey}</dd></div>
        {catalogItem ? <div><dt>Version</dt><dd>{catalogItem.version}</dd></div> : null}
        {inputs.length > 0 ? <div><dt>Inputs</dt><dd>{inputs.join(", ")}</dd></div> : null}
        {outputs.length > 0 ? <div><dt>Outputs</dt><dd>{outputs.join(", ")}</dd></div> : null}
      </StudioFactList>
      <TechnicalDetails><pre>{JSON.stringify({ diagnostic: entry, catalog: catalogItem }, null, 2)}</pre></TechnicalDetails>
    </div> : null}
  </div>;
}
