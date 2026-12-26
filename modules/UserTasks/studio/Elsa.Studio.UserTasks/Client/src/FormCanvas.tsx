import { useEffect, useRef } from "react";
import { DndContext, KeyboardSensor, PointerSensor, closestCenter, useSensor, useSensors, type DragEndEvent } from "@dnd-kit/core";
import { SortableContext, sortableKeyboardCoordinates, useSortable, verticalListSortingStrategy } from "@dnd-kit/sortable";
import { CSS } from "@dnd-kit/utilities";
import { StudioButton } from "@elsa-workflows/studio-ui";
import { Copy, GripVertical, MoveDown, MoveUp, Trash2 } from "lucide-react";
import { ContributedTaskForm } from "./TaskForm";
import { maximumFields } from "./formDesignerModel";
import { resolveTaskFieldControl, type TaskFieldControlSource } from "./fieldControls";
import type { TaskField } from "./taskApi";

/** A field with an identity that survives a change of its key. */
export interface FieldRow {
  id: string;
  field: TaskField;
}

/** The fields of the form, in the order in which recipients see them. */
export function FormCanvas({ rows, selectedId, disabled, fieldControls, onSelect, onMove, onDuplicate, onRemove }: {
  rows: FieldRow[];
  selectedId?: string;
  disabled: boolean;
  fieldControls: TaskFieldControlSource;
  onSelect(id: string, byKeyboard: boolean): void;
  onMove(from: number, to: number): void;
  onDuplicate(index: number): void;
  onRemove(index: number): void;
}) {
  const lastDragOverId = useRef<string | null>(null);
  const keyboardDrag = useRef(false);
  const keyboardOffset = useRef(0);
  const list = useRef<HTMLDivElement>(null);
  const sensors = useSensors(
    useSensor(PointerSensor, { activationConstraint: { distance: 6 } }),
    useSensor(KeyboardSensor, { coordinateGetter: sortableKeyboardCoordinates })
  );
  const resetDrag = () => {
    lastDragOverId.current = null;
    keyboardDrag.current = false;
    keyboardOffset.current = 0;
  };
  const onDragEnd = ({ active, over }: DragEndEvent) => {
    // Keep the last neighboring row for keyboard drops when the final collision reports the active row.
    const overId = over?.id === active.id && keyboardDrag.current ? lastDragOverId.current : over?.id;
    const from = rows.findIndex(row => row.id === active.id);
    let to = overId == null ? -1 : rows.findIndex(row => row.id === overId);
    if ((to < 0 || to === from) && keyboardDrag.current && keyboardOffset.current) {
      to = Math.max(0, Math.min(rows.length - 1, from + keyboardOffset.current));
    }
    resetDrag();
    if (from >= 0 && to >= 0 && to < rows.length && from !== to) onMove(from, to);
  };

  const remove = (index: number) => {
    onRemove(index);
    // The button that had the focus is gone; continue at the field that takes its place.
    requestAnimationFrame(() => {
      const fields = list.current?.querySelectorAll<HTMLElement>(".user-task-designer__select-field");
      (fields?.[Math.min(index, fields.length - 1)] ?? list.current)?.focus();
    });
  };

  if (!rows.length) return <div ref={list} tabIndex={-1} className="user-task-designer__form-surface user-task-designer__empty"><p>Your form is empty.</p><p>Add a control to start building.</p></div>;
  return <DndContext sensors={sensors} collisionDetection={closestCenter}
    onDragStart={({ activatorEvent }) => { resetDrag(); keyboardDrag.current = activatorEvent.type === "keydown"; }}
    onDragOver={({ active, over }) => { lastDragOverId.current = over && over.id !== active.id ? String(over.id) : null; }}
    onDragEnd={onDragEnd} onDragCancel={resetDrag}>
    <SortableContext items={rows.map(row => row.id)} strategy={verticalListSortingStrategy}>
      <div ref={list} className="user-task-designer__form-surface user-task-designer__field-list" aria-label="Form fields" role="group" onKeyDownCapture={event => {
        if (!keyboardDrag.current) return;
        if (event.key === "ArrowUp") keyboardOffset.current--;
        if (event.key === "ArrowDown") keyboardOffset.current++;
      }}>
        {rows.map((row, index) => <FieldCard key={row.id} row={row} index={index} count={rows.length} selected={row.id === selectedId} disabled={disabled} fieldControls={fieldControls}
          onSelect={byKeyboard => onSelect(row.id, byKeyboard)} onMove={offset => onMove(index, index + offset)} onDuplicate={() => onDuplicate(index)} onRemove={() => remove(index)} />)}
      </div>
    </SortableContext>
  </DndContext>;
}

