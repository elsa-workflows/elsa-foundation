import React, { useId } from "react";
import { ChevronDown } from "lucide-react";
import { OverflowMenu } from "../disclosure/OverflowMenu";
import type { OverflowMenuItem } from "../disclosure/types";
import "./ToolbarControls.css";

export interface StudioToolbarSelectProps {
  label: string;
  value: string;
  options: readonly { value: string; label: string }[];
  onChange(value: string): void;
  allLabel?: string;
  disabled?: boolean;
  className?: string;
  id?: string;
  name?: string;
  selectRef?: React.Ref<HTMLSelectElement>;
}

/**
 * Compact single-row toolbar dropdown formatted as `Label: Value ▾`.
 * Uses a native `<select>` so keyboard navigation, screen readers, mobile pickers and Playwright
 * `selectOption` work identically across themes while staying locked to `--studio-control-height`.
 */
export function StudioToolbarSelect({
  label,
  value,
  options,
  onChange,
  allLabel,
  disabled = false,
  className,
  id,
  name,
  selectRef
}: StudioToolbarSelectProps) {
  const generatedId = useId();
  const selectId = id ?? generatedId;
  const hasEmptyInOptions = options.some(option => option.value === "");
  const resolvedOptions = allLabel !== undefined && !hasEmptyInOptions
    ? [{ value: "", label: allLabel }, ...options]
    : options;
  const hasEmptyOption = resolvedOptions.some(option => option.value === "");
  const selected = resolvedOptions.find(option => option.value === value);
  const selectedLabel = selected?.label ?? (value || allLabel || resolvedOptions[0]?.label || "");
  const active = hasEmptyOption && value !== "";

  return (
    <div
      className={["studio-toolbar-select", className].filter(Boolean).join(" ")}
      data-active={active ? "true" : undefined}
      data-disabled={disabled ? "true" : undefined}
    >
      <label htmlFor={selectId} className="studio-toolbar-select-label">{label}</label>
      <span className="studio-toolbar-select-colon" aria-hidden="true">:</span>
      <span className="studio-toolbar-select-value" aria-hidden="true">{selectedLabel}</span>
      <ChevronDown size={14} className="studio-toolbar-select-chevron" aria-hidden="true" />
      <select
        ref={selectRef}
        id={selectId}
        name={name}
        className="studio-toolbar-select-native"
        value={value}
        disabled={disabled}
        onChange={event => onChange(event.currentTarget.value)}
      >
        {resolvedOptions.map(option => (
          <option key={option.value} value={option.value}>{option.label}</option>
        ))}
      </select>
    </div>
  );
}

export interface StudioToolbarMenuProps {
  label: string;
  valueLabel?: string;
  items: readonly OverflowMenuItem[];
  icon?: React.ReactNode;
  align?: "start" | "end";
  disabled?: boolean;
  className?: string;
  ariaLabel?: string;
  minWidth?: number;
  notes?: React.ReactNode;
}

/**
 * Compact toolbar menu button aligned to `--studio-control-height` and `--studio-radius`.
 * Displays either `Label ▾` or `Label: Value ▾` with an optional leading icon.
 */
export function StudioToolbarMenu({
  label,
  valueLabel,
  items,
  icon,
  align = "start",
  disabled = false,
  className,
  ariaLabel,
  minWidth,
  notes
}: StudioToolbarMenuProps) {
  const triggerAriaLabel = ariaLabel ?? (valueLabel ? `${label}: ${valueLabel}` : label);
  const triggerContent = (
    <>
      {icon ? <span className="studio-toolbar-menu-icon" aria-hidden="true">{icon}</span> : null}
      {valueLabel ? (
        <>
          <span className="studio-toolbar-menu-label">
            {label}
            <span aria-hidden="true">:</span>
          </span>
          <span className="studio-toolbar-menu-value">{valueLabel}</span>
        </>
      ) : (
        <span className="studio-toolbar-menu-text">{label}</span>
      )}
      <ChevronDown size={14} className="studio-toolbar-menu-chevron" aria-hidden="true" />
    </>
  );

  return (
    <OverflowMenu
      items={items}
      size="md"
      align={align}
      disabled={disabled}
      minWidth={minWidth}
      notes={notes}
      ariaLabel={triggerAriaLabel}
      menuLabel={label}
      triggerTitle={triggerAriaLabel}
      triggerClassName={["studio-toolbar-menu-trigger", className].filter(Boolean).join(" ")}
      triggerContent={triggerContent}
    />
  );
}
