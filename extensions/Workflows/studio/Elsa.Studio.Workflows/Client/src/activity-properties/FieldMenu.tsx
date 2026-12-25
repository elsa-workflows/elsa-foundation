import type { ReactNode, Ref } from "react";
import { OverflowMenu, type OverflowMenuItem } from "@elsa-workflows/studio-ui";

/** What can be done with a field besides editing its value. It stands beside the caption, at the same place for every kind of value. */
export function FieldMenu({ label, items, anchorRef }: {
  label: string;
  items: OverflowMenuItem[];
  /** Where a panel opened from this menu belongs. It doesn't hold the button, so that pressing the button closes the panel. */
  anchorRef?: Ref<HTMLSpanElement>;
}) {
  if (items.length === 0) return null;
  return <span className="wf-field-menu">
    <span ref={anchorRef} />
    <OverflowMenu ariaLabel={`Options for ${label}`} triggerTitle="Options" triggerClassName="wf-field-menu-trigger" minWidth={260} maxHeight={360} items={items} />
  </span>;
}

export function fieldMenuTrigger(container: HTMLElement | null) {
  return container?.querySelector<HTMLButtonElement>(".wf-field-menu-trigger") ?? null;
}

/** Shows a setting of the field that has a value while its section is closed, and opens the section. */
export function DisclosureChip({ ariaLabel, onOpen, children }: { ariaLabel?: string; onOpen(): void; children: ReactNode }) {
  return <button type="button" className="wf-disclosure-chip" aria-label={ariaLabel} onClick={event => {
    // The chip goes away. The focus then stands where it does after opening the section from the menu.
    fieldMenuTrigger(event.currentTarget.closest(".wf-property-row, .wf-output-row"))?.focus();
    onOpen();
  }}>{children}</button>;
}
