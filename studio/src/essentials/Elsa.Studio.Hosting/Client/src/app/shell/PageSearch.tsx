import { StudioDialog } from "@elsa-workflows/studio-ui";
import React, { useEffect, useId, useRef, useState } from "react";
import { ExternalLink, Search } from "lucide-react";
import type { NavigationArea, NavigationPage } from "../navigation/areas";
import { NavigationIcon } from "../navigation/NavigationIcon";

interface PageSearchProps {
  areas: NavigationArea[];
  /** Pages outside Studio, such as its documentation. */
  links: { label: string; href: string }[];
  onNavigate(path: string): void;
}

interface SearchResult {
  id: string;
  label: string;
  context: string;
  section: string;
  icon: React.ReactNode;
  open(): void;
}

const isMac = /mac/i.test(navigator.platform);

/** The top bar's "Search or jump to…": every page the user can open, by name or by where it is. */
export function PageSearch(props: PageSearchProps) {
  const [open, setOpen] = useState(false);

  useEffect(() => {
    const openOnShortcut = (event: KeyboardEvent) => {
      const modifier = isMac ? event.metaKey && !event.ctrlKey : event.ctrlKey && !event.metaKey;
      if (!modifier || event.shiftKey || event.altKey || event.key.toLowerCase() !== "k" || event.defaultPrevented) return;
      // A dialog keeps the user until they answer it.
      if (document.querySelector('[aria-modal="true"]')) return;
      event.preventDefault();
      setOpen(true);
    };
    window.addEventListener("keydown", openOnShortcut);
    return () => window.removeEventListener("keydown", openOnShortcut);
  }, []);

  return <>
    <button type="button" className="shell-search" aria-label="Search or jump to a page" aria-haspopup="dialog" aria-keyshortcuts={isMac ? "Meta+K" : "Control+K"} onClick={() => setOpen(true)}>
      <Search size={16} aria-hidden="true" />
      <span>Search or jump to…</span>
      <kbd>{isMac ? "⌘K" : "Ctrl K"}</kbd>
    </button>
    {open ? <PageSearchDialog {...props} onClose={() => setOpen(false)} /> : null}
  </>;
}

function PageSearchDialog({ areas, links, onNavigate, onClose }: PageSearchProps & { onClose(): void }) {
  const [query, setQuery] = useState("");
  const [activeIndex, setActiveIndex] = useState(0);
  const inputRef = useRef<HTMLInputElement>(null);
  const listRef = useRef<HTMLUListElement>(null);
  const listId = useId();
  const trimmedQuery = query.trim();
  const results = findPages([
    ...listSearchablePages(areas, onNavigate),
    ...links.map(link => ({
      id: link.href,
      label: link.label,
      context: "Help",
      section: "Help",
      icon: <ExternalLink size={15} aria-hidden="true" />,
      open: () => window.location.assign(link.href)
    }))
  ], query);

  useEffect(() => {
    listRef.current?.querySelector('[aria-selected="true"]')?.scrollIntoView?.({ block: "nearest" });
  }, [activeIndex]);

  function openPage(page: SearchResult) {
    onClose();
    page.open();
  }

  function moveOrOpen(event: React.KeyboardEvent) {
    if (event.nativeEvent.isComposing || results.length === 0) return;
    if (event.key === "ArrowDown") setActiveIndex((activeIndex + 1) % results.length);
    else if (event.key === "ArrowUp") setActiveIndex((activeIndex - 1 + results.length) % results.length);
    else if (event.key === "Enter") openPage(results[activeIndex]);
    else return;
    event.preventDefault();
  }

  return (
    <StudioDialog open onClose={onClose} title="Search or jump to a page" hideTitle className="shell-search-dialog" initialFocusRef={inputRef}>
      <div className="shell-search-input-wrap">
        <Search size={16} className="shell-search-input-icon" aria-hidden="true" />
        <input ref={inputRef} type="text" role="combobox" aria-label="Page" aria-expanded={results.length > 0} aria-controls={listId} aria-autocomplete="list"
          aria-activedescendant={results.length > 0 ? `${listId}-${activeIndex}` : undefined} placeholder="Search or jump to…" autoComplete="off" value={query}
          onChange={event => { setQuery(event.target.value); setActiveIndex(0); }} onKeyDown={moveOrOpen} />
      </div>
      <p role="status">{results.length === 0 ? `No page matches "${trimmedQuery}".` : null}</p>
      <ul ref={listRef} id={listId} role="listbox" aria-label="Pages">
        {results.map((page, index) => {
          const showSection = !trimmedQuery && (index === 0 || results[index - 1].section !== page.section);
          return (
            <React.Fragment key={page.id}>
              {showSection ? <li role="presentation" className="shell-search-section">{page.section}</li> : null}
              <li id={`${listId}-${index}`} role="option" aria-selected={index === activeIndex} onPointerMove={() => setActiveIndex(index)} onClick={() => openPage(page)}>
                <span className="shell-search-option-main">{page.icon}<span>{page.label}</span></span>
                <small>{page.context}</small>
              </li>
            </React.Fragment>
          );
        })}
      </ul>
      <footer className="shell-search-footer" aria-hidden="true">
        <span><kbd>↑↓</kbd> Navigate</span>
        <span><kbd>↵</kbd> Open</span>
        <span><kbd>Esc</kbd> Close</span>
      </footer>
    </StudioDialog>
  );
}

function listSearchablePages(areas: NavigationArea[], onNavigate: (path: string) => void) {
  const describe = (page: NavigationPage, context: string, area: NavigationArea): SearchResult[] => {
    const AreaIcon = area.icon;
    const icon = page.item.icon
      ? <NavigationIcon item={page.item} size={15} />
      : <AreaIcon size={15} aria-hidden="true" />;
    const nested = [...page.children, ...page.views].flatMap(child => describe(child, `${context} › ${page.item.label}`, area));
    // A group without a page of its own opens its first child, which is listed anyway.
    return [...page.children, ...page.views].some(child => child.path === page.path)
      ? nested
      : [{ id: page.item.id, label: page.item.label, context, section: area.label, icon, open: () => onNavigate(page.path) }, ...nested];
  };
  return areas.flatMap(area => area.groups.flatMap(group =>
    group.pages.flatMap(page => describe(page, group.label ? `${area.label} › ${group.label}` : area.label, area))));
}

/** Pages whose name matches come before pages that match by where they are. */
function findPages(pages: SearchResult[], query: string) {
  const text = query.trim().toLowerCase();
  const named = pages.filter(page => page.label.toLowerCase().includes(text));
  return [...named, ...pages.filter(page => !named.includes(page) && page.context.toLowerCase().includes(text))];
}
