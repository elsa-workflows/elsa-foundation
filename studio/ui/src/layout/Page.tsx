import React, { createContext, useContext, useLayoutEffect, useRef } from "react";
import { MoreHorizontal } from "lucide-react";
import { useHorizontalScrollCues } from "../data-grid/useHorizontalScrollCues";
import type { OverflowMenuItem } from "../disclosure/types";
import { StudioButton } from "../forms/Button";
import { StudioField } from "../forms/Field";
import { StudioRefreshControl, type StudioRefreshContribution } from "./RefreshControl";
import { StudioToolbarMenu } from "./ToolbarControls";

/**
 * Optional host-supplied outlet registrar for routed view navigation (such as Diagnostics views).
 * When provided by a host shell around a screen, the primary non-compact `StudioPageHeader`
 * registers its bottom views slot so routed `<nav>` links render directly below the page title.
 */
export const StudioPageViewsOutletContext = createContext<((element: HTMLElement) => () => void) | null>(null);

/** A route's content frame. The host owns the main landmark and outer page gutter. */
export const StudioPage = React.forwardRef<HTMLElement, React.ComponentPropsWithoutRef<"section">>(function StudioPage({ className, ...props }, ref) {
  return <section ref={ref} className={["studio-page", className].filter(Boolean).join(" ")} {...props} />;
});

export interface StudioPageHeaderProps extends Omit<React.ComponentPropsWithoutRef<"header">, "title"> {
  title: React.ReactNode;
  compact?: boolean;
  breadcrumbs?: React.ReactNode;
  description?: React.ReactNode;
  /** Optional context, only when it adds information beyond the title/navigation. */
  eyebrow?: React.ReactNode;
  icon?: React.ReactNode;
  /** Primary header actions, placed at the rightmost end of the action row. */
  actions?: React.ReactNode;
  /** Secondary actions rendered cleanly to the left of the rightmost primary CTA. */
  secondaryActions?: React.ReactNode;
  /** Management menu items rendered as a `Manage` menu to the left of the rightmost primary CTA. */
  manageItems?: readonly OverflowMenuItem[];
  /** Label for the `manageItems` menu trigger (default: "Manage"). */
  manageLabel?: string;
  actionsLabel?: string;
  /** Opt-in Contribution to the page header's contextual refresh Slot. */
  refresh?: StudioRefreshContribution;
  titleId?: string;
  /** Use 2 when the host already renders the page's h1. */
  headingLevel?: 1 | 2;
}

export function StudioPageHeader({
  title,
  compact,
  breadcrumbs,
  description,
  eyebrow,
  icon,
  actions,
  secondaryActions,
  manageItems,
  manageLabel = "Manage",
  actionsLabel,
  refresh,
  titleId,
  headingLevel = 1,
  className,
  children,
  ...props
}: StudioPageHeaderProps) {
  const Heading = headingLevel === 2 ? "h2" : "h1";
  const hasManage = Boolean(manageItems && manageItems.length > 0);
  const hasActions = Boolean(actions || secondaryActions || hasManage || refresh);
  const registerViewsOutlet = useContext(StudioPageViewsOutletContext);
  const viewsRef = useRef<HTMLDivElement>(null);

  useLayoutEffect(() => {
    if (compact || !registerViewsOutlet || !viewsRef.current) return;
    return registerViewsOutlet(viewsRef.current);
  }, [compact, registerViewsOutlet]);

  return <header className={["studio-page-header", compact && "studio-page-header--compact", className].filter(Boolean).join(" ")} {...props}>
    <div className="studio-page-header-copy">
      {breadcrumbs}
      {eyebrow ? <span className="studio-page-eyebrow">{eyebrow}</span> : null}
      <Heading id={titleId} title={typeof title === "string" ? title : undefined}>{icon ? <span aria-hidden="true">{icon}</span> : null}{title}</Heading>
      {description ? <p>{description}</p> : null}
      {children}
    </div>
    {hasActions ? <div className="studio-page-actions" role={actionsLabel ? "group" : undefined} aria-label={actionsLabel}>
      {refresh ? <StudioRefreshControl key={refresh.id} refresh={refresh} /> : null}
      {secondaryActions}
      {hasManage ? <StudioToolbarMenu
        label={manageLabel}
        items={manageItems!}
        icon={<MoreHorizontal size={16} aria-hidden="true" />}
        align="end"
      /> : null}
      {actions}
    </div> : null}
    {!compact && registerViewsOutlet ? <div ref={viewsRef} className="studio-page-header-views" /> : null}
  </header>;
}

