import { StudioField } from "@elsa-workflows/studio-ui";
import { longestValueRetentionDays, readValueRecording } from "../workflow-model/workflowProperties";
import type { WorkflowValueRecording } from "../workflow-model/workflowTypes";

export function ValueRecordingFields({ strategyOptions, onChange }: {
  strategyOptions: unknown;
  onChange(recording: WorkflowValueRecording | null): void;
}) {
  const recording = readValueRecording(strategyOptions);

  return (
    <>
      <StudioField
        label="Record step values"
        description="Keeps the inputs, outputs and variable changes of every step in published runs, to see them in run details. Secrets, sensitive values and values kept outside the database are left out, other personal data is not. Test runs always record."
      >
        <input type="checkbox" checked={recording !== null} onChange={event => onChange(event.target.checked ? {} : null)} />
      </StudioField>
      {recording ? (
        <StudioField label="Days to keep values" description="Leave empty to keep them as long as the host allows. A shorter limit of the host applies.">
          <input
            type="number"
            min={1}
            max={longestValueRetentionDays}
            step={1}
            value={recording.retentionDays ?? ""}
            onChange={event => {
              if (!event.target.value) return onChange({});
              const retentionDays = Number(event.target.value);
              if (Number.isInteger(retentionDays) && retentionDays >= 1 && retentionDays <= longestValueRetentionDays) onChange({ retentionDays });
            }}
          />
        </StudioField>
      ) : null}
    </>
  );
}
