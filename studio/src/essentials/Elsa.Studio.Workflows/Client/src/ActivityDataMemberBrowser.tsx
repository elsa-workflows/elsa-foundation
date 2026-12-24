import { useEffect, useId, useLayoutEffect, useRef, useState } from "react";
import { ChevronRight } from "lucide-react";
import { SkeletonRows, StudioButton, StudioField } from "@elsa-workflows/studio-ui";
import { matchesMemberOffer, matchesParameterOffer, type ActivityDataParameterSource, type ActivityDataBinding, type ActivityDataContextResult, type ActivityDataSourceFacts, type ActivityDataTarget } from "./api/activityDataSelection";
import type { ActivityDataSelectionHost } from "./activityDataSelection";
import { activityDataBreadcrumbs, activityDataMemberBrowser, activityDataTypeLabel, appendActivityDataMember,
  describeActivityDataMemberFinding, groupActivityDataSources, isPlainMemberName, plainMemberNameGuidance } from "./activityDataPickerModel";

interface Selection {
  source?: ActivityDataBinding;
  parameterSource?: ActivityDataParameterSource;
  snapshotHash?: string;
  sourceId?: string;
  label: string;
  path: string[];
}
type Packet = { selection: Selection; result: ActivityDataContextResult; source: ActivityDataSourceFacts };

