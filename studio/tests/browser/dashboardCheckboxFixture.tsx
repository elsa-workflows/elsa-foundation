import React, { useState } from "react";
import { createRoot } from "react-dom/client";
import { StudioButton, StudioPage, StudioPageHeader } from "@elsa-workflows/studio-ui";
import { QueryControls } from "../../../modules/Dashboard/studio/Elsa.Studio.Dashboard/Client/src/native/QueryControls";
import { QuestionWorkspace } from "../../../modules/Dashboard/studio/Elsa.Studio.Dashboard/Client/src/native/QuestionWorkspace";
import { NativeDialog, QuestionPickerDialog, ShareDialog, TileOptionsDialog } from "../../../modules/Dashboard/studio/Elsa.Studio.Dashboard/Client/src/native/ResourceDialogs";
import { ResultView } from "../../../modules/Dashboard/studio/Elsa.Studio.Dashboard/Client/src/native/ResultView";
import type { DashboardApi } from "../../../modules/Dashboard/studio/Elsa.Studio.Dashboard/Client/src/native/api";
import { initialDefinition, type DashboardResource, type DashboardTile, type DatasetDeclaration, type QueryResult } from "../../../modules/Dashboard/studio/Elsa.Studio.Dashboard/Client/src/native/types";
import "../../src/essentials/Elsa.Studio.Hosting/Client/src/app/styles.css";
import "../../../modules/Dashboard/studio/Elsa.Studio.Dashboard/Client/src/native/native.css";
import { startAppearance } from "../../src/essentials/Elsa.Studio.Hosting/Client/src/app/appearance";

startAppearance();

