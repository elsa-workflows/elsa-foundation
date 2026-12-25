import { StudioButton } from "@elsa-workflows/studio-ui";
import { graphBoundaryCompleteTypeKey } from "../workflow-model/workflowAdapter";
import { useEffect, useId, useRef, useState, type DragEvent, type KeyboardEvent, type MouseEvent, type ReactNode, type RefObject } from "react";
import type { Node } from "@xyflow/react";
import { AlertTriangle, ArrowDown, ArrowUp, ChevronRight, Copy, Eye, Plus, Power, Trash2 } from "lucide-react";
import { renderActivityIcon } from "../activities/activityIconView";
import { getAvailabilityStateLabel } from "../activity-availability/activityAvailability";
import { activityDragDataType } from "../editor/constants";
import type { WorkflowNodeAvailabilityLookup } from "../editor/editorTypes";
import { WorkflowNodeRuntimeBadges } from "./WorkflowNodeRuntimeBadges";
import { WorkflowStatusBadge } from "../shared/WorkflowStatusBadge";
import { ExecutionActivityPulse } from "../runs/activities/ExecutionMotionPulse";
import { resolveNodeActivityVisual } from "./workflowNodeVisual";
import { isTechnicalActivityLabel } from "../activities/technicalActivityLabel";
import { shortTypeName as formatShortTypeName } from "../shared/workflowFormatting";
import type { ActivityCardPreview, ChildSlot, WorkflowNodeData } from "../workflow-model/workflowAdapter";
import { useSequenceActivityPreviewPreference } from "./sequencePreviewPreference";
import "./sequenceDesigner.css";
import { NodeCollectionActions } from "./NodeSlotBadges";
import type { CollectionSlotAction } from "./contexts";

export const sequenceNodeDragDataType = "application/x-elsa-sequence-node";

interface SequenceDesignerBaseProps {
  nodes: Node<WorkflowNodeData>[];
  selectedNodeId: string | null;
  canvasRef: RefObject<HTMLDivElement | null>;
  onSelect(id: string | null): void;
  onSelectMany?(ids: string[], primary: string): void;
  onOpenSlot?(ownerNodeId: string, ownerLabel: string, slot: ChildSlot): void;
  onAddCollectionItem?: CollectionSlotAction;
  availabilityLookup?: WorkflowNodeAvailabilityLookup;
  children?: ReactNode;
}

export interface ReadOnlySequenceDesignerProps extends SequenceDesignerBaseProps {
  readOnly: true;
  onInsert?: never;
  onDropActivity?: never;
  onMove?: never;
  onDelete?: never;
  onDuplicate?: never;
  onSetWorkflowStart?: never;
  onContextMenu?: never;
}

interface SequenceDesignerEditProps {
  onInsert(index: number, anchor: { clientX: number; clientY: number }): void;
  onDropActivity(activityVersionId: string, index: number): void;
  onMove(nodeId: string, boundaryIndex: number): void;
  onDelete(nodeIds: string[]): void;
  onDuplicate?(nodeId: string): void;
  onSetWorkflowStart?(nodeId: string, enabled: boolean): void;
  /** A right-click on a step, or on the canvas around the steps. */
  onContextMenu?(event: MouseEvent, nodeId: string | null): void;
}

export type EditableSequenceDesignerProps = SequenceDesignerBaseProps & SequenceDesignerEditProps & { readOnly?: false };
export type DynamicReadOnlySequenceDesignerProps = SequenceDesignerBaseProps & SequenceDesignerEditProps & { readOnly: boolean };

export type SequenceDesignerProps = ReadOnlySequenceDesignerProps | EditableSequenceDesignerProps | DynamicReadOnlySequenceDesignerProps;

