import React, { useId, useLayoutEffect, useMemo, useRef, useState, type ReactNode } from "react";
import { ChevronDown } from "lucide-react";
import { StudioButton, type StudioButtonSize, type StudioButtonVariant } from "../forms/Button";
import { AnchoredPopover } from "../overlay/AnchoredPopover";
import { enabledMenuIndexes, focusIndexedItem, stepEnabledIndex } from "./menuNavigation";
import { isAction, MenuItem } from "./MenuItem";
import { type DisclosureControlProps, type OverflowMenuItem, type OverflowMenuAction } from "./types";

export interface OverflowMenuProps extends DisclosureControlProps {
  items: readonly OverflowMenuItem[];
  ariaLabel?: string;
  defaultOpen?: boolean;
  menuLabel?: string;
  triggerIcon?: ReactNode;
  triggerText?: string;
  triggerContent?: ReactNode;
  triggerClassName?: string;
  triggerVariant?: StudioButtonVariant;
  notes?: ReactNode;
  triggerTitle?: string;
  popoverClassName?: string;
  minWidth?: number;
  align?: "start" | "end";
  disabled?: boolean;
  size?: StudioButtonSize;
}

export interface StudioSplitButtonAction {
  label: ReactNode;
  groupLabel: string;
  ariaLabel?: string;
  ariaBusy?: boolean;
  ariaDisabled?: boolean;
  ariaDescribedBy?: string;
  className?: string;
  buttonRef?: React.Ref<HTMLButtonElement>;
  title?: string;
  variant?: "primary" | "default";
  /** Keeps the action focusable while it can't run, and says why. The options stay available. */
  disabledReason?: string;
  /** The action runs. Both buttons do nothing, but keep the focus, which `disabled` takes away. */
  busy?: boolean;
  onSelect(): void;
}

export type StudioSplitButtonProps = OverflowMenuProps & {
  primaryAction: StudioSplitButtonAction;
  disabled?: boolean;
  size?: StudioButtonSize;
};

export function StudioSplitButton(props: StudioSplitButtonProps) {
  return <ActionMenu {...props} />;
}

/**
 * Secondary-action menu. Destructive items are moved last and separated from
 * the rest so callers cannot accidentally bury a core action among them.
 */
export function orderOverflowMenuItems(items: readonly OverflowMenuItem[]): OverflowMenuItem[] {
  const ordinary: OverflowMenuItem[] = [];
  const destructive: OverflowMenuAction[] = [];
  for (const item of items) {
    if (isAction(item)) {
      if (item.destructive) destructive.push(item);
      else ordinary.push(item);
    } else if (ordinary.length > 0 && isAction(ordinary[ordinary.length - 1])) {
      ordinary.push(item);
    }
  }
  while (ordinary.length > 0 && !isAction(ordinary[ordinary.length - 1])) ordinary.pop();
  if (destructive.length === 0) return ordinary;
  if (ordinary.length === 0) return destructive;
  return [...ordinary, { type: "separator" }, ...destructive];
}

/**
 * The enabled item to focus after the focused one went away: the next survivor in the previous order, then the previous
 * ones going back, preferring an item that is not destructive so focus never lands on one unasked.
 */
function nearestSurvivor(before: OverflowMenuItem[], after: OverflowMenuItem[], focused: { id: string; index: number }) {
  const enabled = new Map(after.flatMap((item, index) => isAction(item) && !item.disabled ? [[item.id, index] as const] : []));
  const at = before.findIndex(item => isAction(item) && item.id === focused.id);
  const neighbours = at < 0 ? [] : [...before.slice(at + 1), ...before.slice(0, at).reverse()];
  const survivors = neighbours.filter(isAction).flatMap(item => enabled.has(item.id) ? [enabled.get(item.id)!] : []);
  const candidates = survivors.length ? survivors : [...enabled.values()];
  return candidates.find(index => !(after[index] as OverflowMenuAction).destructive) ?? candidates[0];
}

export function OverflowMenu(props: OverflowMenuProps) {
  return <ActionMenu {...props} />;
}

