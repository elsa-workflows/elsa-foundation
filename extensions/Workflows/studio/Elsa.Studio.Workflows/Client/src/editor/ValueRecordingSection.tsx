import { StudioField } from "@elsa-workflows/studio-ui";
import { longestValueRetentionDays, readValueRecording } from "../workflow-model/workflowProperties";
import type { WorkflowValueRecording } from "../workflow-model/workflowTypes";

export function ValueRecordingSection({ strategyOptions, onChange }: {
  strategyOptions: unknown;
  onChange(recording: WorkflowValueRecording | null): void;
}) {
  const recording = readValueRecording(strategyOptions);

  return (
    <section className="wf-properties-section">
      <h3>Recorded values</h3>
      <div className="wf-properties-strategy-field">
        <StudioField
          label="Record step values in published runs"
          description="Keeps the inputs and outputs of every step and every variable change, so that you can see them in run details. Secrets, sensitive values and values kept outside the database are left out, other personal data is not. Test runs always record. A change applies to runs of the next published version."
        >
          <input type="checkbox" checked={recording !== null} onChange={event => onChange(event.target.checked ? {} : null)} />
        </StudioField>
        {recording ? (
          <StudioField
            label="Days to keep recorded values"
            description="Leave empty to keep them as long as the host allows. The host's limit applies when it is shorter."
          >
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
      </div>
    </section>
  );
}