/** Groups related facts using native definition-list markup. Each child groups a dt and its dd. */
export function StudioFactList({ className, ...props }: React.ComponentPropsWithoutRef<"dl">) {
  return <dl className={["studio-fact-list", className].filter(Boolean).join(" ")} {...props} />;
}

/** Composable controls, not an ARIA toolbar: native Tab order is retained. */
export const StudioCollectionToolbar = React.forwardRef<HTMLDivElement, React.ComponentPropsWithoutRef<"div">>(
  function StudioCollectionToolbar({ className, ...props }, ref) {
    return <div ref={ref} className={["studio-collection-toolbar", className].filter(Boolean).join(" ")} {...props} />;
  }
);

export interface StudioCollectionFooterProps extends React.ComponentPropsWithoutRef<"footer"> {
  /** When explicitly 0, hides the pagination footer so empty states don't show 0-of-0 chrome. */
  totalCount?: number;
  summary?: React.ReactNode;
  pageSize?: {
    label: string;
    value: number;
    sizes: readonly number[];
    onChange(size: number): void;
  };
  loadMore?: {
    hasMore: boolean;
    busy?: boolean;
    onLoadMore(): void;
  };
}

/** Keep server totals, loaded counts and cursor semantics in the caller. */
export function StudioCollectionFooter({ className, totalCount, summary, pageSize, loadMore, children, ...props }: StudioCollectionFooterProps) {
  if (totalCount === 0) return null;
  return <footer className={["studio-collection-footer", className].filter(Boolean).join(" ")} {...props}>
    {summary}
    {pageSize ? <StudioField className="studio-collection-page-size" label={pageSize.label}>
      <select value={pageSize.value} onChange={event => pageSize.onChange(Number(event.currentTarget.value))}>
        {pageSize.sizes.map(size => <option key={size} value={size}>{size}</option>)}
      </select>
    </StudioField> : null}
    {children}
    {loadMore ? <StudioButton disabled={loadMore.busy || !loadMore.hasMore} aria-busy={loadMore.busy || undefined} onClick={() => loadMore.onLoadMore()}>
      {loadMore.busy ? "Loading…" : "Load more"}
    </StudioButton> : null}
  </footer>;
}

/** Scroll boundary for a native table or an existing accessible ARIA table. */
export function StudioTableContainer({ className, children, ...props }: React.ComponentPropsWithoutRef<"div">) {
  const { ref, ...scrollCues } = useHorizontalScrollCues<HTMLDivElement>();
  return <div
    ref={ref}
    className={["studio-table-container", className].filter(Boolean).join(" ")}
    {...scrollCues}
    {...props}
  >{children}</div>;
}

export interface StudioResultStateProps extends Omit<React.ComponentPropsWithoutRef<"div">, "title"> {
  title: React.ReactNode;
  description?: React.ReactNode;
  actions?: React.ReactNode;
  icon?: React.ReactNode;
  tone?: "neutral" | "danger";
  /** Use 3 beneath an embedded page whose title is h2. */
  headingLevel?: 1 | 2 | 3;
}

/** Initial empty/error/no-match state. Use StudioAlert for feedback above existing results. */
export function StudioResultState({ title, description, actions, icon, tone = "neutral", headingLevel = 2, className, children, ...props }: StudioResultStateProps) {
  const Heading = headingLevel === 1 ? "h1" : headingLevel === 3 ? "h3" : "h2";
  return <div className={["studio-result-state", className].filter(Boolean).join(" ")} data-tone={tone} role={tone === "danger" ? "alert" : "status"} {...props}>
    {icon ? <span aria-hidden="true" className="studio-result-state-icon">{icon}</span> : null}
    <Heading>{title}</Heading>
    {description ? <p>{description}</p> : null}
    {children}
    {actions ? <div className="studio-page-actions">{actions}</div> : null}
  </div>;
}

/** Empty state for a collection with no rows. Keeps error and loading feedback distinct. */
export function StudioCollectionEmptyState({ className, ...props }: StudioResultStateProps) {
  return <StudioResultState {...props} className={["studio-collection-empty", className].filter(Boolean).join(" ")} />;
}
