import { useId } from "react";
import { Check } from "lucide-react";
import type { OverflowMenuAction, OverflowMenuItem } from "./types";

const isMac = /mac/i.test(navigator.platform);

export function isAction(item: OverflowMenuItem): item is OverflowMenuAction {
  return !("type" in item);
}

export function MenuItem({ id, item, active, onActivate, onFocus }: {
  id: string;
  item: OverflowMenuItem;
  /** The item that Tab reaches. */
  active: boolean;
  onActivate(item: OverflowMenuAction, button: HTMLButtonElement): void;
  onFocus(): void;
}) {
  const labelId = useId(), descriptionId = useId();
  if (!isAction(item)) return <div className="studio-overflow-menu-separator" role="separator" />;
  const checkable = !item.selection && item.checked !== undefined;
  // The description is no part of the name, so that a screen reader says the short label first.
  const label = item.description
    ? <span className="studio-menu-text"><span id={labelId}>{item.label}</span><small id={descriptionId}>{item.description}</small></span>
    : <span>{item.label}</span>;
  return <button id={id} type="button"
    role={item.selection ? `menuitem${item.selection.type}` : checkable ? "menuitemcheckbox" : "menuitem"}
    aria-checked={item.selection ? item.selection.checked : checkable ? item.checked : undefined} className="studio-overflow-menu-item"
    data-checkable={checkable || undefined}
    aria-labelledby={item.description ? labelId : undefined}
    aria-describedby={[item.describedBy, item.description && descriptionId].filter(Boolean).join(" ") || undefined} data-destructive={item.destructive || undefined} disabled={item.disabled} title={item.title}
    aria-keyshortcuts={item.shortcut?.replace("Mod", isMac ? "Meta" : "Control").replace("←", "ArrowLeft").replace("→", "ArrowRight")}
    tabIndex={active ? 0 : -1} onFocus={onFocus} onClick={event => onActivate(item, event.currentTarget)}>
    {checkable ? <>
      <span className="studio-overflow-menu-check" aria-hidden="true">{item.checked ? "✓" : ""}</span>
      {label}
      {item.value !== undefined ? <span className="studio-overflow-menu-value">{item.value}</span> : null}
    </> : <>
      {item.selection ? <Check size={15} aria-hidden="true" style={{ visibility: item.selection.checked ? "visible" : "hidden" }} /> : item.icon}
      {item.description ? label : item.label}{item.detail && <span className="studio-menu-detail">{item.detail}</span>}
      {item.shortcut ? <kbd className="studio-menu-shortcut" aria-hidden="true">{item.shortcut.replace("Mod+", isMac ? "⌘" : "Ctrl+")}</kbd> : null}
    </>}
  </button>;
}
