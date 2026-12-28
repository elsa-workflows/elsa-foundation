import React, { useEffect, useId, useLayoutEffect, useRef, useState } from "react";
import { RefreshCw } from "lucide-react";
import { SkeletonRows, StudioAlert } from "../feedback/FeedbackStates";
import { StudioButton } from "../forms/Button";
import { StudioPage, StudioPageHeader, StudioResultState } from "../layout/Page";
import { StudioStickyActionBar } from "../layout/StickyActionBar";
import type { StudioCollectionPageProps } from "./CollectionPage";
import { CollectionTable } from "./CollectionTable";
import { useFocusAfterLoad } from "./useFocusAfterLoad";
import { useFocusOnOpen } from "./useFocusOnOpen";
import { useNoticeInView } from "./useNoticeInView";
import "./DetailPage.css";

export interface StudioDetailPageProps {
  title: string;
  description?: string;
  /** Lower-case name of what the page shows, such as "secret" or "package feeds". The template words its states with it. */
  subject: string;
  /** The state of the item, beside the title. */
  status?: React.ReactNode;
  breadcrumbs?: React.ReactNode;
  /** Optional underline tab strip rendered directly below the page header. */
  views?: React.ReactNode;
  actions?: React.ReactNode;
  loading?: boolean;
  /** Why the last load failed, in words for the user. */
  error?: string | null;
  /** Loads again. Shows the refresh control, and Try again after a failure. */
  onRefresh?(): void | Promise<void>;
  /** Turns the page into a form with one save bar. */
  save?: {
    dirty: boolean;
    saving: boolean;
    /** Why the last save failed, in words for the user. */
    error?: string | null;
    onSave(): void | Promise<void>;
    /** Puts the last saved values back. Also called before a refresh, which only a page without unsaved changes offers. */
    onDiscard(): void;
  };
  /** Feedback about the last action, such as a failed test. Leave it out while there is none: the page scrolls to it when it appears. */
  notice?: React.ReactNode;
  /** The page's sections. Leave them out until there is something to show. */
  children?: React.ReactNode;
}

/**
 * A page about one item or one group of settings. The caller supplies data and `StudioPageSection`s; the page owns
 * the layout, the loading and error states, and the save bar.
 */
export function StudioDetailPage({
  title, description, subject, status, breadcrumbs, views, actions, loading = false, error, onRefresh, save, notice, children
}: StudioDetailPageProps) {
  const titleId = useId();
  const pageRef = useFocusOnOpen();
  const ready = React.Children.count(children) > 0;
  const failure = `The ${subject} could not be loaded`;
  const noticeRef = useNoticeInView(notice);
  const { retryRef, resultsRef, keepFocus, onFocus } = useFocusAfterLoad(loading);
  // A load during a save could answer later with the values from before it.
  const keepValues = save?.dirty || save?.saving;
  // A field that was changed and changed back isn't dirty, but the page may still hold its value and show that over the new one.
  const reload = () => { save?.onDiscard(); return onRefresh?.(); };
  const retryButton = onRefresh ? <StudioButton ref={retryRef} onClick={() => { keepFocus(); void reload(); }} disabled={loading || keepValues}>
    <RefreshCw size={16} aria-hidden="true" />Try again
  </StudioButton> : null;
  const sections = <div ref={resultsRef} className="studio-detail-sections" tabIndex={-1}>{children}</div>;

  return <StudioPage ref={pageRef} tabIndex={-1} className="studio-detail-page" aria-labelledby={titleId} onFocus={onFocus}>
    <StudioPageHeader title={title} titleId={titleId} headingLevel={2} description={description} breadcrumbs={breadcrumbs}
      actions={status || actions ? <>{status}{actions}</> : undefined}
      refresh={onRefresh ? { id: subject, label: `Refresh ${subject}`, onRefresh: reload, refreshing: loading, disabled: keepValues } : undefined} />
    {views ? <div className="studio-collection-views">{views}</div> : null}
    {notice ? <div ref={noticeRef} className="studio-page-notice" tabIndex={-1}>{notice}</div> : null}
    {ready && error ? <StudioAlert tone="danger"><div className="studio-page-alert"><span>{failure}. {error}</span>{retryButton}</div></StudioAlert> : null}
    {!ready && error ? <StudioResultState tone="danger" title={failure} description={error} actions={retryButton} /> : null}
    {!ready && !error ? <SkeletonRows label={`Loading ${subject}`} /> : null}
    {ready && !save ? sections : null}
    {ready && save ? <SaveForm {...save} loading={loading} titleId={titleId}>{sections}</SaveForm> : null}
  </StudioPage>;
}

