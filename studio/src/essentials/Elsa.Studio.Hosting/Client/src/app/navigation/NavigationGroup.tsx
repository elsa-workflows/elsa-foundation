import React, { useId, useLayoutEffect, useRef, useState } from "react";
import { ChevronDown } from "lucide-react";

/** A named sidebar section that folds. The section holding the current screen opens on arrival. */
export function NavigationGroup({ label, rail, path, query, active, open, onToggle, children }: {
  label: string;
  rail: boolean;
  path: string;
  query: string;
  active: boolean;
  open: boolean;
  onToggle(open: boolean): void;
  children: React.ReactNode;
}) {
  const panelId = useId();
  const [collapsedAtPath, setCollapsedAtPath] = useState<string | null>(null);
  const expanded = rail || Boolean(query) || open || (active && collapsedAtPath !== path);
  const previousPath = useRef(path);
  useLayoutEffect(() => {
    if (previousPath.current === path) return;
    previousPath.current = path;
    setCollapsedAtPath(null);
  }, [path]);

  return <nav className="nav-section nav-section-group" aria-label={label}>
    <button type="button" className="nav-group-toggle" aria-expanded={expanded} aria-controls={panelId} onClick={() => {
      setCollapsedAtPath(expanded ? path : null);
      onToggle(!expanded);
    }}><span>{label}</span><ChevronDown size={13} aria-hidden="true" /></button>
    <div id={panelId} className="nav-group-panel" hidden={!expanded}>{children}</div>
  </nav>;
}
