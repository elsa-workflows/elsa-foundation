import { useId, useLayoutEffect, useRef, useState, type KeyboardEvent, type ReactNode } from "react";
import { ChevronDown } from "lucide-react";
import { AnchoredPopover, StudioField, StudioSearchInput } from "@elsa-workflows/studio-ui";
import "./searchablePicker.css";

export interface PickerChoice {
  value: string;
  label: string;
  detail?: string;
}

/** A field whose choices open in a list with a search field, for lists that are long or that can grow while searching. */
export function SearchablePicker({ label, labelledBy, describedBy, text, dialogLabel, searchLabel, listLabel, value, choicesFor, header, noteFor, disabled = false, busy = false, onChoose }: {
  label: ReactNode;
  /** Elements that name the field together with its label. */
  labelledBy?: string;
  describedBy?: string;
  /** The current choice as the closed field shows it. */
  text: string;
  dialogLabel: string;
  searchLabel: string;
  listLabel: string;
  value: string;
  choicesFor(search: string): PickerChoice[];
  header?: ReactNode;
  noteFor?(search: string): ReactNode;
  disabled?: boolean;
  /** The choices can't be shown yet. The field stays focusable, so that a choice that starts loading doesn't lose the focus. */
  busy?: boolean;
  onChoose(choice: PickerChoice, search: string): void;
}) {
  const id = useId();
  const trigger = useRef<HTMLButtonElement>(null);
  const search = useRef<HTMLInputElement>(null);
  const [open, setOpen] = useState(false);
  const [query, setQuery] = useState("");
  const [activeIndex, setActiveIndex] = useState(0);
  const choices = open ? choicesFor(query.trim()) : [];
  const active = choices[Math.min(activeIndex, choices.length - 1)];
  const note = open ? noteFor?.(query.trim()) : null;
  const optionId = (choice: PickerChoice) => `${id}-${choice.value}`;

  const activeId = active && optionId(active);
  const showActive = () => { if (activeId) document.getElementById(activeId)?.scrollIntoView?.({ block: "nearest" }); };
  useLayoutEffect(showActive, [activeId, query]);

  const toggle = () => {
    if (busy) return;
    setQuery("");
    setActiveIndex(Math.max(0, choicesFor("").findIndex(choice => choice.value === value)));
    setOpen(!open);
  };
  const choose = (choice: PickerChoice) => {
    trigger.current?.focus();
    setOpen(false);
    onChoose(choice, query.trim());
  };
  const onSearchKeyDown = (event: KeyboardEvent) => {
    if (event.key === "Enter") {
      event.preventDefault();
      if (active) choose(active);
    } else if (event.key === "Tab" && !(event.shiftKey && header)) {
      // The popover stands at the end of the page; from the field, Tab goes on where the author left it.
      trigger.current?.focus();
      setOpen(false);
    } else if (event.key === "ArrowDown" || event.key === "ArrowUp") {
      event.preventDefault();
      setActiveIndex(Math.min(Math.max(choices.indexOf(active) + (event.key === "ArrowDown" ? 1 : -1), 0), choices.length - 1));
    }
  };

  // The popover closes itself on Escape. Marked as handled here, the key doesn't close the panel around it as well.
  return <div onKeyDown={event => { if (open && event.key === "Escape") event.preventDefault(); }}>
    <StudioField label={label} labelId={`${id}-label`} controlId={`${id}-field`} disabled={disabled}>
      <button ref={trigger} id={`${id}-field`} type="button" className="wf-picker-trigger" data-studio-field-control="" disabled={disabled} aria-disabled={busy || undefined}
        aria-labelledby={[labelledBy, `${id}-label`, `${id}-value`].filter(Boolean).join(" ")} aria-describedby={describedBy} aria-haspopup="dialog" aria-expanded={open} onClick={toggle}>
        <span id={`${id}-value`}>{text}</span><ChevronDown size={14} aria-hidden="true" />
      </button>
    </StudioField>
    <AnchoredPopover anchorRef={trigger} open={open} role="dialog" aria-label={dialogLabel} className="wf-picker-popover" minWidth={260}
      onDismiss={() => setOpen(false)} onPositioned={() => { search.current?.focus(); showActive(); }}>
      {header}
      <StudioSearchInput ref={search} role="combobox" aria-label={searchLabel} placeholder={searchLabel}
        aria-expanded aria-controls={`${id}-choices`} aria-autocomplete="list" aria-activedescendant={activeId}
        value={query} onChange={event => { setQuery(event.target.value); setActiveIndex(0); }} onKeyDown={onSearchKeyDown} />
      <ul id={`${id}-choices`} role="listbox" aria-label={listLabel}>
        {choices.map(choice => <li key={choice.value} id={optionId(choice)} role="option" aria-selected={choice.value === value}
          data-active={choice === active || undefined} onClick={() => choose(choice)}>
          <span>{choice.label}</span>{choice.detail ? <> <small>{choice.detail}</small></> : null}</li>)}
      </ul>
      {note ? <p role="status">{note}</p> : null}
    </AnchoredPopover>
  </div>;
}
