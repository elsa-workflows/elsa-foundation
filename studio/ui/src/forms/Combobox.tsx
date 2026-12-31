import { ChevronDown } from "lucide-react";
import { useEffect, useId, useRef, useState, type KeyboardEvent } from "react";
import { AnchoredPopover } from "../overlay/AnchoredPopover";
import { StudioField } from "./Field";

export interface StudioComboboxOption {
  value: string;
  /** Shown in the list, with the value below it unless the label starts with it. The field itself always shows the value. */
  label?: string;
}

/** A text field with a list of common values. It also takes any other text; use a select where only listed values are valid. */
export function StudioCombobox({ label, value, options, onChange, disabled = false, name, placeholder, spellCheck, inputMode, error }: {
  label: string;
  value: string;
  options: readonly StudioComboboxOption[];
  onChange(value: string): void;
  disabled?: boolean;
  name?: string;
  placeholder?: string;
  spellCheck?: boolean;
  inputMode?: "numeric" | "decimal";
  error?: string;
}) {
  const fieldRef = useRef<HTMLDivElement>(null);
  const inputRef = useRef<HTMLInputElement>(null);
  const activeOptionRef = useRef<HTMLDivElement>(null);
  const listboxId = useId();
  const [open, setOpen] = useState(false);
  const [filter, setFilter] = useState("");
  const [activeIndex, setActiveIndex] = useState(-1);
  const search = filter.trim().toLocaleLowerCase();
  const choices = options.filter(option => [option.value, option.label].some(text => text?.toLocaleLowerCase().includes(search)));
  const expanded = open && !disabled && choices.length > 0;
  const activeOption = expanded ? choices[activeIndex] : undefined;

  const showActiveOption = () => { activeOptionRef.current?.scrollIntoView?.({ block: "nearest" }); };
  useEffect(showActiveOption, [activeOption]);

  const openList = (search: string) => {
    setFilter(search);
    setActiveIndex(-1);
    setOpen(true);
  };
  const choose = (option: StudioComboboxOption) => {
    onChange(option.value);
    setOpen(false);
  };
  const handleKeyDown = (event: KeyboardEvent<HTMLInputElement>) => {
    if (event.key === "ArrowDown" || event.key === "ArrowUp") {
      event.preventDefault();
      const last = (expanded ? choices : options).length - 1;
      const current = expanded ? activeIndex : -1;
      if (!expanded) openList("");
      setActiveIndex(event.key === "ArrowDown" ? Math.min(current + 1, last) : current <= 0 ? last : current - 1);
    } else if (event.key === "Enter" && activeOption) {
      event.preventDefault();
      choose(activeOption);
    } else if (event.key === "Escape" && expanded) {
      // Closes the list only, not the panel around the field.
      event.preventDefault();
      event.stopPropagation();
      setOpen(false);
    }
  };

  return <>
    <StudioField ref={fieldRef} label={label} error={error} errorRole="alert" trailing={
      <button
        type="button"
        aria-label={`Show ${label} suggestions`}
        aria-expanded={expanded}
        tabIndex={-1}
        disabled={disabled}
        // Keeps the focus in the field.
        onPointerDown={event => event.preventDefault()}
        onClick={() => {
          inputRef.current?.focus();
          if (expanded) setOpen(false);
          else openList("");
        }}
      ><ChevronDown size={14} aria-hidden /></button>
    }>
      <input
        ref={inputRef}
        type="text"
        name={name}
        role="combobox"
        aria-label={label}
        aria-autocomplete="list"
        aria-haspopup="listbox"
        aria-expanded={expanded}
        aria-controls={expanded ? listboxId : undefined}
        aria-activedescendant={activeOption ? `${listboxId}-${activeIndex}` : undefined}
        value={value}
        disabled={disabled}
        placeholder={placeholder}
        spellCheck={spellCheck}
        inputMode={inputMode}
        autoComplete="off"
        onChange={event => {
          onChange(event.target.value);
          openList(event.target.value);
        }}
        onClick={() => { if (!expanded) openList(""); }}
        // Not at once: a dialog takes the focus back when an element disappears while the focus moves on, which would trap Tab.
        onBlur={() => setTimeout(() => setOpen(false))}
        onKeyDown={handleKeyDown}
      />
    </StudioField>
    <AnchoredPopover
      id={listboxId}
      anchorRef={fieldRef}
      open={expanded}
      role="listbox"
      aria-label={`${label} suggestions`}
      className="studio-combobox-list"
      gap={4}
      maxHeight={280}
      keepAnchorVisible
      // Keeps the focus in the field, also while the list is scrolled by its scrollbar.
      onMouseDown={event => event.preventDefault()}
      // The list gets its height only now, so an option that is active from the start could not be scrolled to before.
      onPositioned={showActiveOption}
      onDismiss={() => setOpen(false)}
    >
      {choices.map((option, index) => <div
        key={option.value}
        id={`${listboxId}-${index}`}
        ref={option === activeOption ? activeOptionRef : undefined}
        role="option"
        aria-selected={option === activeOption}
        onClick={() => choose(option)}
      >
        {option.label ?? option.value}
        {option.label && option.label !== option.value && !option.label.startsWith(`${option.value} `) ? <small>{option.value}</small> : null}
      </div>)}
    </AnchoredPopover>
  </>;
}