export function SequenceDesigner({
  nodes,
  selectedNodeId,
  readOnly,
  canvasRef,
  onSelect,
  onSelectMany,
  onInsert,
  onDropActivity,
  onMove,
  onDelete,
  onDuplicate,
  onSetWorkflowStart,
  onContextMenu,
  onOpenSlot,
  onAddCollectionItem,
  availabilityLookup,
  children
}: SequenceDesignerProps) {
  const [previewEnabled, setPreviewEnabled] = useSequenceActivityPreviewPreference();
  const [rovingNodeId, setRovingNodeId] = useState(() => selectedNodeId ?? nodes[0]?.id ?? null);
  const previousSelectedNodeId = useRef(selectedNodeId);
  const selectionAnchor = useRef<string | null>(selectedNodeId);
  const selectionSignature = JSON.stringify([selectedNodeId, nodes.filter(node => node.selected).map(node => node.id)]);
  const observedSelection = useRef(selectionSignature);
  const emittedSelection = useRef<string | null>(null);
  if (observedSelection.current !== selectionSignature) {
    // History and scope navigation restore selection independently of this mounted component.
    // Reconstruct a range's opposite endpoint; keep the pointer anchor for our own gestures.
    if (emittedSelection.current !== selectionSignature) {
      const selected = nodes.filter(node => node.selected);
      selectionAnchor.current = selectedNodeId === selected[0]?.id ? selected.at(-1)?.id ?? selectedNodeId : selected[0]?.id ?? selectedNodeId;
    }
    observedSelection.current = selectionSignature;
    emittedSelection.current = null;
  }
  const selectMany = (ids: string[], primary: string) => {
    emittedSelection.current = JSON.stringify([ids.includes(primary) ? primary : ids.at(-1) ?? null, nodes.filter(node => ids.includes(node.id)).map(node => node.id)]);
    onSelectMany?.(ids, primary);
  };

  useEffect(() => {
    const selectionChanged = previousSelectedNodeId.current !== selectedNodeId;
    previousSelectedNodeId.current = selectedNodeId;
    const selectedExists = selectedNodeId !== null && nodes.some(node => node.id === selectedNodeId);
    const rovingExists = nodes.some(node => node.id === rovingNodeId);
    const next = selectionChanged && selectedExists
      ? selectedNodeId
      : rovingExists ? rovingNodeId : selectedExists ? selectedNodeId : nodes[0]?.id ?? null;
    if (next !== rovingNodeId) setRovingNodeId(next);
  }, [nodes, rovingNodeId, selectedNodeId]);

  const selectStep = (index: number, event?: MouseEvent<HTMLButtonElement> | KeyboardEvent<HTMLButtonElement>) => {
    const node = nodes[index];
    if (!node) return;

    setRovingNodeId(node.id);
    if (!onSelectMany) { onSelect(node.id); return; }
    if (event?.shiftKey) {
      const anchor = nodes.findIndex(item => item.id === selectionAnchor.current);
      const start = anchor < 0 ? index : anchor;
      selectMany(nodes.slice(Math.min(start, index), Math.max(start, index) + 1).map(item => item.id), node.id);
    } else if (event?.ctrlKey || event?.metaKey) {
      selectionAnchor.current = node.id;
      const ids = nodes.filter(item => item.id === node.id ? !item.selected : item.selected).map(item => item.id);
      selectMany(ids, node.id);
    } else {
      selectionAnchor.current = node.id;
      selectMany([node.id], node.id);
    }
  };

  const insertAt = (index: number, event: MouseEvent<HTMLButtonElement>) => {
    const rect = event.currentTarget.getBoundingClientRect();
    onInsert?.(index, {
      clientX: event.clientX || rect.left + rect.width / 2,
      clientY: event.clientY || rect.top + rect.height / 2
    });
  };

  const handleBoundaryDragOver = (event: DragEvent<HTMLButtonElement>) => {
    if (readOnly) {
      event.dataTransfer.dropEffect = "none";
      return;
    }
    event.preventDefault();
    event.dataTransfer.dropEffect = Array.from(event.dataTransfer.types).includes(sequenceNodeDragDataType) ? "move" : "copy";
  };

  const handleBoundaryDrop = (index: number, event: DragEvent<HTMLButtonElement>) => {
    event.preventDefault();
    if (readOnly) return;

    const draggedNodeId = event.dataTransfer.getData(sequenceNodeDragDataType);
    if (draggedNodeId) {
      if (nodes.some(node => node.id === draggedNodeId)) onMove?.(draggedNodeId, index);
      return;
    }

    const activityVersionId = event.dataTransfer.getData(activityDragDataType) ||
      (Array.from(event.dataTransfer.types).includes("text/plain") ? event.dataTransfer.getData("text/plain") : "");
    if (activityVersionId) onDropActivity?.(activityVersionId, index);
  };

  const boundary = (index: number, label: string, isEmpty = false, isEnd = false) => !readOnly ? (
    <StudioButton
      key={`boundary-${index}`}
      type="button"
      className={`wf-sequence-insert${isEmpty ? " wf-sequence-insert-empty" : ""}${isEnd ? " wf-sequence-insert-end" : ""}`}
      data-sequence-insert-index={index}
      aria-label={label}
      title={label}
      onClick={event => insertAt(index, event)}
      onDragOver={handleBoundaryDragOver}
      onDrop={event => handleBoundaryDrop(index, event)}
    >
      <Plus size={14} aria-hidden="true" />
      {isEmpty ? <span>Add first step</span> : isEnd ? <span>Add step</span> : null}
    </StudioButton>
  ) : null;

  return (
    <div ref={canvasRef} className="wf-sequence-designer" tabIndex={-1} aria-label="Sequence canvas" onClick={event => {
      if (readOnly && event.target instanceof Element && !event.target.closest(".wf-sequence-item, button")) onSelect(null);
    }} onContextMenu={onContextMenu ? event => {
      const target = event.target as Element;
      // The picker for a new activity is open on top of the canvas and keeps the browser's own menu.
      if (target.closest(".wf-connect-menu")) return;
      onContextMenu(event, target.closest(".wf-sequence-item")?.querySelector<HTMLElement>(":scope > .wf-sequence-step")?.dataset.id ?? null);
    } : undefined}>
      <header className="wf-sequence-heading">
        <span className="wf-sequence-mode-pill">Sequence · runs top to bottom</span>
        <StudioButton type="button" className="wf-sequence-preview-setting" aria-label="Preview activities" aria-pressed={previewEnabled}
          title={previewEnabled ? "Hide previews for all sequence activities" : "Show previews for all sequence activities"}
          onClick={() => setPreviewEnabled(!previewEnabled)}>
          <Eye size={14} aria-hidden="true" />
          <span>Preview activities</span>
        </StudioButton>
      </header>

      <div className="wf-sequence-content">
        {nodes.length === 0 ? (
          <section className="wf-sequence-empty" aria-label="Empty sequence">
            <span className="wf-sequence-empty-icon" aria-hidden="true"><Plus size={22} /></span>
            <h3>No steps yet</h3>
            <p>{readOnly ? "This sequence has no steps." : "Add an activity to start this sequence."}</p>
            {boundary(0, "Add the first step", true)}
          </section>
        ) : (
          <div className="wf-sequence-list" role="list" aria-label="Sequence steps">
            {nodes.map((node, index) => (
              <div className="wf-sequence-group" key={node.id} role="presentation">
                {boundary(index, insertionLabel(nodes, index))}
                <SequenceStep
                  node={node}
                  index={index}
                  selected={onSelectMany ? !!node.selected : selectedNodeId === node.id}
                  readOnly={!!readOnly}
                  tabIndex={rovingNodeId === node.id ? 0 : -1}
                  listSize={nodes.length}
                  onSelect={event => selectStep(index, event)}
                  onExtendSelection={(targetIndex, event) => selectStep(targetIndex, event)}
                  onFocus={() => setRovingNodeId(node.id)}
                  onMove={boundaryIndex => onMove?.(node.id, boundaryIndex)}
                  onDelete={() => onDelete?.([node.id])}
                  onDeleteSelection={() => onDelete?.(node.selected ? nodes.filter(step => step.selected).map(step => step.id) : [node.id])}
                  onDuplicate={onDuplicate ? () => onDuplicate(node.id) : undefined}
                  onSetWorkflowStart={onSetWorkflowStart ? enabled => onSetWorkflowStart(node.id, enabled) : undefined}
                  onOpenSlot={onOpenSlot}
                  onAddCollectionItem={readOnly ? undefined : onAddCollectionItem}
                  availabilityLookup={availabilityLookup}
                  previewEnabled={previewEnabled}
                />
                {index < nodes.length - 1 && node.data.activityTypeKey !== graphBoundaryCompleteTypeKey ? (
                  <div className="wf-sequence-connector" aria-hidden="true"><ArrowDown size={15} /></div>
                ) : null}
              </div>
            ))}
            <div className="wf-sequence-group" role="presentation">
              {boundary(nodes.length, insertionLabel(nodes, nodes.length), false, true)}
            </div>
          </div>
        )}
      </div>
      {children}
    </div>
  );
}

