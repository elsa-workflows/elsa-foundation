import React, { createContext, useCallback, useContext, useEffect, useId, useImperativeHandle, useLayoutEffect, useRef, useState } from "react";
import { ChevronDown, ChevronUp, CircleAlert, CircleCheck, Redo2, RefreshCw, TriangleAlert, Undo2 } from "lucide-react";
import { formatStudioDateParts, useStudioTimeZone } from "@elsa-workflows/studio-sdk";
import { OverflowMenu, StudioSplitButton } from "../disclosure/OverflowMenu";
import type { OverflowMenuItem } from "../disclosure/types";
import { SkeletonRows, StudioAlert } from "../feedback/FeedbackStates";
import { StudioButton, StudioIconButton } from "../forms/Button";
import { StudioPage, StudioResultState } from "../layout/Page";
import { studioPhoneWorkbenchMaximumWidth } from "../layout/SidePanelLayout";
import { StudioTabPanel, StudioTabs } from "../layout/Tabs";
import { useFocusAfterLoad } from "./useFocusAfterLoad";
import { useFocusOnOpen } from "./useFocusOnOpen";
import { useVisited } from "./useVisited";
import "./EditorPage.css";

/** Optional host hook notified while a `StudioEditorPage` is mounted so the shell can auto-collapse docked secondary navigation. */
export const StudioEditorSurfaceContext = createContext<(() => () => void) | null>(null);

/** What happened to the user's last changes. The page words it, and offers the way on when they are not saved. */
export type StudioEditorSaveState =
  | { state: "saving" }
  | { state: "saved"; at?: string }
  /** Nothing saves these changes by itself. Leave out `onSave` when they can't be saved yet. */
  | { state: "unsaved"; onSave?(): void }
  /** `message` says why, in words for the user. `detail` follows below it, such as a trace id to pass on to support. Leave out `onRetry` when a save can't start now. */
  | { state: "failed"; message: string; detail?: React.ReactNode; onRetry?(): void }
  /** Someone else saved the item since it was opened. */
  | { state: "conflict"; onReload(): void };

/** A problem in the item. The primary action can't run until every error is corrected. */
export interface StudioEditorIssue {
  id: string;
  message: string;
  /** Without a tone it is an error. A warning is listed after the errors and does not stop the primary action. */
  tone?: "warning";
  /** Where the problem is and what to try, in a line below the message. */
  detail?: string;
  /** Brings the user to the place of the problem. Leave it out when there is no such place. */
  onSelect?(): void;
  /** Corrects the problem at once, such as "Set as start". */
  fix?: { label: string; onFix(): void };
}

export interface StudioEditorPageHandle {
  /** Opens the list of issues and moves the focus to it, such as after the server refused to publish. */
  showIssues(): void;
}

export interface StudioEditorAction {
  label: string;
  /** Optional leading icon rendered inside the primary button of the action. */
  icon?: React.ReactNode;
  /** Replaces the label while the action runs. It can't be started again until then. */
  busyLabel: string;
  busy: boolean;
  /** Why the action can't run now, such as "There are no changes to publish." */
  disabledReason?: string;
  onAction(): void;
  /** Other ways to do the same, in a menu beside the button. */
  options?: OverflowMenuItem[];
}

export interface StudioEditorHistory {
  canUndo: boolean;
  canRedo: boolean;
  onUndo(): void;
  onRedo(): void;
}

export interface StudioEditorView {
  id: string;
  label: string;
  /** The number of items in the view, so that the user need not open it to see that there are none. */
  count?: number;
  /** Mounted when the user first opens the view, and kept while another view is open. */
  content: React.ReactNode;
}

export interface StudioEditorPageProps {
  ref?: React.Ref<StudioEditorPageHandle>;
  title: string;
  /** Lower-case name of what is being edited, such as "form". The page words its states with it. */
  subject: string;
  breadcrumbs?: React.ReactNode;
  /** The state of the item, beside the title. */
  status?: React.ReactNode;
  /** Which version is in use now, such as "Version 2 is live". */
  live?: React.ReactNode;
  /** Leave it out for a user who may only look. */
  save?: StudioEditorSaveState;
  /** Publishes or finishes the item. While there are errors, it and its options show the list of issues instead. */
  primaryAction?: StudioEditorAction;
  /** Tries the item out, such as "Test run". */
  secondaryAction?: StudioEditorAction;
  history?: StudioEditorHistory;
  /** The less used actions on the whole item. */
  menu?: OverflowMenuItem[];
  loading?: boolean;
  /** Why the last load failed, in words for the user. */
  error?: string | null;
  onRetry?(): void;
  /** Feedback about the last action, such as a failed publish. */
  notice?: React.ReactNode;
  views?: readonly StudioEditorView[];
  activeView?: string;
  onSelectView?(id: string): void;
  /** Everything that is wrong now. Shows the status bar, also when it is empty. */
  issues?: readonly StudioEditorIssue[];
  /** The item is being checked, so the issues can still change, or what the check waits for. The primary action stays available: the server has the last word. */
  checking?: boolean | string;
}

