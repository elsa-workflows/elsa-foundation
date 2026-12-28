import type { ChangedReferenceKey } from "../contract/activityContractComparison";
import type { StudioActivityDefinitionContract } from "@elsa-workflows/studio-sdk";

/**
 * The payload after a change of the contract: the value of an output and the connections of an outcome follow a changed
 * reference key, and go when the activity no longer has the output or outcome, because no screen shows them anymore.
 */
export function followContract(payload: unknown, contract: Pick<StudioActivityDefinitionContract, "outputs" | "outcomes">, changedKey?: ChangedReferenceKey): unknown {
  const { outputMappings = [], outcomeMappings = [] } = payload as { outputMappings?: { outputReferenceKey: string }[]; outcomeMappings?: { boundaryOutcomeReferenceKey: string }[] };
  const outputs = new Set(contract.outputs?.map(output => output.referenceKey));
  const outcomes = new Set(contract.outcomes.map(outcome => outcome.referenceKey));
  const follow = (kind: ChangedReferenceKey["kind"], key: string) => changedKey?.kind === kind && changedKey.from === key ? changedKey.to : key;
  const next = {
    ...payload as object,
    outputMappings: outputMappings.map(mapping => ({ ...mapping, outputReferenceKey: follow("output", mapping.outputReferenceKey) })).filter(mapping => outputs.has(mapping.outputReferenceKey)),
    outcomeMappings: outcomeMappings.map(mapping => ({ ...mapping, boundaryOutcomeReferenceKey: follow("outcome", mapping.boundaryOutcomeReferenceKey) })).filter(mapping => outcomes.has(mapping.boundaryOutcomeReferenceKey))
  };
  return changedKey || next.outputMappings.length !== outputMappings.length || next.outcomeMappings.length !== outcomeMappings.length ? next : payload;
}
