import { StudioField } from "@elsa-workflows/studio-ui";
import type { StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import { listActivationStrategies } from "./activationStrategiesApi";
import { UnlistedStrategySection, useHostStrategies } from "./hostStrategies";
import { readActivationStrategy } from "../workflow-model/workflowProperties";
import type { ActivationStrategy } from "../workflow-model/workflowTypes";

const noStrategyLabel = "Always start";

export function ActivationStrategySection({ strategyOptions, context, onChange }: {
  strategyOptions: unknown;
  context: StudioEndpointContext;
  onChange(alias: string | null): void;
}) {
  const stored = readActivationStrategy(strategyOptions);
  const { state, retry } = useHostStrategies(listActivationStrategies, context);

  if (state.status !== "ready") {
    return (
      <UnlistedStrategySection
        heading="Activation"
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
    <section className="wf-properties-section">
      <h3>Activation</h3>
      <div className="wf-properties-strategy-field"><StudioField controlId="wf-activation-strategy" label="Activation strategy">
        <select
          id="wf-activation-strategy"
          aria-label="Activation strategy"
          aria-describedby="wf-activation-strategy-help"
          value={stored ?? ""}
          onChange={event => onChange(event.target.value || null)}
        >
          <option value="">{noStrategyLabel}</option>
          {stored !== null && !selected ? <option value={stored} disabled>{stored} (not on this host)</option> : null}
          {strategies.map(strategy => <option key={strategy.alias} value={strategy.alias}>{strategy.displayName}</option>)}
        </select>
        <p id="wf-activation-strategy-help" className="wf-properties-strategy-status wf-muted">
          {describe(stored, selected)}
          {" "}A change applies to runs of the next published version. Test runs ignore the strategy.
        </p>
      </StudioField></div>
    </section>
  );
}

function describe(stored: string | null, selected: ActivationStrategy | undefined): string {
  if (stored === null) return "Every start creates a run, also while other runs are active.";
  if (!selected) return "This host does not have the stored strategy, and publishing will reject it. It is kept until you choose another option.";
  return selected.requiresCorrelationId
    ? `${selected.description} Every start needs a correlation id, which Run in Studio cannot give: start the workflow through the API or with an event.`
    : selected.description;
}
