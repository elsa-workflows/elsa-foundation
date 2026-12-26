import React, { Suspense } from "react";
import { AssistantResultBoundary } from "./AssistantResultBoundary";
import { presentsResourceModule, type StudioAssistantResultControlContribution, type StudioAssistantResultRendererContribution, type StudioAssistantToolResult } from "@elsa-workflows/studio-sdk";
import { ResultControls } from "./AssistantProposalReview";

/** Displays module payloads opaquely through registered presentation, with a safe structured fallback. */
export function AssistantToolResults({ results, renderers, controls = [] }: { results: StudioAssistantToolResult[]; renderers: StudioAssistantResultRendererContribution[]; controls?: StudioAssistantResultControlContribution[] }) {
  return <section aria-label="Module results">{results.map(result => {
    const payload = result.payload ?? result.receipt?.evidence;
    return <article key={result.toolCallId} data-succeeded={result.succeeded}><p>{result.content}</p>
      {result.receipt ? <div><small>{result.receipt.scope === "clientWorkingState" ? "Local working state" : "Persisted resource"}</small>
        <p>Observed target: {result.receipt.after.resourceId ?? result.receipt.after.resourceType} · revision {result.receipt.after.revision ?? "unversioned"}</p></div> : null}
      <AssistantResultBoundary key={result.toolCallId} fallback={<pre>{JSON.stringify(payload, null, 2)}</pre>}><ToolResultPresentation result={result} renderers={renderers} controls={controls} /></AssistantResultBoundary>
    </article>;
  })}</section>;
}

function ToolResultPresentation({ result, renderers, controls = [] }: { result: StudioAssistantToolResult; renderers: StudioAssistantResultRendererContribution[]; controls?: StudioAssistantResultControlContribution[] }) {
  const payload = result.payload ?? result.receipt?.evidence;
  const props = { proposal: undefined, resourceTarget: result.receipt?.after, result: payload, resultType: payload?.typeId, toolResult: result };
  const resourceModuleId = result.receipt?.after.moduleId;
  const matches = renderers.filter(item => (!resourceModuleId || presentsResourceModule(item, resourceModuleId))
    && (!item.schemaVersions || item.schemaVersions.includes(payload?.schemaVersion ?? ""))
    && (item.resultTypes?.includes(payload?.typeId ?? "") || item.supports?.(props)));
  const Component = matches.length === 1 ? matches[0].component : undefined;
  const fallback = payload ? <pre>{JSON.stringify(payload, null, 2)}</pre> : null;
  const controlled = <ResultControls controls={controls} props={props} resourceModuleId={resourceModuleId} typeId={payload?.typeId} schemaVersion={payload?.schemaVersion} />;
  return <>{Component ? <Suspense fallback={fallback}><Component {...props} /></Suspense> : fallback}{controlled}</>;
}