/** The member-enabled branch of the existing popover. Navigation is transient; only a fresh server offer commits. */
export function ActivityDataMemberBrowser({ host, target, result, current, refreshing, onSelect, onRefusal, onRefresh, expression }: {
  host: ActivityDataSelectionHost; target: ActivityDataTarget; result: ActivityDataContextResult; current: boolean;
  refreshing: boolean; onSelect(binding: ActivityDataBinding): void;
  onRefusal(result: ActivityDataContextResult): void; onRefresh(): void;
  expression?: { type: string; onSelect(result: ActivityDataContextResult, source: ActivityDataSourceFacts): void };
}) {
  const [selection, setSelection] = useState<Selection | null>(null);
  const [packet, setPacket] = useState<Packet | null>(null);
  const [pending, setPending] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [literal, setLiteral] = useState("");
  // The selection the author asked to store, until an answer settles it. A save that lands in between asks again for the
  // same selection, so the choice is stored from the newer answer, as the whole-output list does.
  const pendingChoice = useRef<Selection | null>(null);
  const rootRef = useRef<HTMLDivElement>(null);
  const literalGuidanceId = useId();
  const literalGuidanceRef = useRef<HTMLParagraphElement>(null);
  const latest = useRef({ host, target, current, onSelect, onRefusal, onRefresh });
  latest.current = { host, target, current, onSelect, onRefusal, onRefresh };
  const expressionRef = useRef(expression); expressionRef.current = expression;
  const expressionType = expression?.type;
  // Owner decision (17 Nov): like the native chooser, expression insertion browses members only where the server
  // enables member reads. Otherwise every source inserts its whole value; the author can still write member access.
  const listedMemberReads = !expressionType || result.memberReadsEnabled === true;
  // Only a binding's member path reaches the host's path split; expression insertion reads the whole value and selects the
  // member in the expression, which is the host's own guidance, so it keeps every literal name.
  const plainMemberNames = host.plainMemberNames === true && !expression?.type;
  const labels = { expressionType, plainMemberNames, describeActivity: host.describeActivity, describeScope: (scope: string) => host.describeActivity(scope)?.label ?? null };
  const families = groupActivityDataSources(result, labels);

  const { documentRevision, baseRevision, requestSources, ownerContext } = host;
  const { nodeId, inputKey } = target;
  useEffect(() => {
    if (!selection) { setPacket(null); setError(null); setPending(false); return; }
    const controller = new AbortController();
    const revision = documentRevision;
    const base = baseRevision;
    setPending(true);
    setError(null);
    requestSources({ nodeId, inputKey }, controller.signal, 0, {
      ...(expressionType ? { expressionType, parameterSource: selection.parameterSource, expectedSnapshotHash: selection.snapshotHash } : { source: selection.source }),
      memberPath: selection.path, ...(listedMemberReads ? { includeMemberShapes: true } : {})
    }).then(answer => {
      if (controller.signal.aborted) return;
      const now = latest.current;
      if (now.host.ownerContext !== ownerContext || now.host.documentRevision !== revision || now.host.baseRevision !== base || now.target.nodeId !== nodeId || now.target.inputKey !== inputKey) return;
      setPending(false);
      const chosen = pendingChoice.current === selection;
      pendingChoice.current = null;
      if (answer.state !== "supported" && answer.state !== "empty") {
        setPacket(null);
        if (answer.state !== "invalid") { now.onRefusal(answer); return; }
        if (expressionType && selection.path.length > 0 && answer.findings?.some(finding => finding.type === "ActivityData/UnsupportedMemberBinding")) {
          // The server refuses an expression member path while member reads are off (#4754). Treat it as withdrawn
          // member reads: go back to the sources before the one refresh, so the stale path is never asked again.
          setSelection(null); now.onRefresh(); return;
        }
        setError(answer.findings?.map(describeActivityDataMemberFinding).join(" ") || "This source cannot be used here.");
        return;
      }
      if (expressionType && selection.path.length > 0 && answer.memberReadsEnabled !== true) {
        // Member reads were withdrawn: drop the member path and go back to the sources before the one refresh, so the
        // refreshed listing never re-asks for the stale path.
        setPacket(null); setSelection(null); now.onRefresh(); return;
      }
      if (expressionType ? answer.expressionParametersEnabled !== true || answer.expressionType !== expressionType
        : answer.memberReadsEnabled !== true) { setPacket(null); now.onRefresh(); return; }
      const offered = answer.sources.length === 1 ? answer.sources[0] : undefined;
      if (!offered || answer.documentRevision !== revision || answer.baseRevision !== base ||
        selection.sourceId && offered.id !== selection.sourceId || (expressionType
          ? !selection.parameterSource || !matchesParameterOffer(selection.parameterSource, selection.path, offered)
          : offered.binding && (!selection.source || !(selection.path.length ? matchesMemberOffer(selection.source, selection.path, offered.binding) : sameWholeSource(selection.source, offered.binding))))) {
        setPacket(null); setError("The source changed while loading. Go back and choose it again."); return;
      }
      const next = { selection, result: answer, source: offered };
      setPacket(next);
      const model = activityDataMemberBrowser(answer, offered.id, selection.path, { expressionType, describeActivity: now.host.describeActivity });
      // The listing is still being refreshed: its answer asks for this selection again.
      if (chosen && !now.current) { pendingChoice.current = selection; return; }
      if (chosen && !model.reason) {
        if (expressionType && offered.parameterSource) expressionRef.current?.onSelect(answer, offered);
        else if (offered.binding) now.onSelect(offered.binding);
      }
    }, () => {
      if (!controller.signal.aborted) { pendingChoice.current = null; setPending(false); setPacket(null); setError("Studio couldn't load the members. Try again."); }
    });
    return () => controller.abort();
  }, [selection, documentRevision, baseRevision, requestSources, nodeId, inputKey, result, expressionType, ownerContext, listedMemberReads]);

  const focusedPath = useRef("");
  useLayoutEffect(() => {
    if (pending || selection && !packet) return;
    // Focus that moves after this view commits and before the frame runs was moved by the author.
    const committedFocus = rootRef.current?.ownerDocument.activeElement ?? null;
    const frame = requestAnimationFrame(() => {
      const panel = rootRef.current;
      if (!panel) return;
      const pathKey = packet ? JSON.stringify([packet.source.id, packet.selection.path]) : "sources";
      // Source rows and detail-view controls can receive explicit focus before this deferred frame runs.
      // Keep that choice so Enter cannot be redirected to another control while the view settles.
      const active = panel.ownerDocument.activeElement;
      if (panel.contains(active) && (pathKey === "sources" || focusedPath.current === pathKey || active !== committedFocus)) {
        focusedPath.current = pathKey;
        return;
      }
      focusedPath.current = pathKey;
      (panel.querySelector<HTMLElement>("[role='option']:not([aria-disabled='true'])") ?? panel.querySelector<HTMLElement>("input:not(:disabled)") ?? panel.querySelector<HTMLElement>("button:not(:disabled)"))?.focus();
    });
    return () => cancelAnimationFrame(frame);
  }, [packet, pending, selection]);

  const open = (source: ActivityDataBinding | undefined, sourceId: string | undefined, label: string, path: string[], choose = false,
    parameterSource?: ActivityDataParameterSource, snapshotHash?: string) => {
    setLiteral("");
    const next = { source, sourceId, label, path, parameterSource, snapshotHash };
    pendingChoice.current = choose ? next : null;
    setSelection(next);
  };
  const ready = packet && !pending && current && !refreshing && packet.result.documentRevision === host.documentRevision;
  const shown = packet?.selection ?? selection;
  // Members are browsable only while both the listing and the focused answer enable member reads.
  const memberNavigation = listedMemberReads && (!expressionType || !packet || packet.result.memberReadsEnabled === true);
  const model = packet ? activityDataMemberBrowser(memberNavigation ? packet.result : { ...packet.result, memberReadsEnabled: false },
    packet.source.id, packet.selection.path, labels) : null;
  // A host that splits member paths on '.' cannot name a dotted member; an empty name just leaves the button off (#6692).
  const literalRefused = plainMemberNames && literal.includes(".");
  const literalPath = shown && (!plainMemberNames || isPlainMemberName(literal)) ? appendActivityDataMember(shown.path, literal) : null;
  // The chooser scrolls inside its popover; keep the reason in view next to the input it explains.
  useEffect(() => { if (literalRefused) literalGuidanceRef.current?.scrollIntoView?.({ block: "nearest" }); }, [literalRefused]);
  const canonicalRoot = packet?.selection.path.length === 0 && packet.source.binding ? packet.source.binding : selection?.source;
  const canonicalParameter = packet?.source.parameterSource ?? selection?.parameterSource;
  const selectedId = packet?.source.id ?? selection?.sourceId;
  const changePath = (path: string[], choose = false) => {
    // Moving away cancels a choice even while a newer draft revision keeps this view from moving yet.
    if (!choose) pendingChoice.current = null;
    if (path.length > 0 && !memberNavigation) return;
    if ((canonicalRoot || expressionType && canonicalParameter) && shown && current)
      open(canonicalRoot, selectedId, shown.label, path, choose, canonicalParameter ?? undefined, packet?.result.snapshotHash ?? selection?.snapshotHash);
  };

  return <div ref={rootRef} className="wf-data-members" aria-busy={pending || refreshing || undefined}>
    {result.target?.type ? <p className="wf-data-chooser-note">Input type: {activityDataTypeLabel(result.target.type)}</p> : null}
    {shown ? <>
      <div className="wf-data-member-heading">
        <StudioButton type="button" size="sm" onClick={() => memberNavigation && (selection?.path ?? shown.path).length ? changePath((selection?.path ?? shown.path).slice(0, -1)) : setSelection(null)}>Back</StudioButton>
        <strong>{shown.label}</strong>
      </div>
      {memberNavigation ? <nav aria-label="Member path" className="wf-data-member-path">
        {activityDataBreadcrumbs(shown.path).map(crumb => <StudioButton key={crumb.key} type="button"
          aria-current={crumb.memberPath.length === shown.path.length ? "location" : undefined}
          disabled={!current || pending} onClick={() => changePath(crumb.memberPath)}>{crumb.label}</StudioButton>)}
      </nav> : null}
      <StudioButton type="button" className="wf-data-member-use" disabled={!ready || !!model?.reason || !(expressionType ? packet?.source.parameterSource : packet?.source.binding)}
        onClick={() => changePath(shown.path, true)}>{shown.path.length ? "Use this value" : "Use whole value"}</StudioButton>
      {model?.typeLabel ? <p className="wf-data-chooser-note">{model.typeLabel}{model.typeKnowledge === "deferred" ? " · Checked when the workflow runs" : ""}</p> : null}
      {error ? <div className="wf-data-chooser-notice" role="alert"><span>{error}</span>
        <StudioButton type="button" onClick={() => selection && setSelection({ ...selection })}>Retry</StudioButton></div> : null}
      {!packet && pending ? <SkeletonRows rows={3} label="Loading members" /> : null}
      {model ? <>
        {model.information ? <p className="wf-data-chooser-note" role={model.reason ? "status" : undefined}>{model.information}</p> : null}
        {model.members.length ? <div className="wf-data-chooser-list" role="listbox" aria-label="Members">
          {model.members.map(member => <StudioButton key={member.key} type="button" role="option" aria-selected={false} tabIndex={-1}
            aria-disabled={!ready || !!member.unavailableReason || undefined} className="wf-data-chooser-option" onKeyDown={activateOption} onClick={() => {
              if (ready && !member.unavailableReason) changePath(member.memberPath, member.shape.kind === "scalar" || member.shape.kind === "collection");
            }}>
            <span className="wf-data-chooser-option-label">{member.serializedName === "" ? '"" (empty name)' : member.serializedName}</span>
            <span className="wf-data-chooser-option-type" title={activityDataTypeLabel(member.shape.type) ?? undefined}>{activityDataTypeLabel(member.shape.type)}</span>
            {member.unavailableReason ? <small>{member.unavailableReason}</small>
              : member.shape.kind === "scalar" || member.shape.kind === "collection" ? null : <ChevronRight size={12} aria-hidden="true" />}
          </StudioButton>)}
        </div> : null}
        {model.allowLiteral ? <div className="wf-data-member-literal">
          <StudioField label="Member name"><input aria-label="Member name" value={literal} disabled={!ready}
            aria-invalid={literalRefused || undefined} aria-describedby={literalRefused ? literalGuidanceId : undefined}
            onChange={event => setLiteral(event.target.value)} onKeyDown={event => {
              if (event.key === "Enter") { event.preventDefault(); if (ready && literalPath) changePath(literalPath); }
            }} /></StudioField>
          {literalRefused ? <p ref={literalGuidanceRef} id={literalGuidanceId} className="wf-data-chooser-note" role="status">{plainMemberNameGuidance}</p> : null}
          <StudioButton type="button" disabled={!ready || !literalPath}
            onClick={() => { if (literalPath) changePath(literalPath); }}>
            {literal === "" && !plainMemberNames ? "Open empty member" : "Open member"}
          </StudioButton>
        </div> : null}
      </> : null}
    </> : <>
      {families.map(family => <div key={family.family} className="wf-data-chooser-group" role="group" aria-label={family.label}>
        <div className="wf-data-chooser-group-label">{family.label}</div>
        <div role="listbox" aria-label={family.label}>
          {family.options.map(option => <StudioButton key={option.source.id} type="button" role="option" aria-selected={false} tabIndex={-1}
            className="wf-data-chooser-option" aria-disabled={!!option.unavailableReason || !current || undefined} onKeyDown={activateOption}
            onClick={() => {
              if (!current || option.unavailableReason || !(expressionType ? option.source.parameterSource : option.source.binding)) return;
              open(option.source.binding ?? undefined, option.source.id, option.label, [],
                !memberNavigation || option.source.shape?.kind === "scalar" || option.source.shape?.kind === "collection", option.source.parameterSource ?? undefined, result.snapshotHash ?? undefined);
            }}>
            <span className="wf-data-chooser-option-label">{option.label}{option.disambiguation ? ` · ${option.disambiguation}` : ""}{option.shadowed ? " (outer scope)" : ""}</span>
            <span className="wf-data-chooser-option-type" title={option.typeLabel ?? undefined}>{option.typeLabel}</span>
            {option.unavailableReason ? <small>{option.unavailableReason}</small> : memberNavigation ? <ChevronRight size={12} aria-hidden="true" /> : null}
          </StudioButton>)}
        </div>
      </div>)}
      {families.length === 0 ? <p className="wf-data-chooser-note">No earlier data is available for this input.</p> : null}
      {result.hasMoreSources ? <p className="wf-data-chooser-note">More sources exist than this browser can show.</p> : null}
    </>}
    {pending || refreshing ? <p className="wf-data-chooser-note" role="status">Updating for your latest changes…</p> : null}
  </div>;
}

function sameWholeSource(requested: ActivityDataBinding, offered: ActivityDataBinding) {
  if (requested.expressionType !== offered.expressionType || !requested.value || !offered.value || typeof requested.value !== "object" || typeof offered.value !== "object") return false;
  const a = requested.value as Record<string, unknown>, b = offered.value as Record<string, unknown>;
  switch (requested.expressionType) {
    case "ActivityResult": return a.producerNodeId === b.producerNodeId && a.projectionKey === b.projectionKey && (a.producerScopeId ?? null) === (b.producerScopeId ?? null) && (a.isOptional === true) === (b.isOptional === true);
    case "Variable": return a.referenceKey === b.referenceKey && a.declaringScopeId === b.declaringScopeId;
    case "Input": return a.referenceKey === b.referenceKey;
    case "WorkflowRequest": return a.memberKey === b.memberKey && (a.path ?? null) === (b.path ?? null);
    default: return false;
  }
}

function activateOption(event: import("react").KeyboardEvent<HTMLButtonElement>) {
  if (event.key === "Enter" || event.key === " ") { event.preventDefault(); event.currentTarget.click(); }
}
