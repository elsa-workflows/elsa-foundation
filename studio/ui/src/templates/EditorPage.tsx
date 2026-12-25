import React, { useId, useRef, useState } from "react";
import { ChevronDown, ChevronUp, CircleAlert, CircleCheck, RefreshCw } from "lucide-react";
import { formatStudioDateParts, useStudioTimeZone } from "@elsa-workflows/studio-sdk";
import { OverflowMenu } from "../disclosure/OverflowMenu";
import type { OverflowMenuItem } from "../disclosure/types";
import { SkeletonRows, StudioAlert } from "../feedback/FeedbackStates";
import { StudioButton } from "../forms/Button";
import { StudioPage, StudioResultState } from "../layout/Page";
import { StudioTabPanel, StudioTabs } from "../layout/Tabs";
import { useFocusAfterLoad } from "./useFocusAfterLoad";
import { useFocusOnOpen } from "./useFocusOnOpen";
import "./EditorPage.css";

/** What happened to the user's last changes. The page words it, and offers the way on when they are not saved. */
export type StudioEditorSaveState =
  | { state: "saving" }
  | { state: "saved"; at?: string }
  /** Nothing saves these changes by itself. Leave out `onSave` when they can't be saved yet. */
  | { state: "unsaved"; onSave?(): void }
  /** `message` says why, in words for the user. */
  | { state: "failed"; message: string; onRetry(): void }
  /** Someone else saved the item since it was opened. */
  | { state: "conflict"; onReload(): void };

/** Something the user has to correct before the primary action can run. */
export interface StudioEditorIssue {
  id: string;
  message: string;
  /** Brings the user to the place of the problem. */
  onSelect(): void;
}

export interface StudioEditorView {
  id: string;
  label: string;
  /** Mounted when the user first opens the view, and kept while another view is open. */
  content: React.ReactNode;
}

export interface StudioEditorPageProps {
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
  /** Publishes or finishes the item. While there are issues it shows those instead. */
  primaryAction?: {
    label: string;
    busyLabel: string;
    busy: boolean;
    /** Why the action can't run now, such as "There are no changes to publish." */
    disabledReason?: string;
    onAction(): void;
  };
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
}

/**
 * A full-height page for building one item, such as a form. The caller supplies the views and the state; the page owns
 * the title row, the save status, the tabs, the list of issues, and the loading and error states.
 */
export function StudioEditorPage({
  title, subject, breadcrumbs, status, live, save, primaryAction, menu = [], loading = false, error, onRetry, notice, views = [], activeView, onSelectView, issues
}: StudioEditorPageProps) {
  const titleId = useId();
  const tabsId = useId();
  const pageRef = useFocusOnOpen();
  const { retryRef, resultsRef, onFocus, keepFocus } = useFocusAfterLoad(loading);
  const [visited, setVisited] = useState<ReadonlySet<string | undefined>>(new Set([activeView]));
  if (!visited.has(activeView)) setVisited(new Set([...visited, activeView]));
  const [issuesOpen, setIssuesOpen] = useState(false);
  // The next problem must not open the list by itself.
  if (issuesOpen && !issues?.length) setIssuesOpen(false);
  const issueList = useRef<HTMLUListElement>(null);
  const failure = `The ${subject} could not be loaded`;

  const disabledReason = issues?.length ? undefined : primaryAction?.disabledReason;

  const runPrimaryAction = () => {
    if (!primaryAction || primaryAction.busy || disabledReason) return;
    if (!issues?.length) { primaryAction.onAction(); return; }
    setIssuesOpen(true);
    requestAnimationFrame(() => issueList.current?.querySelector("button")?.focus());
  };

  return <StudioPage ref={pageRef} tabIndex={-1} onFocus={onFocus} className="studio-editor-page studio-authoring-workspace" aria-labelledby={titleId}>
    {breadcrumbs}
    <header className="studio-editor-header">
      <h2 id={titleId} title={title}>{title}</h2>
      <div className="studio-editor-state">
        {status}
        {live ? <span>{live}</span> : null}
        {save ? <SaveStatus save={save} /> : null}
      </div>
      <div className="studio-page-actions">
        {save?.state === "unsaved" && save.onSave ? <StudioButton onClick={save.onSave}>Save</StudioButton> : null}
        {primaryAction ? <StudioButton variant="primary" aria-disabled={primaryAction.busy || Boolean(disabledReason)} aria-description={disabledReason} title={disabledReason} onClick={runPrimaryAction}>
          {primaryAction.busy ? primaryAction.busyLabel : primaryAction.label}
        </StudioButton> : null}
        {menu.length ? <OverflowMenu items={menu} ariaLabel={`More ${subject} actions`} /> : null}
      </div>
    </header>
    {error ? <StudioResultState tone="danger" title={failure} description={error}
      actions={onRetry ? <StudioButton ref={retryRef} onClick={() => { keepFocus(); onRetry(); }}><RefreshCw size={16} aria-hidden="true" />Try again</StudioButton> : undefined} />
      : loading ? <SkeletonRows label={`Loading ${subject}`} /> : <div ref={resultsRef} className="studio-editor-body" tabIndex={-1}>
        <StudioTabs tabs={views.map(({ id, label }) => ({ id, label }))} activeTab={activeView ?? ""} onSelect={id => onSelectView?.(id)}
          ariaLabel={`${title} views`} baseId={tabsId} compact />
        {/* Below the tabs, so that a message that appears doesn't move a tab away under the pointer. */}
        {save?.state === "failed" ? <StudioAlert tone="danger"><div className="studio-page-alert">
          <span>Your changes could not be saved. {save.message}</span><StudioButton onClick={save.onRetry}>Try again</StudioButton>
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
            {issuesOpen ? <ul ref={issueList} aria-label="Issues">
              {issues.map(issue => <li key={issue.id}><button type="button" onClick={issue.onSelect}>{issue.message}</button></li>)}
            </ul> : null}
            <button type="button" aria-expanded={issuesOpen} data-tone="danger" onClick={() => setIssuesOpen(open => !open)}>
              <CircleAlert size={16} aria-hidden="true" />{issues.length} {issues.length === 1 ? "issue" : "issues"}
              {issuesOpen ? <ChevronDown size={16} aria-hidden="true" /> : <ChevronUp size={16} aria-hidden="true" />}
            </button>
          </> : <span data-tone="success"><CircleCheck size={16} aria-hidden="true" />No issues</span>}
        </footer> : null}
      </div>}
  </StudioPage>;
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
