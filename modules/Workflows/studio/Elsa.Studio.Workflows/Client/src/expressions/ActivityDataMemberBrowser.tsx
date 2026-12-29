import { useEffect, useId, useLayoutEffect, useRef, useState } from "react";
import { ChevronLeft, ChevronRight } from "lucide-react";
import { SkeletonRows, StudioButton, StudioField, StudioSearchInput } from "@elsa-workflows/studio-ui";
import { matchesMemberOffer, matchesParameterOffer, type ActivityDataParameterSource, type ActivityDataBinding, type ActivityDataContextResult, type ActivityDataSourceFacts, type ActivityDataTarget } from "./activityDataSelectionApi";
import type { ActivityDataSelectionHost } from "./activityDataSelection";
import { activityDataBreadcrumbs, activityDataMemberBrowser, activityDataTypeLabel, appendActivityDataMember,
  describeActivityDataMemberFinding, groupActivityDataSources, isPlainMemberName, isSameActivityDataType, plainMemberNameGuidance, withDisambiguation } from "./activityDataPickerModel";

interface Selection {
  source?: ActivityDataBinding;
  parameterSource?: ActivityDataParameterSource;
  sourceId?: string;
  label: string;
  path: string[];
  /** Set for a value the author chose to use: the view they chose it from, null for the list of sources. */
  chosenFrom?: Selection | null;
}
type Packet = { selection: Selection; result: ActivityDataContextResult; source: ActivityDataSourceFacts };

/** A shorter list is read at a glance. */
const searchThreshold = 8;