/**
 * A full-height page for building one item, such as a form. The caller supplies the views and the state; the page owns
 * the title row, the save status, the tabs, the list of issues, and the loading and error states.
 */
export function StudioEditorPage({
  ref, title, subject, breadcrumbs, status, live, save, primaryAction, secondaryAction, history, menu = [], loading = false, error, onRetry, notice, views = [], activeView, onSelectView, issues, checking = false
}: StudioEditorPageProps) {
  const titleId = useId();
  const tabsId = useId();
  const pageRef = useFocusOnOpen();
  const registerEditorSurface = useContext(StudioEditorSurfaceContext);
  useLayoutEffect(() => registerEditorSurface?.(), [registerEditorSurface]);
  const { retryRef, resultsRef, onFocus, keepFocus } = useFocusAfterLoad(loading);
  const visited = useVisited(activeView);
  const [issuesOpen, setIssuesOpen] = useState(false);
  // The next problem must not open the list by itself.
  if (issuesOpen && !issues?.length) setIssuesOpen(false);
  const issueList = useRef<HTMLUListElement>(null);
  const failure = `The ${subject} could not be loaded`;

  const errors = issues?.filter(issue => !issue.tone) ?? [];
  const warnings = issues?.filter(issue => issue.tone) ?? [];
  const [focusRequest, requestFocus] = useState(0);
  const showIssues = useCallback(() => {
    setIssuesOpen(true);
    requestFocus(count => count + 1);
  }, []);
  // After the list is on the page. The first issue can be one that leads nowhere.
  useEffect(() => {
    if (focusRequest) (issueList.current?.querySelector<HTMLElement>("li:first-child > button") ?? issueList.current)?.focus();
  }, [focusRequest]);
  useImperativeHandle(ref, () => ({ showIssues }), [showIssues]);
  function selectIssue(goToPlace: () => void) {
    goToPlace();
    // On a phone the list would cover most of the place that it leads to.
    if (issueList.current!.clientWidth <= studioPhoneWorkbenchMaximumWidth) setIssuesOpen(false);
  }
  const publishing = primaryAction && errors.length ? {
    ...primaryAction, disabledReason: undefined, onAction: showIssues,
    options: primaryAction.options?.map(item => "type" in item ? item : { ...item, onSelect: showIssues })
  } : primaryAction;

  const hasTools = Boolean(history || secondaryAction);
  // First in its row, so that no other button moves when it comes and goes.
  const saveButton = save?.state === "unsaved" && save.onSave ? <StudioButton onClick={save.onSave}>Save</StudioButton> : null;
  const stateParts = [
    status ? <React.Fragment key="status">{status}</React.Fragment> : null,
    live ? <span key="live" className="studio-editor-live">{live}</span> : null,
    save ? <SaveStatus key="save" save={save} /> : null
  ].filter(Boolean);

  return <StudioPage ref={pageRef} tabIndex={-1} onFocus={onFocus} className="studio-editor-page studio-authoring-workspace" aria-labelledby={titleId}>
    {breadcrumbs}
    <header className="studio-editor-header">
      <h2 id={titleId} title={title}>{title}</h2>
      <div className="studio-editor-state">
        {stateParts.map((part, index) => (
          <React.Fragment key={index}>
            {index > 0 ? <span className="studio-editor-state-sep" aria-hidden="true">·</span> : null}
            {part}
          </React.Fragment>
        ))}
      </div>
      {hasTools ? <div className="studio-editor-tools">
        {saveButton}
        {history ? <>
          <StudioIconButton aria-label="Undo" aria-disabled={!history.canUndo} onClick={() => { if (history.canUndo) history.onUndo(); }}><Undo2 size={16} aria-hidden="true" /></StudioIconButton>
          <StudioIconButton aria-label="Redo" aria-disabled={!history.canRedo} onClick={() => { if (history.canRedo) history.onRedo(); }}><Redo2 size={16} aria-hidden="true" /></StudioIconButton>
        </> : null}
        {secondaryAction ? <ActionButton action={secondaryAction} variant="default" /> : null}
      </div> : null}
      <div className="studio-page-actions">
        {hasTools ? null : saveButton}
        {publishing ? <ActionButton action={publishing} variant="primary" /> : null}
        {menu.length ? <OverflowMenu items={menu} ariaLabel={`More ${subject} actions`} /> : null}
      </div>
    </header>
    {error ? <StudioResultState tone="danger" title={failure} description={error}
      actions={onRetry ? <StudioButton ref={retryRef} onClick={() => { keepFocus(); onRetry(); }}><RefreshCw size={16} aria-hidden="true" />Try again</StudioButton> : undefined} />
      : loading ? <SkeletonRows label={`Loading ${subject}`} /> : <div ref={resultsRef} className="studio-editor-body" tabIndex={-1}>
        <StudioTabs tabs={views.map(({ id, label, count }) => ({ id, label, count }))} activeTab={activeView ?? ""} onSelect={id => onSelectView?.(id)}
          ariaLabel={`${title} views`} baseId={tabsId} compact />
        {/* Below the tabs, so that a message that appears doesn't move a tab away under the pointer. */}
        {save?.state === "failed" ? <StudioAlert tone="danger"><div className="studio-page-alert">
          <div><span>Your changes could not be saved. {save.message}</span>{save.detail}</div>{save.onRetry ? <StudioButton onClick={save.onRetry}>Try again</StudioButton> : null}
        </div></StudioAlert> : null}
        {save?.state === "conflict" ? <StudioAlert tone="danger"><div className="studio-page-alert">
          <span>Someone else changed this {subject}. Reload it to continue. Your unsaved changes will be lost.</span><StudioButton onClick={save.onReload}>Reload</StudioButton>
        </div></StudioAlert> : null}
        {notice}
        {views.map((view, index) => <StudioTabPanel key={view.id} baseId={tabsId} index={index} hidden={view.id !== activeView} className="studio-editor-view">
          {visited.has(view.id) ? view.content : null}
        </StudioTabPanel>)}
        {issues ? <footer className="studio-editor-status-bar" onKeyDown={event => {
          if (event.key !== "Escape" || !issuesOpen) return;
          setIssuesOpen(false);
          event.currentTarget.querySelector<HTMLElement>("[aria-expanded]")?.focus();
        }}>
          {issues.length ? <>
            {issuesOpen ? <ul ref={issueList} tabIndex={-1} aria-label="Issues">
              {[...errors, ...warnings].map(issue => <Issue key={issue.id} {...issue} onSelect={issue.onSelect && (() => selectIssue(issue.onSelect!))} />)}
            </ul> : null}
            <button type="button" aria-expanded={issuesOpen} data-tone={errors.length ? "danger" : "warning"} onClick={() => setIssuesOpen(open => !open)}>
              {errors.length ? <CircleAlert size={16} aria-hidden="true" /> : <TriangleAlert size={16} aria-hidden="true" />}
              {[count(errors.length, "issue"), count(warnings.length, "warning"), checking === true ? "checking…" : null].filter(Boolean).join(", ")}{typeof checking === "string" ? ` · ${checking}` : null}
              {issuesOpen ? <ChevronDown size={16} aria-hidden="true" /> : <ChevronUp size={16} aria-hidden="true" />}
            </button>
          </> : checking ? <span>{checking === true ? "Checking…" : checking}</span> : <span data-tone="success"><CircleCheck size={16} aria-hidden="true" />No issues</span>}
        </footer> : null}
      </div>}
  </StudioPage>;
}