function SequenceStep({
  node,
  index,
  selected,
  readOnly,
  tabIndex,
  listSize,
  onSelect,
  onFocus,
  onExtendSelection,
  onMove,
  onDelete,
  onDeleteSelection,
  onDuplicate,
  onSetWorkflowStart,
  onOpenSlot,
  onAddCollectionItem,
  availabilityLookup,
  previewEnabled
}: {
  node: Node<WorkflowNodeData>;
  index: number;
  selected: boolean;
  readOnly: boolean;
  tabIndex: number;
  listSize: number;
  onSelect(event?: MouseEvent<HTMLButtonElement> | KeyboardEvent<HTMLButtonElement>): void;
  onFocus(): void;
  onExtendSelection(index: number, event: KeyboardEvent<HTMLButtonElement>): void;
  onMove(boundaryIndex: number): void;
  onDelete(): void;
  onDeleteSelection(): void;
  onDuplicate?: () => void;
  onSetWorkflowStart?: (enabled: boolean) => void;
  onOpenSlot?: SequenceDesignerProps["onOpenSlot"];
  onAddCollectionItem?: CollectionSlotAction;
  availabilityLookup?: WorkflowNodeAvailabilityLookup;
  previewEnabled: boolean;
}) {
  const { data } = node;
  const { icon, fallback, tone } = resolveNodeActivityVisual(data);
  const availability = availabilityLookup?.({ activityVersionId: data.activityVersionId, activityTypeKey: data.activityTypeKey }) ?? null;
  const availabilityLabel = data.ghost ? "Activity unavailable in this environment" : availability ? `No longer available for new use · ${getAvailabilityStateLabel(availability.state)}` : null;
  const title = sequenceCardTitle(data);
  const typeLabel = sequenceTypeCaption(data);
  const summary = data.summary?.trim() || data.description?.trim();
  const status = data.runtime?.status;
  const statusId = useId();

  const onCardDragStart = (event: DragEvent<HTMLButtonElement>) => {
    if (readOnly) {
      event.preventDefault();
      return;
    }
    event.dataTransfer.effectAllowed = "move";
    event.dataTransfer.setData(sequenceNodeDragDataType, node.id);
    event.dataTransfer.setData("text/plain", node.id);
  };

  const focusRelativeStep = (event: KeyboardEvent<HTMLButtonElement>, targetIndex: number) => {
    event.preventDefault();
    const steps = event.currentTarget.closest(".wf-sequence-list")?.querySelectorAll<HTMLButtonElement>(".wf-sequence-step");
    steps?.item(targetIndex)?.focus();
    if (event.shiftKey) onExtendSelection(targetIndex, event);
  };

  const handleKeyDown = (event: KeyboardEvent<HTMLButtonElement>) => {
    if (event.key === "ArrowUp") return focusRelativeStep(event, Math.max(0, index - 1));
    if (event.key === "ArrowDown") return focusRelativeStep(event, Math.min(listSize - 1, index + 1));
    if (event.key === "Home") return focusRelativeStep(event, 0);
    if (event.key === "End") return focusRelativeStep(event, listSize - 1);
    if (event.key === "Enter" || event.key === " ") {
      event.preventDefault();
      onSelect(event);
      return;
    }
    if (!readOnly && (event.key === "Delete" || event.key === "Backspace")) {
      event.preventDefault();
      event.stopPropagation();
      onDeleteSelection();
    }
  };

  return (
    <article className={`wf-sequence-item${selected ? " is-selected" : ""}${availability ? " wf-sequence-unavailable" : ""}${data.runtime ? " wf-sequence-runtime" : ""}${data.runtime?.hasBlockingIncident ? " faulted" : ""}`} role="listitem" data-icon={icon} data-tone={tone} title={availabilityLabel ?? undefined}>
      <ExecutionActivityPulse pulse={data.executionPulse} status={data.runtime?.status} />
      <StudioButton
        type="button"
        variant={data.runtime ? "ghost" : undefined}
        className="wf-sequence-step"
        data-id={node.id}
        data-graph-node-id={node.id}
        data-runtime-node-id={data.runtimeNodeId ?? node.id}
        data-selected={String(selected)}
        data-index={index}
        aria-pressed={selected}
        aria-label={`${index + 1}. ${title}${availabilityLabel ? `, ${availabilityLabel}` : ""}`}
        aria-describedby={status ? statusId : undefined}
        tabIndex={tabIndex}
        draggable={!readOnly}
        onClick={onSelect}
        onFocus={onFocus}
        onKeyDown={handleKeyDown}
        onDragStart={onCardDragStart}
      >
        <span className="wf-sequence-icon wf-activity-icon" data-icon={icon} data-tone={tone} aria-hidden="true">
          {renderActivityIcon(icon, fallback)}
        </span>
        <span className="wf-sequence-step-copy">
          <span className="wf-sequence-step-heading">
            <span className="wf-sequence-title-row">
              <span className="wf-sequence-title">{title}</span>
              {availabilityLabel ? <span className="wf-sequence-availability" role="img" aria-label={availabilityLabel}><AlertTriangle size={14} aria-hidden="true" /></span> : null}
            </span>
            {status ? <span className="wf-sequence-status" id={statusId}><WorkflowStatusBadge status={status} /></span> : null}
          </span>
          {typeLabel && typeLabel !== title ? <span className="wf-sequence-type">{typeLabel}</span> : null}
          {data.activityTypeKey === graphBoundaryCompleteTypeKey ? <span className="wf-sequence-summary" title="Completes the nearest reusable activity and cancels the rest of its body. No outgoing continuation runs.">Ends reusable activity</span> : summary ? <span className="wf-sequence-summary">{summary}</span> : null}
        </span>
      </StudioButton>

      {data.childSlots.length || (!readOnly && data.collectionSlots?.length) ? (
        <div className="wf-sequence-slots" aria-label={`${data.label} child slots`}>
          {data.childSlots.length > 0 && <SequenceSlotList slots={data.childSlots} previews={data.childPreviews} previewEnabled={previewEnabled}
            onOpen={onOpenSlot ? slot => onOpenSlot(node.id, data.label, slot) : undefined} />}
          {!readOnly ? <NodeCollectionActions ownerNodeId={node.id} collections={data.collectionSlots} onAdd={onAddCollectionItem} className="wf-sequence-slot" /> : null}
        </div>
      ) : null}

      <WorkflowNodeRuntimeBadges data={data} className="wf-sequence-runtime-strip" includeStatus={false} />

      {selected && !readOnly ? (
        <div className="wf-sequence-actions" aria-label={`${data.label} actions`}>
          <StudioButton type="button" aria-label={`Move ${data.label} up`} title="Move up" disabled={index === 0} onClick={() => onMove(index - 1)}>
            <ArrowUp size={15} aria-hidden="true" />
          </StudioButton>
          <StudioButton type="button" aria-label={`Move ${data.label} down`} title="Move down" disabled={index === listSize - 1} onClick={() => onMove(index + 2)}>
            <ArrowDown size={15} aria-hidden="true" />
          </StudioButton>
          {onSetWorkflowStart && data.workflowStartEnabled !== undefined ? <StudioButton
            type="button"
            aria-label={`Start new workflows from ${data.label}`}
            aria-pressed={data.workflowStartEnabled}
            title={data.workflowStartEnabled ? "Disable workflow start" : "Enable workflow start"}
            onClick={() => onSetWorkflowStart(!data.workflowStartEnabled)}
          ><Power size={15} aria-hidden="true" /></StudioButton> : null}
          {onDuplicate ? <StudioButton type="button" aria-label={`Duplicate ${data.label}`} title="Duplicate" onClick={onDuplicate}><Copy size={15} aria-hidden="true" /></StudioButton> : null}
          <StudioButton type="button" aria-label={`Delete ${data.label}`} title="Delete" onClick={onDelete}><Trash2 size={15} aria-hidden="true" /></StudioButton>
        </div>
      ) : null}
    </article>
  );
}