/** The member-enabled branch of the source browser. Navigation is transient; only a fresh server offer commits. */
export function ActivityDataMemberBrowser({ host, target, result, current, docked, refreshing, onSelect, onRefusal, onRefresh, expression }: {
  host: ActivityDataSelectionHost; target: ActivityDataTarget; result: ActivityDataContextResult; current: boolean;
  /** Beside an editor: the focus stays there until the user goes to the data, and the data stays after an insertion. */
  docked: boolean;
  refreshing: boolean; onSelect(binding: ActivityDataBinding): void;
  onRefusal(result: ActivityDataContextResult): void; onRefresh(): void;
  expression?: { type: string; onSelect(result: ActivityDataContextResult, source: ActivityDataSourceFacts): void };
}) {
  const [selection, setSelection] = useState<Selection | null>(null);
  const [packet, setPacket] = useState<Packet | null>(null);
  const [pending, setPending] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [literal, setLiteral] = useState("");
  const [search, setSearch] = useState("");
  // The selection the author asked to store, until an answer settles it.
  const pendingChoice = useRef<Selection | null>(null);
  const rootRef = useRef<HTMLDivElement>(null);
  const literalGuidanceId = useId();
  const literalGuidanceRef = useRef<HTMLParagraphElement>(null);
  const latest = useRef({ host, target, onSelect, onRefusal, onRefresh });
  latest.current = { host, target, onSelect, onRefusal, onRefresh };
  const expressionRef = useRef(expression); expressionRef.current = expression;
  const expressionType = expression?.type;
  // Owner decision (17 Nov): like the native chooser, expression insertion browses members only where the server
  // enables member reads. Otherwise every source inserts its whole value; the author can still write member access.
  const listedMemberReads = !expressionType || result.memberReadsEnabled === true;
  // Only a binding's member path reaches the host's path split; expression insertion reads the whole value and selects the
  // member in the expression, which is the host's own guidance, so it keeps every literal name.
  const plainMemberNames = host.plainMemberNames === true && !expression?.type;
  const labels = { expressionType, plainMemberNames, describeActivity: host.describeActivity, describeScope: (scope: string) => host.describeActivity(scope)?.label ?? null };
  const allGroups = groupActivityDataSources(result, labels);
  const wanted = search.trim().toLowerCase();
  const groups = wanted ? allGroups.map(group => ({ ...group, options: group.options.filter(option => option.label.toLowerCase().includes(wanted)) }))
    .filter(group => group.options.length > 0) : allGroups;
  const searchable = allGroups.length > 0 && (docked || allGroups.reduce((count, group) => count + group.options.length, 0) > searchThreshold);

  const { documentRevision, baseRevision, requestSources, ownerContext } = host;
  const { nodeId, inputKey } = target;
  useEffect(() => {
    if (!selection) { setPacket(null); setError(null); setPending(false); return; }
    const controller = new AbortController();
    const revision = documentRevision;
    const base = baseRevision;
    setPending(true);
    setError(null);
    // The server refuses a question about an older listing. The refreshed listing asks for this selection, so a choice made
    // while a save lands is stored from the newer answer, as the whole-output list does.
    if (!current) return;
    requestSources({ nodeId, inputKey }, controller.signal, 0, {
      ...(expressionType ? { expressionType, parameterSource: selection.parameterSource, expectedSnapshotHash: result.snapshotHash ?? undefined } : { source: selection.source }),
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
      const model = activityDataMemberBrowser(answer, offered.id, selection.path, { expressionType, describeActivity: now.host.describeActivity });
      if (chosen && !model.reason) {
        if (expressionType && offered.parameterSource) expressionRef.current?.onSelect(answer, offered);
        else if (offered.binding) now.onSelect(offered.binding);
        if (docked) { setSelection(selection.chosenFrom ?? null); return; }
      }
      setPacket({ selection, result: answer, source: offered });
    }, () => {
      if (!controller.signal.aborted) { pendingChoice.current = null; setPending(false); setPacket(null); setError("Studio couldn't load the members. Try again."); }
    });
    return () => controller.abort();
  }, [selection, documentRevision, baseRevision, requestSources, nodeId, inputKey, result, current, expressionType, ownerContext, listedMemberReads, docked]);

  // Beside an editor the author can go on typing. A choice that still waits would then land where they are typing by now.
  const chosenRevision = useRef(documentRevision);
  useLayoutEffect(() => {
    if (chosenRevision.current === documentRevision) return;
    chosenRevision.current = documentRevision;
    if (!docked || !pendingChoice.current) return;
    setSelection(pendingChoice.current.chosenFrom ?? null);
    pendingChoice.current = null;
  }, [docked, documentRevision]);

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
      if (docked && active !== panel.ownerDocument.body && active !== panel.closest(".wf-data-chooser-panel") && !panel.contains(active)) return;
      if (panel.contains(active) && (pathKey === "sources" || focusedPath.current === pathKey || active !== committedFocus)) {
        focusedPath.current = pathKey;
        return;
      }
      focusedPath.current = pathKey;
      (panel.querySelector<HTMLElement>("[role='option']:not([aria-disabled='true'])") ?? panel.querySelector<HTMLElement>("input:not(:disabled)") ?? panel.querySelector<HTMLElement>("button:not(:disabled)"))?.focus();
    });
    return () => cancelAnimationFrame(frame);
  }, [docked, packet, pending, selection]);

  // The row that opened this source, or the Retry button, is gone. Until the members are here, the focus waits on Back.
  useLayoutEffect(() => {
    const panel = rootRef.current;
    if (selection && !packet && panel?.ownerDocument.activeElement === panel?.ownerDocument.body) panel?.querySelector("button")?.focus();
  }, [error, packet, selection]);

  const open = (source: ActivityDataBinding | undefined, sourceId: string | undefined, label: string, path: string[], choose = false,
    parameterSource?: ActivityDataParameterSource) => {
    setLiteral("");
    const next: Selection = { source, sourceId, label, path, parameterSource };
    // Another choice before the first one is answered replaces it.
    if (choose) next.chosenFrom = pendingChoice.current ? pendingChoice.current.chosenFrom : selection;
    pendingChoice.current = choose ? next : null;
    setSelection(next);
  };
  // Beside an editor the view stays while a choice is on its way into the code.
  const choosing = docked && pending && selection?.chosenFrom !== undefined;
  const shown = packet?.selection ?? (choosing ? selection.chosenFrom : selection);
  // Members are browsable only while both the listing and the focused answer enable member reads.
  const memberNavigation = listedMemberReads && (!expressionType || !packet || packet.result.memberReadsEnabled === true);
  const model = packet ? activityDataMemberBrowser(memberNavigation ? packet.result : { ...packet.result, memberReadsEnabled: false },
    packet.source.id, packet.selection.path, labels) : null;
  // A host that splits member paths on '.' cannot name a dotted member; an empty name just leaves the button off (#6692).
  const literalRefused = plainMemberNames && literal.includes(".");
  // Opening a member empties the field while the old view is still shown, so a second Enter would open the empty name there.
  const literalPath = packet && packet.selection === selection && (!plainMemberNames || isPlainMemberName(literal))
    ? appendActivityDataMember(packet.selection.path, literal) : null;
  // The chooser scrolls inside its popover; keep the reason in view next to the input it explains.
  useEffect(() => { if (literalRefused) literalGuidanceRef.current?.scrollIntoView?.({ block: "nearest" }); }, [literalRefused]);
  const canonicalRoot = packet?.selection.path.length === 0 && packet.source.binding ? packet.source.binding : selection?.source;
  const canonicalParameter = packet?.source.parameterSource ?? selection?.parameterSource;
  const selectedId = packet?.source.id ?? selection?.sourceId;
  const changePath = (path: string[], choose = false) => {
    if (path.length > 0 && !memberNavigation) return;
    if ((canonicalRoot || expressionType && canonicalParameter) && shown)
      open(canonicalRoot, selectedId, shown.label, path, choose, canonicalParameter ?? undefined);
  };

  const goBack = () => {
    // Beside an editor a waiting choice is a step ahead of the view that is shown.
    const path = (docked && pendingChoice.current ? shown : selection ?? shown)?.path ?? [];
    if (memberNavigation && path.length) { changePath(path.slice(0, -1)); return; }
    pendingChoice.current = null;
    setSelection(null);
  };

  return <div ref={rootRef} className="wf-data-members" aria-busy={pending || refreshing || undefined}>
    {shown ? <>
      <div className="wf-data-member-heading">
        <StudioButton type="button" size="sm" variant="ghost" onClick={goBack}><ChevronLeft size={14} aria-hidden="true" />Back</StudioButton>
        <strong>{shown.label}</strong>
      </div>
      {memberNavigation && shown.path.length ? <nav aria-label="Member path" className="wf-data-member-path">
        {activityDataBreadcrumbs(shown.path).map(crumb => <StudioButton key={crumb.key} type="button" size="sm" variant="ghost"
          aria-current={crumb.memberPath.length === shown.path.length ? "location" : undefined}
          onClick={() => changePath(crumb.memberPath)}>{crumb.label}</StudioButton>)}
      </nav> : null}
      <div className="wf-data-member-choice">
        <StudioButton type="button" size="sm" variant={!expressionType && isSameActivityDataType(packet?.source.type, result.target?.type) ? "primary" : "default"}
          className="wf-data-member-use" disabled={!!model?.reason || !(expressionType ? packet?.source.parameterSource : packet?.source.binding)}
          onClick={() => changePath(shown.path, true)}>{shown.path.length ? "Use this value" : "Use whole value"}</StudioButton>
        {model?.typeLabel ? <span className="wf-data-chooser-option-type" title={model.typeLabel}>{model.typeLabel}</span> : null}
      </div>
      {model?.typeLabel && model.typeKnowledge === "deferred" ? <p className="wf-data-chooser-note">Checked when the workflow runs.</p> : null}
      {error ? <div className="wf-data-chooser-notice" role="alert"><span>{error}</span>
        <StudioButton type="button" size="sm" onClick={() => selection && setSelection({ ...selection })}>Retry</StudioButton></div> : null}
      {!packet && pending ? <SkeletonRows rows={3} label="Loading members" /> : null}
      {model ? <>
        {model.information ? <p className="wf-data-chooser-note" role={model.reason ? "status" : undefined}>{model.information}</p> : null}
        {model.members.length ? <div className="wf-data-chooser-group">
          <div className="wf-data-chooser-group-label">Or choose a part of it</div>
          <div role="listbox" aria-label="Members">
            {model.members.map((member, index) => <StudioButton key={member.key} type="button" role="option" aria-selected={false} tabIndex={docked && index === 0 ? 0 : -1}
              aria-disabled={!!member.unavailableReason || undefined} className="wf-data-chooser-option" onKeyDown={activateOption} onClick={() => {
                if (!member.unavailableReason) changePath(member.memberPath, !member.hasParts);
              }}>
              <span className="wf-data-chooser-option-label">{member.serializedName === "" ? '"" (empty name)' : member.serializedName}</span>
              <span className="wf-data-chooser-option-type" title={activityDataTypeLabel(member.shape.type) ?? undefined}>{activityDataTypeLabel(member.shape.type)}</span>
              {member.unavailableReason ? <small>{member.unavailableReason}</small>
                : member.hasParts ? <ChevronRight size={12} aria-hidden="true" /> : null}
            </StudioButton>)}
          </div>
        </div> : null}
        {model.allowLiteral ? <div className="wf-data-member-literal">
          <StudioField label="Member name"><input aria-label="Member name" value={literal}
            aria-invalid={literalRefused || undefined} aria-describedby={literalRefused ? literalGuidanceId : undefined}
            onChange={event => setLiteral(event.target.value)} onKeyDown={event => {
              if (event.key === "Enter") { event.preventDefault(); if (literalPath) changePath(literalPath); }
            }} /></StudioField>
          {literalRefused ? <p ref={literalGuidanceRef} id={literalGuidanceId} className="wf-data-chooser-note" role="status">{plainMemberNameGuidance}</p> : null}
          <StudioButton type="button" size="sm" disabled={!literalPath}
            onClick={() => { if (literalPath) changePath(literalPath); }}>
            {literal === "" && !plainMemberNames ? "Open empty member" : "Open member"}
          </StudioButton>
        </div> : null}
      </> : null}
    </> : <>
      {searchable ? <StudioSearchInput aria-label="Search data" placeholder="Search data" value={search} onChange={event => setSearch(event.target.value)} /> : null}
      {groups.map(group => <div key={group.key} className="wf-data-chooser-group" role="group" aria-label={group.label}>
        <div className="wf-data-chooser-group-label">{group.label}</div>
        <div role="listbox" aria-label={group.label}>
          {group.options.map((option, index) => <StudioButton key={option.source.id} type="button" role="option" aria-selected={false} tabIndex={docked && index === 0 ? 0 : -1}
            className="wf-data-chooser-option" aria-disabled={!!option.unavailableReason || undefined} onKeyDown={activateOption}
            onClick={() => {
              if (option.unavailableReason || !(expressionType ? option.source.parameterSource : option.source.binding)) return;
              open(option.source.binding ?? undefined, option.source.id, option.label, [],
                !memberNavigation || !option.hasParts, option.source.parameterSource ?? undefined);
            }}>
            <span className="wf-data-chooser-option-label">{option.source.activityResultSource ? option.name : withDisambiguation(option.name, option)}{option.shadowed ? " (outer scope)" : ""}</span>
            {group.key === "same-type"
              ? <span className="wf-data-chooser-option-type">{option.source.activityResultSource ? withDisambiguation(option.origin, option) : option.origin}</span>
              : <span className="wf-data-chooser-option-type" title={option.typeLabel ?? undefined}>{option.typeLabel}</span>}
            {option.unavailableReason ? <small>{option.unavailableReason}</small> : memberNavigation && option.hasParts ? <ChevronRight size={12} aria-hidden="true" /> : null}
          </StudioButton>)}
        </div>
      </div>)}
      {groups.length === 0 ? <p className="wf-data-chooser-note">{wanted ? "No data has this name." : "No earlier data is available for this input."}</p> : null}
      {result.hasMoreSources ? <p className="wf-data-chooser-note">More sources exist than this browser can show.</p> : null}
    </>}
    {(docked ? pending && host.saving && packet?.selection !== selection : pending || refreshing) ? <p className="wf-data-chooser-note" role="status">Updating for your latest changes…</p> : null}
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