/**
 * The buttons stay focusable while they can't be used, so the focus isn't lost once a save ends. A save waits for a
 * refresh, which could otherwise answer later with the values from before the save.
 */
function SaveForm({ dirty, saving, error, onSave, onDiscard, loading, titleId, children }: NonNullable<StudioDetailPageProps["save"]> & { loading: boolean; titleId: string; children: React.ReactNode }) {
  const blocked = !dirty || saving;
  const focused = useRef<Element | null>(null);
  useEffect(() => {
    if (!saving && document.activeElement === document.body && focused.current instanceof HTMLElement) focused.current.focus();
  }, [saving]);
  const barRef = useSaveBarHeight(error);
  const formRef = useRef<HTMLFormElement>(null);
  const [attempted, setAttempted] = useState(false);
  useEffect(() => {
    if (!attempted) return;
    setAttempted(false);
    const invalid = formRef.current?.querySelector<HTMLElement>('[aria-invalid="true"]');
    if (!invalid) return;
    invalid.focus();
    showWholeField(invalid);
  }, [attempted]);
  const save = async () => {
    await onSave();
    setAttempted(true);
  };
  return <form ref={formRef} aria-labelledby={titleId} aria-busy={saving} noValidate onSubmit={event => {
    event.preventDefault();
    if (blocked || loading) return;
    focused.current = document.activeElement;
    void save();
  }}>
    <fieldset disabled={saving} onKeyUp={event => { if (event.key === "Tab") showWholeField(event.target as HTMLElement); }}>{children}</fieldset>
    <StudioStickyActionBar
      as="footer"
      barRef={barRef}
      className="studio-save-bar"
      visible={dirty}
      alwaysMount
      keepFocusableWhenDisabled
      summary="You have unsaved changes."
      error={error}
      discardDisabled={blocked}
      onDiscard={onDiscard}
      primaryAction={{
        label: saving ? "Saving…" : "Save",
        type: "submit",
        busy: saving,
        disabled: blocked || loading
      }}
    />
  </form>;
}

/**
 * The browser scrolls no further than to the control, or only to the text cursor in it. That leaves the text under the
 * field behind the save bar. Not for a click, because the text would move away under the pointer.
 */
function showWholeField(control: HTMLElement) {
  (control.closest(".studio-field") ?? control).scrollIntoView?.({ block: "nearest" });
}

/**
 * Tells the page and Studio's notices how much room the visible save bar takes: a failed save makes it taller, and the
 * bar of a page in a background tab takes none.
 */
function useSaveBarHeight(error: React.ReactNode) {
  const barRef = useRef<HTMLElement>(null);
  // Before the focus moves to an invalid field, which the observer below would be too late for.
  useLayoutEffect(publishSaveBarHeight, [error]);
  useEffect(() => {
    const observer = typeof ResizeObserver === "undefined" ? null : new ResizeObserver(publishSaveBarHeight);
    observer?.observe(barRef.current!);
    return () => { observer?.disconnect(); publishSaveBarHeight(); };
  }, []);
  return barRef;
}

function publishSaveBarHeight() {
  const heights = [...document.querySelectorAll<HTMLElement>(".studio-save-bar")].map(bar => bar.offsetHeight);
  document.documentElement.style.setProperty("--studio-save-bar-height", `${Math.max(0, ...heights)}px`);
}

export interface StudioPageSectionProps {
  title: string;
  description?: React.ReactNode;
  /** Actions on this section only, such as adding an entry to its list. */
  actions?: React.ReactNode;
  children: React.ReactNode;
}

/** A titled part of a detail page. */
export function StudioPageSection({ title, description, actions, children }: StudioPageSectionProps) {
  const titleId = useId();
  return <section className="studio-page-section" aria-labelledby={titleId}>
    <header>
      <div>
        <h3 id={titleId}>{title}</h3>
        {description ? <p>{description}</p> : null}
      </div>
      {actions ? <div className="studio-page-actions">{actions}</div> : null}
    </header>
    {children}
  </section>;
}

/** The entries of a section, such as the feeds that packages come from. Rows stack on a phone, as on a collection page. Leave the table out while there are no entries. */
export function StudioSectionTable<T>(props: Pick<StudioCollectionPageProps<T>, "title" | "items" | "getKey" | "columns" | "rowActions">) {
  return <CollectionTable {...props} />;
}