function SequenceSlotList({ slots, previews, previewEnabled, onOpen }: {
  slots: ChildSlot[];
  previews?: Record<string, ActivityCardPreview>;
  previewEnabled: boolean;
  onOpen?(slot: ChildSlot): void;
}) {
  const id = useId();

  return (
    <div id={id} className="wf-sequence-slot-list" data-expanded={previewEnabled}>
      {slots.map((slot, index) => {
        const summary = slotSummary(slot);
        const contentId = `${id}-slot-${index}`;
        return <StudioButton key={slot.id} type="button" className="wf-sequence-slot" aria-label={`Open ${slot.label}, ${summary}`}
          aria-describedby={previewEnabled && slot.activities.length ? contentId : undefined} disabled={!onOpen} onClick={() => onOpen?.(slot)}>
          <span className="wf-sequence-slot-label">{slot.label}</span>
          <span className="wf-sequence-slot-summary">{!previewEnabled && summary}<ChevronRight size={14} aria-hidden="true" /></span>
          {previewEnabled && <span id={contentId} className="wf-sequence-slot-contents">
            {slot.activities.length === 0 ? <span className="wf-sequence-child-empty">Empty</span> : slot.activities.map(child => {
              const preview = previews?.[child.nodeId] ?? { label: formatShortTypeName(child.activityVersionId) || "Activity" };
              const detail = preview.summary?.trim() || preview.description?.trim();
              return <span className="wf-sequence-child" key={child.nodeId}>
                <strong>{sequenceCardTitle(preview)}</strong>
                {detail && <span className="wf-sequence-summary">{detail}</span>}
              </span>;
            })}
          </span>}
        </StudioButton>;
      })}
    </div>
  );
}