function FieldCard({ row, index, count, selected, disabled, fieldControls, onSelect, onMove, onDuplicate, onRemove }: {
  row: FieldRow;
  index: number;
  count: number;
  selected: boolean;
  disabled: boolean;
  fieldControls: TaskFieldControlSource;
  onSelect: (byKeyboard: boolean) => void;
  onMove: (offset: number) => void;
  onDuplicate: () => void;
  onRemove: () => void;
}) {
  const { attributes, listeners, node, setNodeRef, transform, transition, isDragging } = useSortable({ id: row.id, disabled });
  // The selection can come from the palette or the list of issues, while the field is out of view.
  useEffect(() => { if (selected) node.current?.scrollIntoView?.({ block: "nearest" }); }, [node, selected]);
  // A panel that opens on a phone takes height from the canvas. That must not hide a selected field that was in view.
  useEffect(() => {
    const canvas = node.current?.closest(".user-task-designer__canvas-scroll");
    if (!selected || !canvas) return;
    let height = canvas.clientHeight;
    const observer = new ResizeObserver(() => {
      const top = node.current!.getBoundingClientRect().top - canvas.getBoundingClientRect().top;
      if (canvas.clientHeight < height && top + node.current!.offsetHeight > 0 && top < height) node.current!.scrollIntoView({ block: "nearest" });
      height = canvas.clientHeight || height;
    });
    observer.observe(canvas);
    return () => observer.disconnect();
  }, [node, selected]);
  const move = (offset: number) => {
    onMove(offset);
    requestAnimationFrame(() => node.current?.scrollIntoView?.({ block: "nearest" }));
  };
  const label = row.field.label.trim() || `Field ${index + 1}`;
  return <article ref={setNodeRef} className={`user-task-designer__field${selected ? " is-selected" : ""}${isDragging ? " is-dragging" : ""}`} style={{ transform: CSS.Transform.toString(transform), transition }}>
    <div className="user-task-designer__field-heading">
      <button type="button" className="user-task-designer__drag-handle" aria-label={`Reorder ${label}`} disabled={disabled} {...attributes} {...listeners}><GripVertical aria-hidden="true" /></button>
      <button type="button" className="user-task-designer__select-field" aria-label={`Select ${label}`} aria-pressed={selected} onClick={event => onSelect(event.detail === 0)}>
        <span>{label}</span><small>{resolveTaskFieldControl(row.field, fieldControls).control?.label ?? row.field.controlId ?? row.field.kind}</small>
      </button>
      <div className="user-task-designer__field-actions" aria-label={`${label} actions`}>
        <StudioButton variant="ghost" title="Move up" aria-label={`Move ${label} up`} disabled={disabled} aria-disabled={index === 0} onClick={() => { if (index > 0) move(-1); }}><MoveUp aria-hidden="true" /></StudioButton>
        <StudioButton variant="ghost" title="Move down" aria-label={`Move ${label} down`} disabled={disabled} aria-disabled={index === count - 1} onClick={() => { if (index < count - 1) move(1); }}><MoveDown aria-hidden="true" /></StudioButton>
        <StudioButton variant="ghost" title="Duplicate field" aria-label={`Duplicate ${label}`} disabled={disabled || count >= maximumFields} onClick={onDuplicate}><Copy aria-hidden="true" /></StudioButton>
        <StudioButton variant="ghost" title="Remove field" aria-label={`Remove ${label}`} disabled={disabled} onClick={onRemove}><Trash2 aria-hidden="true" /></StudioButton>
      </div>
    </div>
    <div className="user-task-designer__field-preview" aria-label={`${label} recipient preview`}>
      <ContributedTaskForm form={{ fields: [row.field] }} value={{}} onChange={() => {}} readOnly errors={{}} controls={fieldControls} />
    </div>
  </article>;
}