function ActionMenu({
  items,
  ariaLabel = "More actions",
  menuLabel = ariaLabel,
  triggerIcon, triggerText, triggerContent, triggerClassName, triggerVariant = "default", notes,
  triggerTitle = ariaLabel,
  popoverClassName,
  minWidth = 176,
  align = "start",
  defaultOpen = false,
  primaryAction,
  disabled = false,
  size = "sm"
}: OverflowMenuProps & { primaryAction?: StudioSplitButtonAction }) {
  const menuId = useId();
  const splitVariant = primaryAction?.variant ?? "primary";
  const triggerRef = useRef<HTMLButtonElement>(null);
  const primaryRef = useRef<HTMLButtonElement>(null);
  const previousDisabled = useRef(disabled);
  const returnFocus = useRef<HTMLButtonElement | null>(null);
  const focusedItem = useRef<{ id: string; index: number } | null>(null);
  const previousItems = useRef<OverflowMenuItem[]>([]);
  const [open, setOpen] = useState(defaultOpen);
  const busy = primaryAction?.busy;
  const [activeIndex, setActiveIndex] = useState(0);
  const ordered = useMemo(() => orderOverflowMenuItems(items), [items]);
  const actionIndexes = enabledMenuIndexes(ordered.map(item => !isAction(item) || Boolean(item.disabled)));
  const groups: { label?: string; entries: { item: OverflowMenuItem; index: number }[] }[] = [];
  ordered.forEach((item, index) => {
    const label = isAction(item) ? item.group : undefined;
    if (!groups.length || groups[groups.length - 1].label !== label) groups.push({ label, entries: [] });
    groups[groups.length - 1].entries.push({ item, index });
  });

  // Preserve the initiating control across a busy command without stealing focus from a dialog.
  useLayoutEffect(() => {
    if (previousDisabled.current === disabled) return;
    previousDisabled.current = disabled;
    if (disabled) {
      if (open) {
        returnFocus.current = triggerRef.current;
        setOpen(false);
      }
      return;
    }
    const target = returnFocus.current;
    returnFocus.current = null;
    if (!target) return;
    const frame = requestAnimationFrame(() => {
      if (target.isConnected && !target.disabled && document.activeElement === document.body) target.focus();
    });
    return () => cancelAnimationFrame(frame);
  }, [disabled, open]);

  // The action can start while the menu is open, such as with a checkbox in it.
  useLayoutEffect(() => {
    if (!busy || !open) return;
    const active = document.activeElement;
    // The focus falls to the page when the focused item is removed in the same update.
    close(active === document.body ? focusedItem.current !== null : Boolean(document.getElementById(menuId)?.contains(active)));
  });

  // The items can change while the menu is open, for example when a poll removes an action. Keep the roving index on the
  // focused item. When focus fell to the page (the item was removed, disabled or remounted), return it to that item if it
  // can still take focus; otherwise move it to the nearest item that survived, preferring one that is not destructive, or
  // close the menu and focus the trigger when none is left. Focus the user already moved elsewhere stays where it is.
  useLayoutEffect(() => {
    const before = previousItems.current;
    previousItems.current = ordered;
    const focused = focusedItem.current;
    if (!open) focusedItem.current = null;
    if (!open || !focused) return;
    const index = ordered.findIndex(item => isAction(item) && item.id === focused.id);
    const current = index >= 0 ? ordered[index] as OverflowMenuAction : null;
    const active = document.activeElement;
    const element = index >= 0 ? document.getElementById(`${menuId}-item-${index}`) : null;
    const lost = !active || active === document.body || (Boolean(current?.disabled) && active === element);
    if (!lost) {
      if (index < 0) focusedItem.current = null;
      else if (index !== focused.index) {
        focusedItem.current = { id: focused.id, index };
        setActiveIndex(index);
      }
      return;
    }
    focusedItem.current = null;
    const target = current && !current.disabled ? index : nearestSurvivor(before, ordered, focused);
    if (target === undefined) {
      setOpen(false);
      triggerRef.current?.focus();
      return;
    }
    setActiveIndex(target);
    focusIndexedItem(menuId, target);
  }, [menuId, open, ordered]);

  function close(restoreFocus = true) {
    setOpen(false);
    if (restoreFocus) triggerRef.current?.focus();
  }

  function focusMenuItem(index: number) {
    setActiveIndex(index);
    focusIndexedItem(menuId, index);
  }

  function openAt(index: number) {
    if (busy) return;
    if (open) focusMenuItem(index);
    else {
      setActiveIndex(index);
      setOpen(true);
    }
  }

  function activate(item: OverflowMenuAction, button: HTMLButtonElement) {
    if (item.disabled || disabled) return;
    if (item.selection?.type !== "checkbox") {
      returnFocus.current = document.activeElement === button ? triggerRef.current : null;
      close();
    }
    item.onSelect();
  }

  function assignPrimaryRef(node: HTMLButtonElement | null) {
    primaryRef.current = node;
    const forwarded = primaryAction?.buttonRef;
    if (typeof forwarded === "function") forwarded(node);
    else if (forwarded && typeof forwarded === "object") (forwarded as React.MutableRefObject<HTMLButtonElement | null>).current = node;
  }

  return (
    <div className={primaryAction ? "studio-split-button" : "studio-overflow-menu"}
      role={primaryAction ? "group" : undefined} aria-label={primaryAction?.groupLabel}>
      {primaryAction && <StudioButton ref={assignPrimaryRef} size={size} variant={splitVariant}
        className={["studio-split-button-primary", primaryAction.className].filter(Boolean).join(" ")}
        aria-label={primaryAction.ariaLabel}
        aria-busy={primaryAction.ariaBusy}
        aria-describedby={primaryAction.ariaDescribedBy}
        title={primaryAction.disabledReason ?? primaryAction.title} disabled={disabled}
        aria-disabled={busy || primaryAction.disabledReason || primaryAction.ariaDisabled ? true : undefined} aria-description={primaryAction.disabledReason}
        onClick={event => {
          if (busy || primaryAction.disabledReason || primaryAction.ariaDisabled) return;
          returnFocus.current = document.activeElement === event.currentTarget ? primaryRef.current : null;
          primaryAction.onSelect();
        }}>{primaryAction.label}</StudioButton>}
      <StudioButton ref={triggerRef} size={size} variant={primaryAction ? splitVariant : triggerVariant}
        className={primaryAction
          ? ["studio-split-button-trigger", triggerClassName].filter(Boolean).join(" ")
          : triggerClassName ?? (triggerText || triggerContent ? undefined : "studio-overflow-menu-trigger")}
        disabled={disabled} aria-disabled={busy || undefined} aria-label={ariaLabel} title={triggerTitle} aria-haspopup="menu" aria-expanded={open}
        aria-controls={open ? menuId : undefined}
        onClick={() => {
          if (open) close();
          else {
            const checked = ordered.findIndex(item => isAction(item) && !item.disabled && item.selection?.type === "radio" && item.selection.checked);
            openAt(checked >= 0 ? checked : actionIndexes[0] ?? 0);
          }
        }}
        onKeyDown={event => {
          if (open && event.key === "Escape") { event.preventDefault(); event.stopPropagation(); close(); return; }
          if (event.key !== "ArrowDown" && event.key !== "ArrowUp") return;
          event.preventDefault();
          openAt((event.key === "ArrowUp" ? actionIndexes.at(-1) : actionIndexes[0]) ?? 0);
        }}>
        {primaryAction ? <ChevronDown size={15} aria-hidden="true" />
          : triggerContent ?? <>{triggerIcon ?? (triggerText ? null : <span aria-hidden="true">⋯</span>)}{triggerText}</>}
      </StudioButton>
      <AnchoredPopover anchorRef={triggerRef} open={open && !disabled}
        className={["studio-overflow-menu-popover", popoverClassName].filter(Boolean).join(" ")}
        minWidth={minWidth} align={align} onDismiss={() => close(false)}
        onPositioned={() => focusIndexedItem(menuId, activeIndex)}>
        <div id={menuId} className="studio-overflow-menu-list" role="menu" aria-label={menuLabel}
          onBlur={event => {
            // Focus that moves to another control leaves the menu; a removed item's blur has no related target.
            if (event.relatedTarget instanceof Node && !event.currentTarget.contains(event.relatedTarget)) focusedItem.current = null;
          }}
          onKeyDown={event => {
            if (event.key === "Escape" || event.key === "Tab") {
              if (event.key === "Escape") { event.preventDefault(); event.stopPropagation(); }
              close();
              return;
            }
            if (event.key === "Enter" || event.key === " ") {
              if (event.target instanceof HTMLButtonElement) {
                event.preventDefault();
                event.target.click();
              }
              return;
            }
            if (!["ArrowDown", "ArrowUp", "Home", "End"].includes(event.key)) return;
            event.preventDefault();
            if (event.key === "Home") focusMenuItem(actionIndexes[0] ?? 0);
            else if (event.key === "End") focusMenuItem(actionIndexes.at(-1) ?? 0);
            else focusMenuItem(stepEnabledIndex(actionIndexes, activeIndex, event.key === "ArrowDown" ? 1 : -1));
          }}>
          {groups.map(({ label, entries }, groupIndex) => {
            const buttons = entries.map(({ item, index }) => <MenuItem key={isAction(item) ? item.id : index} id={`${menuId}-item-${index}`} item={item}
              active={index === activeIndex} onActivate={activate} onFocus={() => {
                if (isAction(item)) focusedItem.current = { id: item.id, index };
                setActiveIndex(index);
              }} />);
            return label ? <div key={groupIndex} role="group" aria-label={label}>
              <span className="studio-menu-heading" aria-hidden="true">{label}</span>{buttons}
            </div> : <React.Fragment key={groupIndex}>{buttons}</React.Fragment>;
          })}
        </div>
        {notes}
      </AnchoredPopover>
    </div>
  );
}