function Issue({ message, tone, detail, onSelect, fix }: StudioEditorIssue) {
  const text = <><span>{message}</span>{detail ? <small>{detail}</small> : null}</>;
  return <li data-tone={tone ?? "danger"}>
    {onSelect ? <button type="button" onClick={onSelect}>{text}</button> : <div>{text}</div>}
    {fix ? <StudioButton size="sm" onClick={fix.onFix}>{fix.label}</StudioButton> : null}
  </li>;
}

function count(items: number, noun: string) {
  return items ? `${items} ${noun}${items === 1 ? "" : "s"}` : null;
}

function ActionButton({ action, variant }: { action: StudioEditorAction; variant: "primary" | "default" }) {
  const { busy, disabledReason, onAction, options, icon } = action;
  const label = busy ? action.busyLabel : action.label;
  const content = icon ? <>{icon}<span>{label}</span></> : label;
  if (options?.length) return <StudioSplitButton items={options} ariaLabel={`${action.label} options`}
    primaryAction={{ label: content, groupLabel: action.label, variant, busy, disabledReason, onSelect: onAction }} />;
  return <StudioButton variant={variant} aria-disabled={busy || Boolean(disabledReason)} aria-description={disabledReason} title={disabledReason}
    onClick={() => { if (!busy && !disabledReason) onAction(); }}>{content}</StudioButton>;
}

function SaveStatus({ save }: { save: StudioEditorSaveState }) {
  const preference = useStudioTimeZone();
  const savedAt = (at: string) => {
    const saved = formatStudioDateParts(new Date(at), preference);
    return <time dateTime={at} title={saved.dateTime}>{saved.date === formatStudioDateParts(new Date(), preference).date ? saved.time : saved.date}</time>;
  };
  return <span role="status" data-state={save.state}>
    {save.state === "saving" ? "Saving…" : null}
    {save.state === "saved" ? <>Saved{save.at ? <> {savedAt(save.at)}</> : null}</> : null}
    {save.state === "unsaved" ? "Unsaved changes" : null}
    {save.state === "failed" || save.state === "conflict" ? "Not saved" : null}
  </span>;
}
