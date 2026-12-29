import { useId, useRef, useState, type KeyboardEvent } from "react";
import { ChevronDown } from "lucide-react";
import { AnchoredPopover, StudioField, StudioRadioGroup, StudioSearchInput } from "@elsa-workflows/studio-ui";
import type { ArgumentType } from "../workflow-model/workflowTypes";
import { collectionKindLabels, describeType } from "./declarations";
import type { DeclarationOption, DeclarationOptions } from "./useDeclarationOptions";

/** The type and whether there is one value of it or a collection, as one choice: "List of String". */
export function TypeField({ type, options, onChange }: {
  type: ArgumentType;
  options: DeclarationOptions;
  onChange(type: ArgumentType): void;
}) {
  const id = useId();
  const trigger = useRef<HTMLButtonElement>(null);
  const search = useRef<HTMLInputElement>(null);
  const [open, setOpen] = useState(false);
  const [query, setQuery] = useState("");
  const [activeIndex, setActiveIndex] = useState(0);
  const text = query.trim();
  const choices: DeclarationOption[] = options.types
    ? options.types.filter(option => option.label.toLowerCase().includes(text.toLowerCase()))
    : text ? [{ value: text, label: text }] : [];
  const active = choices[Math.min(activeIndex, choices.length - 1)];
  const kinds = options.collectionKindsFor(type.alias);
  const optionId = (option: DeclarationOption) => `${id}-${option.value}`;

  const toggle = () => {
    setQuery("");
    setActiveIndex(Math.max(0, options.types?.findIndex(option => option.value === type.alias) ?? 0));
    setOpen(!open);
  };
  const choose = (alias: string) => {
    const supported = options.collectionKindsFor(alias);
    trigger.current?.focus();
    setOpen(false);
    onChange({ alias, collectionKind: supported.includes(type.collectionKind) ? type.collectionKind : supported[0] ?? "Single" });
  };
  const onSearchKeyDown = (event: KeyboardEvent) => {
    if (event.key === "Enter") {
      event.preventDefault();
      if (active) choose(active.value);
    } else if (event.key === "ArrowDown" || event.key === "ArrowUp") {
      event.preventDefault();
      const next = Math.min(Math.max(choices.indexOf(active) + (event.key === "ArrowDown" ? 1 : -1), 0), choices.length - 1);
      setActiveIndex(next);
      if (choices[next]) document.getElementById(optionId(choices[next]))?.scrollIntoView({ block: "nearest" });
    }
  };

  // The popover closes itself on Escape. Marked as handled here, the key doesn't close the panel around it as well.
  return <div onKeyDown={event => { if (open && event.key === "Escape") event.preventDefault(); }}>
    <StudioField label="Type" labelId={`${id}-label`} controlId={`${id}-type`}>
      <button ref={trigger} id={`${id}-type`} type="button" className="wf-type-trigger" data-studio-field-control=""
        aria-labelledby={`${id}-label ${id}-value`} aria-haspopup="dialog" aria-expanded={open} onClick={toggle}>
        <span id={`${id}-value`}>{describeType(type, options)}</span><ChevronDown size={14} aria-hidden="true" />
      </button>
    </StudioField>
    <AnchoredPopover anchorRef={trigger} open={open} role="dialog" aria-label="Choose a type" className="wf-type-popover" minWidth={260}
      onDismiss={() => setOpen(false)} onPositioned={() => search.current?.focus()}>
      {kinds.length > 1 ? <StudioRadioGroup inline label="One value or a collection" value={type.collectionKind}
        options={kinds.map(kind => ({ value: kind, label: collectionKindLabels[kind] }))}
        onChange={collectionKind => onChange({ ...type, collectionKind })} /> : null}
      <StudioSearchInput ref={search} role="combobox" aria-label={options.types ? "Search types" : "Type name"} placeholder={options.types ? "Search types" : "Type name"}
        aria-expanded aria-controls={`${id}-types`} aria-autocomplete="list" aria-activedescendant={active ? optionId(active) : undefined}
        value={query} onChange={event => { setQuery(event.target.value); setActiveIndex(0); }} onKeyDown={onSearchKeyDown} />
      <ul id={`${id}-types`} role="listbox" aria-label="Types">
        {choices.map(option => <li key={option.value} id={optionId(option)} role="option" aria-selected={option.value === type.alias}
          data-active={option === active || undefined} onClick={() => choose(option.value)}>{option.label}</li>)}
      </ul>
      {choices.length === 0 && options.types ? <p className="wf-muted">No type with that name.</p> : null}
    </AnchoredPopover>
  </div>;
}
