import React, { useId, useRef } from "react";
import { readDisclosureState, useDisclosureState } from "../disclosure/useDisclosureState";
import { StudioResizeHandle } from "../layout/ResizeHandle";
import "./ResizableColumns.css";

const minimumWidth = 48;
const maximumWidth = 800;
const keyboardStep = 8;

const clamp = (width: number) => Math.round(Math.min(maximumWidth, Math.max(minimumWidth, width)));

type ColumnWidths<Id extends string> = Record<Id, number>;

export interface StudioColumnWidths<Id extends string> {
  /** Set on the table: gives each column its width as `--column-<id>`. */
  style: React.CSSProperties;
  width(id: Id): number;
  resize(id: Id, width: number): void;
  reset(id: Id): void;
}

function isWidths(value: unknown): value is Partial<ColumnWidths<string>> {
  return typeof value === "object" && value !== null && Object.values(value).every(width => typeof width === "number");
}

/**
 * Column widths that the user can change, remembered in this browser under `persistKey`. The caller's grid uses them as
 * `grid-template-columns: var(--column-time) … minmax(200px, 1fr)`. Leave one column flexible, so the table fills its space.
 */
export function useStudioColumnWidths<Id extends string>(persistKey: string, defaults: ColumnWidths<Id>): StudioColumnWidths<Id> {
  const key = `${persistKey}.columns`;
  const [changed, setChanged] = useDisclosureState<Partial<ColumnWidths<string>>>(key, {}, isWidths);
  // Another table with the same key may have stored a width since.
  const latest = () => readDisclosureState(key, changed, isWidths);
  const width = (id: Id) => clamp(changed[id] ?? defaults[id]);
  return {
    style: Object.fromEntries((Object.keys(defaults) as Id[]).map(id => [`--column-${id}`, `${width(id)}px`])),
    width,
    resize: (id, next) => setChanged({ ...latest(), [id]: clamp(next) }),
    reset: id => {
      const { [id]: _, ...others } = latest();
      setChanged(others);
    }
  };
}

/**
 * A column header with a handle on its edge. Drag it, or focus it and use Left, Right, Home and End. A double-click or
 * Enter brings back the default width.
 */
export function StudioResizableColumnHeader<Id extends string>({ columns, id, label }: {
  columns: StudioColumnWidths<Id>;
  id: Id;
  label: string;
}) {
  const headerId = useId();
  const drag = useRef<{ pointerId: number; x: number; width: number } | null>(null);
  const width = columns.width(id);

  const endDrag = () => { drag.current = null; };

  return <span id={headerId} role="columnheader" className="studio-resizable-column" aria-label={label}>
    <span className="studio-resizable-column-label">{label}</span>
    <StudioResizeHandle
      orientation="vertical"
      label={`Resize ${label} column`}
      controls={headerId}
      value={width}
      min={minimumWidth}
      max={maximumWidth}
      onPointerDown={event => {
        if (event.button !== 0) return;
        event.currentTarget.setPointerCapture(event.pointerId);
        drag.current = { pointerId: event.pointerId, x: event.clientX, width };
      }}
      onPointerMove={event => {
        if (drag.current?.pointerId === event.pointerId) columns.resize(id, drag.current.width + event.clientX - drag.current.x);
      }}
      onPointerUp={endDrag}
      onPointerCancel={endDrag}
      onLostPointerCapture={endDrag}
      onDoubleClick={() => columns.reset(id)}
      onKeyDown={event => {
        if (event.altKey || event.ctrlKey || event.metaKey) return;
        const next = { ArrowLeft: width - keyboardStep, ArrowRight: width + keyboardStep, Home: minimumWidth, End: maximumWidth }[event.key];
        if (next === undefined && event.key !== "Enter") return;
        event.preventDefault();
        if (next === undefined) columns.reset(id);
        else columns.resize(id, next);
        // The focused handle moves with the edge, possibly out of a table that scrolls.
        const handle = event.currentTarget;
        requestAnimationFrame(() => handle.scrollIntoView({ block: "nearest", inline: "nearest" }));
      }}
    />
  </span>;
}
