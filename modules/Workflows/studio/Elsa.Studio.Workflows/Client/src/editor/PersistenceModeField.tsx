import { StudioField } from "@elsa-workflows/studio-ui";
import { useEffect, useState } from "react";
import type { StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import { getHostPersistenceMode } from "./persistenceModeApi";
import { isPersistenceMode, persistenceModes, readStoredPersistenceMode } from "../workflow-model/workflowProperties";
import type { PersistenceMode } from "../workflow-model/workflowTypes";

const descriptions: Record<PersistenceMode, string> = {
  Durable: "Saves after every activity. After a crash, the run continues from the last completed one.",
  Balanced: "Saves when a run waits, fails or ends, and at intervals during long work. After a crash, the activities since the last save run again.",
  Ephemeral: "Keeps the run in memory: a crash loses it, and a finished run leaves no trace. A run that fails, waits more than a few seconds, uses events, or starts background work or a child workflow is saved. Not for workflows that start on a schedule or an event."
};

const hostDefaultDescription = "Runs use the host's default mode.";
const unrecognizedDescription = "Studio does not know the stored mode, and publishing will reject it. It is kept until you choose another option.";

export function PersistenceModeField({ strategyOptions, context, onChange }: {
  strategyOptions: unknown;
  context: StudioEndpointContext;
  onChange(mode: PersistenceMode | null): void;
}) {
  const [defaultState, setDefaultState] = useState<{ context: StudioEndpointContext; mode: string } | null>(null);
  useEffect(() => {
    let cancelled = false;
    void getHostPersistenceMode(context).then(mode => {
      if (!cancelled) setDefaultState({ context, mode });
    }, () => {
      if (!cancelled) setDefaultState(null);
    });
    return () => { cancelled = true; };
  }, [context]);
  const hostDefault = defaultState?.context === context ? defaultState.mode : null;
  const stored = readStoredPersistenceMode(strategyOptions);
  const recognized = isPersistenceMode(stored) ? stored : null;
  const unrecognized = stored !== null && recognized === null;
  const effective = recognized ?? (isPersistenceMode(hostDefault) ? hostDefault : null);

  return (
    <StudioField label="Persistence mode" description={unrecognized ? unrecognizedDescription : effective ? descriptions[effective] : hostDefaultDescription}>
      <select id="wf-persistence-mode" value={stored ?? ""} onChange={event => onChange(isPersistenceMode(event.target.value) ? event.target.value : null)}>
        <option value="">{hostDefault ? `Use host default (${hostDefault})` : "Use host default"}</option>
        {unrecognized ? <option value={stored} disabled>{stored} (unrecognized)</option> : null}
        {persistenceModes.map(mode => <option key={mode} value={mode}>{mode}</option>)}
      </select>
    </StudioField>
  );
}
