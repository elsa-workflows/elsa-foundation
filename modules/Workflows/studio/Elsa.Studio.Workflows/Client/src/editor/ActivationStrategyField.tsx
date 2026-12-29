import { StudioField } from "@elsa-workflows/studio-ui";
import type { StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import { listActivationStrategies } from "./activationStrategiesApi";
import { UnlistedStrategyField, useHostStrategies } from "./hostStrategies";
import { readActivationStrategy } from "../workflow-model/workflowProperties";
import type { ActivationStrategy } from "../workflow-model/workflowTypes";

const noStrategyLabel = "Always start";

export function ActivationStrategyField({ strategyOptions, context, onChange }: {
  strategyOptions: unknown;
  context: StudioEndpointContext;
  onChange(alias: string | null): void;
}) {
  const stored = readActivationStrategy(strategyOptions);
  const { state, retry } = useHostStrategies(listActivationStrategies, context);

  if (state.status !== "ready") {
    return (
      <UnlistedStrategyField
        label="Activation strategy"
        labelPlural="Activation strategies"
        stored={stored ?? noStrategyLabel}
        status={state.status}
        retry={retry}
      />
    );
  }

  const strategies = state.catalog;
  const selected = strategies.find(strategy => strategy.alias === stored);

  return (
    <StudioField label="Activation strategy" description={describe(stored, selected)}>
      <select id="wf-activation-strategy" value={stored ?? ""} onChange={event => onChange(event.target.value || null)}>
        <option value="">{noStrategyLabel}</option>
        {stored !== null && !selected ? <option value={stored} disabled>{stored} (not on this host)</option> : null}
        {strategies.map(strategy => <option key={strategy.alias} value={strategy.alias}>{strategy.displayName}</option>)}
      </select>
    </StudioField>
  );
}

function describe(stored: string | null, selected: ActivationStrategy | undefined): string {
  if (stored === null) return "Every start creates a run, also while other runs are active.";
  if (!selected) return "This host does not have the stored strategy, and publishing will reject it. It is kept until you choose another option.";
  return [
    selected.description,
    selected.requiresCorrelationId ? "Every start needs a correlation ID. Studio asks for it when you run the workflow." : null,
    "Test runs ignore this."
  ].filter(Boolean).join(" ");
}