const dataset: DatasetDeclaration = {
  id: "checkbox-runs", ownerModuleId: "Checkbox fixture", schemaRevision: "1", title: "Retained workflow runs", description: "Rendered native grouping and parameter controls.",
  fields: [
    { id: "definitionId", label: "Workflow definition", type: "string", filterOperators: ["eq"], nullable: false, groupable: true, sortable: true, projectable: true },
    { id: "status", label: "Current status", type: "string", filterOperators: ["eq"], nullable: false, groupable: true, sortable: true, projectable: true },
    { id: "runKind", label: "Run kind", type: "string", filterOperators: ["eq"], nullable: false, groupable: true, sortable: true, projectable: true }
  ],
  metrics: [{ id: "started", revision: "1", label: "Started runs", unit: "runs", description: "Number of selected runs." }]
};
const parameters = [
  { name: "category", type: "string", required: false, nullable: false, default: { type: "string", literal: "retail" } },
  { name: "minimum", type: "integer", required: false, nullable: false, default: { type: "integer", literal: "1" } }
];
function Fixture() {
  const emptyQuestion = new URLSearchParams(window.location.search).has("emptyQuestion");
  const readOnly = new URLSearchParams(window.location.search).has("readOnly");
  const [definition, setDefinition] = useState(() => ({ ...initialDefinition(emptyQuestion ? undefined : dataset), query: { ...initialDefinition(emptyQuestion ? undefined : dataset).query, parameters } }));
  const [previewRuns, setPreviewRuns] = useState(0);
  const [showTile, setShowTile] = useState(false);
  const [tile, setTile] = useState<DashboardTile>({ id: "tile", questionId: "question", size: "medium", referenceState: "available" });
  const question: DashboardResource = { id: "question", kind: "question", revision: "1", name: "Runs", description: "", ownerId: "viewer", definition,
    capabilities: { canRead: true, canEdit: true, canCopy: true, canDelete: true, canShare: true }, createdAt: "", updatedAt: "" };
  const api = { get: async () => question } as unknown as DashboardApi;
  return <main className="named-workspace" style={{ padding: 24 }}>
    <QuestionWorkspace title="Runs" status="Personal draft · Not saved" previewDisabled={!definition.query.dataset.id} previewBusy={false} onPreview={() => setPreviewRuns(value => value + 1)}
      build={<><QueryControls definition={definition} datasets={[dataset]} disabled={readOnly} onChange={setDefinition} /><output aria-label="Selected grouping fields">{definition.query.groupBy.join(", ")}</output></>}
      preview={<section className="named-preview" aria-label="Preview results"><h3>Results</h3><p>Explicit preview runs: <output aria-label="Preview runs">{previewRuns}</output></p><p>Results use your current access.</p></section>}
      properties={<><label>Name<input value="Runs" readOnly /></label><label>Description<textarea value="" readOnly /></label><fieldset><legend>Result presentation</legend><label>Visualization<select defaultValue="table"><option>table</option><option>bar</option></select></label></fieldset></>} />
    <button type="button" onClick={() => setShowTile(true)}>Open tile settings</button>
    <output aria-label="Tile parameter overrides">{JSON.stringify(tile.parameters ?? {})}</output>
    {showTile ? <TileOptionsDialog api={api} tile={tile} onClose={() => setShowTile(false)} onApply={value => { setTile(value); setShowTile(false); }} /> : null}
  </main>;
}
function LongNameFixture() {
  const [showShare, setShowShare] = useState(false);
  const params = new URLSearchParams(window.location.search);
  const name = params.has("shortName") ? "Operations" : `Metric${"A".repeat(164)}`;
  const dashboard: DashboardResource = { id: "dashboard", kind: "dashboard", revision: "1", name, description: "A legal dashboard name", ownerId: "viewer",
    tiles: params.has("includedQuestion") ? [{ id: "tile", questionId: pickerQuestion.id, size: "medium", referenceState: "available" }] : [],
    capabilities: { canRead: true, canEdit: true, canCopy: true, canDelete: true, canShare: true }, createdAt: "", updatedAt: "" };
  const api = { get: async (kind: string) => kind === "question" ? { ...pickerQuestion, name: "Started run quality" } : dashboard, audience: async () => ({ items: [] }), candidates: async () => ({ items: [] }), share: async () => dashboard } as unknown as DashboardApi;
  return <main style={{ padding: 24 }}><StudioPage className="named-workspace"><div className="named-editor-content">
    <StudioPageHeader headingLevel={2} title={name} description="Revision 1" actions={<>
      <StudioButton variant="primary">Save layout</StudioButton><StudioButton>Copy saved version</StudioButton>
      <StudioButton onClick={() => setShowShare(true)}>Share</StudioButton><StudioButton>History</StudioButton><StudioButton>Back to dashboards</StudioButton>
    </>} />
    <div className="named-definition-meta"><label>Name<input value={name} readOnly /></label><label>Description<textarea value={dashboard.description} readOnly /></label></div>
    {showShare ? <ShareDialog api={api} resource={dashboard} onClose={() => setShowShare(false)} onSaved={() => setShowShare(false)} /> : null}
  </div></StudioPage></main>;
}
function SourceRecordsFixture() {
  const [showRecords, setShowRecords] = useState(false);
  const result: QueryResult = {
    outcome: "succeeded", interpretation: "Current retained, authorized workflow runs.", coverage: { status: "unknown", description: "Collection and retention completeness is unknown." },
    columns: [
      { id: "executionId", label: "Run", type: "string" },
      { id: "definitionId", label: "Workflow definition", type: "string" },
      { id: "status", label: "Current status", type: "string" },
      { id: "runKind", label: "Run kind", type: "string" },
      { id: "startedAt", label: "Started at", type: "instant" },
      { id: "completedAt", label: "Completed at", type: "instant" },
      { id: "durationMs", label: "Elapsed terminal duration", type: "decimal", unit: "milliseconds" }
    ],
    rows: [{ key: "run-a", values: {
      executionId: { type: "string", value: "87c7d7039f5e4f1f81818a8923a83d28" },
      definitionId: { type: "string", value: "customer-onboarding-approval" },
      status: { type: "string", value: "completed" }, runKind: { type: "string", value: "publishedRun" },
      startedAt: { type: "instant", value: "2026-11-06T08:10:00.000Z" },
      completedAt: { type: "instant", value: "2026-11-06T08:11:30.000Z" },
      durationMs: { type: "decimal", value: "90000" }
    } }]
  };
  return <main className="named-workspace" style={{ padding: 24 }}>
    <StudioButton onClick={() => setShowRecords(true)}>View matching records</StudioButton>
    {showRecords ? <NativeDialog title="Matching source records" onClose={() => setShowRecords(false)}><ResultView result={result} visualization={{ kind: "table", y: [] }} /></NativeDialog> : null}
  </main>;
}
const pickerQuestion: DashboardResource = {
  id: "long-named-question", kind: "question", revision: "1", name: `Metric${"A".repeat(164)}`, description: "A legal saved question name", ownerId: "viewer", definition: initialDefinition(dataset),
  capabilities: { canRead: true, canEdit: true, canCopy: true, canDelete: true, canShare: true }, createdAt: "", updatedAt: ""
};
const pickerApi = { list: async (_kind: string, ownership: string) => ({ items: ownership === "mine" ? [pickerQuestion] : [] }) } as unknown as DashboardApi;
function QuestionPickerFixture() {
  const [showPicker, setShowPicker] = useState(false);
  const [picked, setPicked] = useState<DashboardResource>();
  const [count, setCount] = useState(0);
  return <main className="named-workspace" style={{ padding: 24 }}>
    <StudioButton onClick={() => setShowPicker(true)}>Add a saved question</StudioButton>
    <output aria-label="Added question name">{picked?.name}</output><output aria-label="Added question count">{count}</output>
    {showPicker ? <QuestionPickerDialog api={pickerApi} onClose={() => setShowPicker(false)} onCreate={() => setShowPicker(false)} onPick={question => { setPicked(question); setCount(value => value + 1); setShowPicker(false); }} /> : null}
  </main>;
}
const params = new URLSearchParams(window.location.search);
createRoot(document.getElementById("root")!).render(<>{params.has("questionPicker") ? <QuestionPickerFixture /> : params.has("sourceRecords") ? <SourceRecordsFixture /> : params.has("longName") ? <LongNameFixture /> : <Fixture />}</>);