function slotSummary(slot: ChildSlot) {
  const count = slot.activities.length;
  if (count === 0) return "Empty";
  if (slot.mode === "sequence") return `${count} ${count === 1 ? "step" : "steps"}`;
  return `${count} ${count === 1 ? "activity" : "activities"}`;
}

function insertionLabel(nodes: Node<WorkflowNodeData>[], index: number) {
  if (index === 0) return `Insert step before ${nodes[0]?.data.label ?? "first step"}`;
  if (index === nodes.length) return `Insert step after ${nodes.at(-1)?.data.label ?? "last step"}`;
  return `Insert step between ${nodes[index - 1]?.data.label ?? "previous step"} and ${nodes[index]?.data.label ?? "next step"}`;
}

function sequenceCardTitle(data: ActivityCardPreview) {
  if (data.hasAuthoredLabel || !isTechnicalActivityLabel(data.label)) return data.label;
  const fromType = formatShortTypeName(data.activityTypeKey);
  return fromType && !isTechnicalActivityLabel(fromType) ? fromType : "Activity";
}

function sequenceTypeCaption(data: WorkflowNodeData) {
  const activityType = formatShortTypeName(data.activityTypeKey)
    ?? formatShortTypeName(data.activityVersionId)
    ?? data.activityTypeKey;
  return [data.category, activityType, data.executionType]
    .map(value => value?.trim())
    .find(value => value && !isTechnicalActivityLabel(value))
    ?? "";
}
