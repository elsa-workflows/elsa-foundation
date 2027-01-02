import { useState } from "react";
import { StudioButton } from "@elsa-workflows/studio-ui";
import type { ActivityPlacement } from "./activityPlacement";

export function usePlacementFilter(placement?: ActivityPlacement) {
  const [filter, setFilter] = useState("");
  const active = placement?.report?.filters.some(f => filter === "Yes:" + f.key || filter === "No:" + f.key);
  return [active ? filter : "", setFilter] as const;
}

export function PlacementControls({ placement, activeFilter, onChange }: {
  placement?: ActivityPlacement; activeFilter: string; onChange(value: string): void;
}) {
  const report = placement?.report;
  return <>
    {placement?.loading && <small className="wf-placement-note" role="status">Checking placement…</small>}
    {placement?.failed && <div className="wf-placement-note" role="alert">
      Placement check unavailable. <StudioButton size="sm" onClick={placement.retry}>Try again</StudioButton>
    </div>}
    {report && report.filters.length > 0 && <select className="wf-placement-filter" aria-label="Filter by execution characteristic"
      value={activeFilter} onChange={event => onChange(event.target.value)}>
      <option value="">All execution characteristics</option>
      {report.filters.map(f => <optgroup key={f.key} label={f.name}>
        <option value={"Yes:" + f.key}>{f.name} · Yes</option>
        <option value={"No:" + f.key}>{f.name} · No</option>
      </optgroup>)}
    </select>}
    {!!report?.requirements.length && <div className="wf-placement-note" role="note">{report?.requirements.join(" ")}</div>}
  </>;
}
