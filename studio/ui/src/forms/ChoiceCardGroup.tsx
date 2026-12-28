import React, { useId, useRef } from "react";
import { Check } from "lucide-react";
import "./ChoiceCardGroup.css";

export interface StudioChoiceCardOption<T extends string = string> {
  value: T;
  title: string;
  description?: React.ReactNode;
  icon?: React.ReactNode;
  preview?: React.ReactNode;
  disabled?: boolean;
}

export interface StudioChoiceCardGroupProps<T extends string = string> {
  label: string;
  value: T;
  options: readonly StudioChoiceCardOption<T>[];
  onChange(value: NoInfer<T>): void;
  columns?: 2 | 3 | 4;
  disabled?: boolean;
  className?: string;
}

/**
 * Accessible radio-card selector for structured choices (e.g. New workflow root activity,
 * Settings › Appearance mode). Supports Arrow, Home/End, Space and Enter navigation.
 */
export function StudioChoiceCardGroup<T extends string = string>({
  label,
  value,
  options,
  onChange,
  columns = 2,
  disabled = false,
  className
}: StudioChoiceCardGroupProps<T>) {
  const groupId = `studio-choice-${useId().replace(/[^a-zA-Z0-9_-]/g, "")}`;
  const buttonRefs = useRef<(HTMLButtonElement | null)[]>([]);
  buttonRefs.current.length = options.length;

  const enabledIndices = options
    .map((option, index) => (disabled || option.disabled ? -1 : index))
    .filter(index => index >= 0);

  const selectedIndex = options.findIndex(option => option.value === value && !disabled && !option.disabled);
  const tabStopIndex = selectedIndex >= 0 ? selectedIndex : (enabledIndices[0] ?? -1);

  function selectAndFocus(optionIndex: number) {
    const option = options[optionIndex];
    if (!option || disabled || option.disabled) return;
    buttonRefs.current[optionIndex]?.focus();
    if (option.value !== value) {
      onChange(option.value);
    }
  }

  function handleKeyDown(event: React.KeyboardEvent<HTMLButtonElement>, currentIndex: number) {
    if (enabledIndices.length === 0) return;
    const position = enabledIndices.indexOf(currentIndex);
    if (position < 0) return;

    if (event.key === "ArrowRight" || event.key === "ArrowDown") {
      event.preventDefault();
      selectAndFocus(enabledIndices[(position + 1) % enabledIndices.length]);
    } else if (event.key === "ArrowLeft" || event.key === "ArrowUp") {
      event.preventDefault();
      selectAndFocus(enabledIndices[(position - 1 + enabledIndices.length) % enabledIndices.length]);
    } else if (event.key === "Home") {
      event.preventDefault();
      selectAndFocus(enabledIndices[0]);
    } else if (event.key === "End") {
      event.preventDefault();
      selectAndFocus(enabledIndices[enabledIndices.length - 1]);
    }
  }

  return (
    <div
      role="radiogroup"
      aria-label={label}
      className={["studio-choice-card-group", className].filter(Boolean).join(" ")}
      data-columns={String(columns)}
    >
      {options.map((option, index) => {
        const checked = option.value === value;
        const isDisabled = disabled || Boolean(option.disabled);
        const titleId = `${groupId}-title-${index}`;
        const descriptionId = `${groupId}-desc-${index}`;
        return (
          <button
            key={option.value}
            ref={element => { buttonRefs.current[index] = element; }}
            type="button"
            role="radio"
            aria-checked={checked}
            aria-labelledby={titleId}
            aria-describedby={option.description ? descriptionId : undefined}
            disabled={isDisabled}
            tabIndex={index === tabStopIndex ? 0 : -1}
            className="studio-choice-card"
            data-selected={checked ? "true" : undefined}
            onClick={() => {
              if (!isDisabled && !checked) {
                onChange(option.value);
              }
            }}
            onKeyDown={event => handleKeyDown(event, index)}
          >
            {option.preview ? (
              <div className="studio-choice-card-preview" aria-hidden="true">
                {option.preview}
              </div>
            ) : null}
            <div className="studio-choice-card-header">
              {option.icon ? (
                <span className="studio-choice-card-icon" aria-hidden="true">
                  {option.icon}
                </span>
              ) : null}
              <span id={titleId} className="studio-choice-card-title">{option.title}</span>
              <span className="studio-choice-card-indicator" aria-hidden="true">
                {checked ? <Check size={12} strokeWidth={2.5} /> : null}
              </span>
            </div>
            {option.description ? (
              <span id={descriptionId} className="studio-choice-card-description">{option.description}</span>
            ) : null}
          </button>
        );
      })}
    </div>
  );
}
