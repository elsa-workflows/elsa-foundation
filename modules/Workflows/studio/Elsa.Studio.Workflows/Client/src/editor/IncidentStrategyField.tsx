import { StudioField } from "@elsa-workflows/studio-ui";
import type { StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import { UnlistedStrategyField, useHostStrategies } from "./hostStrategies";
import { listIncidentStrategies } from "../publishing/publishingApi";
import { readIncidentStrategyReference } from "../workflow-model/workflowProperties";
import type {
  IncidentStrategyDescriptor,
  IncidentStrategyReference
} from "../workflow-model/workflowTypes";

function strategyKey(reference: IncidentStrategyReference): string {
  return JSON.stringify([reference.alias, reference.version]);
}

function sameStrategy(left: IncidentStrategyReference, right: IncidentStrategyReference): boolean {
  return left.alias.toUpperCase() === right.alias.toUpperCase() && left.version === right.version;
}

function strategyLabel(descriptor: IncidentStrategyDescriptor, items: IncidentStrategyDescriptor[]): string {
  const matchingNames = items.filter(item => item.displayName.toUpperCase() === descriptor.displayName.toUpperCase());
  if (matchingNames.length <= 1) return descriptor.displayName;
  const differentAliases = matchingNames.some(item => item.alias.toUpperCase() !== descriptor.alias.toUpperCase());
  return differentAliases
    ? `${descriptor.displayName} (${descriptor.alias}, version ${descriptor.version})`
    : `${descriptor.displayName} (version ${descriptor.version})`;
}

export function IncidentStrategyField({ strategyOptions, context, onChange }: {
  strategyOptions: unknown;
  context: StudioEndpointContext;
  onChange(reference: IncidentStrategyReference | null): void;
}) {
  const stored = readIncidentStrategyReference(strategyOptions);
  const { state, retry } = useHostStrategies(listIncidentStrategies, context);
  const storedLabel = stored ? `${stored.alias} / ${stored.version}` : "Use host default";

  if (state.status !== "ready") {
    return (
      <UnlistedStrategyField
        label="Incident strategy"
        labelPlural="Incident strategies"
        stored={storedLabel}
        status={state.status}
        retry={retry}
      />
    );
  }

  const { items, defaultStrategy } = state.catalog;
  const resolvedStored = stored ? items.find(item => sameStrategy(item, stored)) : undefined;
  const selectedKey = resolvedStored
    ? strategyKey(resolvedStored)
    : stored
      ? strategyKey(stored)
      : "";
  const defaultDescriptor = items.find(item => sameStrategy(item, defaultStrategy));
  const selectedDescriptor = stored ? resolvedStored : defaultDescriptor;
  const defaultLabel = defaultDescriptor
    ? `Use host default (${defaultDescriptor.displayName})`
    : "Use host default";

  return (
    <StudioField label="Incident strategy" description={items.length === 0
      ? "This host lists no incident strategies, so only its default is available."
      : stored && !resolvedStored
        ? "This host no longer has the stored strategy. It is kept until you choose another option."
        : selectedDescriptor?.description ?? "What happens when an activity fails."}>
      <select
        id="wf-incident-strategy"
        value={selectedKey}
        onChange={event => {
          const selected = items.find(item => strategyKey(item) === event.target.value);
          if (selected) onChange({ alias: selected.alias, version: selected.version });
          else onChange(null);
        }}
      >
        <option value="">{defaultLabel}</option>
        {stored && !resolvedStored ? <option value={selectedKey} disabled>{storedLabel} (unresolved)</option> : null}
        {items.map(item => <option key={strategyKey(item)} value={strategyKey(item)}>{strategyLabel(item, items)}</option>)}
      </select>
    </StudioField>
  );
}
