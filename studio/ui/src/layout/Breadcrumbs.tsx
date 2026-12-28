import React from "react";
import { rememberOpenedAfterBreadcrumb } from "../templates/useReturnToRow";
import { withLastSearch } from "../templates/useStudioListSearch";
import "./Breadcrumbs.css";

export interface StudioBreadcrumbLink {
  href: string;
  label: React.ReactNode;
}

export interface StudioBreadcrumbsProps extends Omit<React.ComponentPropsWithoutRef<"nav">, "children"> {
  items: readonly (StudioBreadcrumbLink | { label: React.ReactNode; onClick: () => void; disabled?: boolean })[];
  /** Omit it where the page title already names the page. */
  current?: React.ReactNode;
  renderLink?: (item: StudioBreadcrumbLink) => React.ReactNode;
}

export function StudioBreadcrumbs({ items, current, renderLink, className, ...props }: StudioBreadcrumbsProps) {
  const link = (item: StudioBreadcrumbLink) => renderLink ? renderLink(item) : <a href={item.href}>{item.label}</a>;
  return <nav className={["studio-breadcrumbs", className].filter(Boolean).join(" ")} aria-label="Breadcrumb" onClick={rememberOpenedAfterBreadcrumb} {...props}>
    <ol>
      {items.map((item, index) => <li key={`${"href" in item ? item.href : "action"}:${index}`}>
        {index > 0 ? <span className="studio-breadcrumb-separator" aria-hidden="true">›</span> : null}
        {"onClick" in item
          ? <button className="studio-breadcrumb-action" type="button" disabled={item.disabled} onClick={item.onClick}>{item.label}</button>
          : link({ ...item, href: withLastSearch(item.href) })}
      </li>)}
      {current == null ? null : <li className="studio-breadcrumb-current-item">
        {items.length ? <span className="studio-breadcrumb-separator" aria-hidden="true">›</span> : null}
        <div className="studio-breadcrumb-current" aria-current="page">{current}</div>
      </li>}
    </ol>
  </nav>;
}

/** The trail of a route, rendered in its page header. Renders nothing for a route without ancestors or a label. */
export function StudioShellBreadcrumbs(props: StudioBreadcrumbsProps) {
  return props.items.length > 0 || props.current != null ? <StudioBreadcrumbs {...props} /> : null;
}
