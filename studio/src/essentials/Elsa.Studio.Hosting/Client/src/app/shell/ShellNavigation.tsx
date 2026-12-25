import React, { useEffect, useId, useRef, useState } from "react";
import { getStudioBranding } from "../runtime";
import elsaLogo from "../../assets/images/icon.png";
import { hasPageList, isCurrentPage, listAreaPages, type NavigationArea, type NavigationAreaId } from "../navigation/areas";
import { NavigationIcon } from "../navigation/NavigationIcon";
import { NavigationLink } from "../navigation/NavigationLink";

export interface ShellNavigationProps {
  areas: NavigationArea[];
  currentAreaId?: NavigationAreaId;
  currentItemId?: string;
  /** The current area's pages stay in view beside the areas. Otherwise an area opens its pages on request. */
  docked: boolean;
  account?: React.ReactNode;
  onNavigate(path: string): void;
}

export function ShellNavigation({ areas, currentAreaId, currentItemId, docked, account, onNavigate }: ShellNavigationProps) {
  const [openAreaId, setOpenAreaId] = useState<NavigationAreaId | null>(null);
  const rootRef = useRef<HTMLElement>(null);
  const flyoutId = useId();
  const currentArea = areas.find(area => area.id === currentAreaId);
  const openArea = docked ? undefined : areas.find(area => area.id === openAreaId);
  const branding = getStudioBranding();

  useEffect(() => {
    if (!openArea) return;
    const root = rootRef.current;
    const closeOutside = (event: Event) => {
      if (!root?.contains(event.target as Node)) setOpenAreaId(null);
    };
    document.addEventListener("pointerdown", closeOutside);
    document.addEventListener("focusin", closeOutside);
    return () => {
      document.removeEventListener("pointerdown", closeOutside);
      document.removeEventListener("focusin", closeOutside);
    };
  }, [openArea]);

  // A list that opened over the content must not come back when the window narrows again.
  useEffect(() => {
    if (docked) setOpenAreaId(null);
  }, [docked]);

  function closeFlyout() {
    setOpenAreaId(null);
    rootRef.current?.querySelector<HTMLElement>(`[aria-controls="${flyoutId}"]`)?.focus();
  }

  // The logo and an area with a single page also leave the open list.
  function navigateDirectly(path: string) {
    setOpenAreaId(null);
    onNavigate(path);
  }

  return (
    <aside ref={rootRef} className="shell-navigation" onKeyDown={event => {
      if (event.key !== "Escape" || !openArea) return;
      event.preventDefault();
      closeFlyout();
    }}>
      <div className="shell-rail">
        <NavigationLink className="shell-brand" path="/" aria-label={branding.productName} title={branding.productName} onNavigate={navigateDirectly}>
          <img src={branding.logoUrl ?? elsaLogo} alt="" onError={event => { event.currentTarget.onerror = null; event.currentTarget.src = elsaLogo; }} />
        </NavigationLink>
        <nav className="shell-areas" aria-label="Areas">
          {areas.map(area => {
            const Icon = area.icon;
            const listed = hasPageList(area);
            const content = <><Icon size={18} aria-hidden="true" /><span>{area.label}</span></>;
            if (docked || !listed) return (
              <NavigationLink key={area.id} className="shell-area-button" path={listAreaPages(area)[0].path}
                aria-current={area.id !== currentAreaId ? undefined : listed ? "true" : "page"} onNavigate={navigateDirectly}>
                {content}
              </NavigationLink>
            );
            const open = area.id === openArea?.id;
            return (
              <button key={area.id} type="button" className="shell-area-button" aria-current={area.id === currentAreaId ? "true" : undefined}
                aria-expanded={open} aria-controls={open ? flyoutId : undefined} onClick={() => setOpenAreaId(open ? null : area.id)}>
                {content}
              </button>
            );
          })}
        </nav>
        {account ? <div className="shell-rail-account">{account}</div> : null}
      </div>
      {openArea ? (
        <AreaPages key={openArea.id} id={flyoutId} area={openArea} currentItemId={currentItemId} onNavigate={onNavigate} onOpened={closeFlyout} />
      ) : docked && currentArea && hasPageList(currentArea) ? (
        <AreaPages area={currentArea} currentItemId={currentItemId} onNavigate={onNavigate} />
      ) : null}
    </aside>
  );
}

function AreaPages({ id, area, currentItemId, onNavigate, onOpened }: {
  id?: string;
  area: NavigationArea;
  currentItemId?: string;
  onNavigate(path: string): void;
  /** Studio opened a page, here or in a workspace tab. Passed when the list lies over the content. */
  onOpened?(): void;
}) {
  const flyout = onOpened !== undefined;
  const ref = useRef<HTMLElement>(null);
  useEffect(() => {
    if (flyout) (ref.current?.querySelector<HTMLElement>('[aria-current="page"]') ?? ref.current?.querySelector("a"))?.focus();
  }, [flyout]);

  return (
    <nav ref={ref} id={id} className="shell-pages" data-flyout={flyout || undefined} aria-label={area.label}
      onClick={event => { if (event.defaultPrevented) onOpened?.(); }}>
      <p className="shell-pages-title">{area.label}</p>
      {area.groups.map(group => (
        <div key={group.id} className="shell-page-group">
          {group.label ? <p className="shell-page-group-title">{group.label}</p> : null}
          <ul>
            {group.pages.map(page => (
              <li key={page.item.id}>
                <NavigationLink path={page.path} current={isCurrentPage(page, currentItemId)} onNavigate={onNavigate}>
                  <NavigationIcon item={page.item} size={16} />
                  <span>{page.item.label}</span>
                </NavigationLink>
                {page.children.length > 0 ? (
                  <ul>
                    {page.children.map(child => (
                      <li key={child.item.id}>
                        <NavigationLink path={child.path} current={isCurrentPage(child, currentItemId)} onNavigate={onNavigate}>{child.item.label}</NavigationLink>
                      </li>
                    ))}
                  </ul>
                ) : null}
              </li>
            ))}
          </ul>
        </div>
      ))}
    </nav>
  );
}
