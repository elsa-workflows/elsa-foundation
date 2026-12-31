import { StudioButton, StudioField } from "@elsa-workflows/studio-ui";
import { useId, useLayoutEffect, useRef, type KeyboardEvent, type MouseEvent, type ReactNode, type RefObject } from "react";
import type { Node } from "@xyflow/react";
import { AlertTriangle, ArrowDown, ArrowUp, ChevronRight, Plus, Trash2, Undo2, X } from "lucide-react";
import { renderActivityIcon } from "../activities/activityIconView";
import {
  compensationStepProblems,
  moveCompensationStep,
  readCompensationSteps,
  removeCompensationStep,
  updateCompensationStep,
  type CompensationStep
} from "./compensationScope";
import { resolveNodeActivityVisual } from "../canvas/workflowNodeVisual";
import type { ChildSlot, WorkflowNodeData } from "../workflow-model/workflowAdapter";
import type { ActivityNode } from "../workflow-model/workflowTypes";
import "./compensationScopeDesigner.css";

/** Where a picked activity goes: a new step, a step's forward activity, or a step's compensation handler. */
export type CompensationActivityTarget =
  | { kind: "new-step"; index: number }
  | { kind: "step-activity"; index: number }
  | { kind: "compensation"; index: number };

export interface CompensationScopeDesignerProps {
  owner: ActivityNode;
  /** Canvas nodes for the scope's forward and handler activities: labels, icons, slots and run overlays. */
  nodes: Node<WorkflowNodeData>[];
  selectedNodeId: string | null;
  readOnly: boolean;
  canvasRef?: RefObject<HTMLDivElement | null>;
  onSelect(nodeId: string | null): void;
  /**
   * Applies a step edit. The edit is a function of the current steps, so the host applies it to the latest draft
   * and never overwrites a concurrent edit to a step's activities with a stale copy.
   */
  onChangeSteps?(edit: (steps: CompensationStep[]) => CompensationStep[], status: string): void;
  onRequestActivity?(target: CompensationActivityTarget, anchor: { clientX: number; clientY: number }): void;
  onOpenSlot?(ownerNodeId: string, ownerLabel: string, slot: ChildSlot): void;
  children?: ReactNode;
}

/**
 * The paired step list for a compensation scope (spec 250, OD4): each row shows a forward step and the handler that
 * undoes it, side by side.
 */
export function CompensationScopeDesigner({
  owner,
  nodes,
  selectedNodeId,
  readOnly,
  canvasRef,
  onSelect,
  onChangeSteps,
  onRequestActivity,
  onOpenSlot,
  children
}: CompensationScopeDesignerProps) {

  const steps = readCompensationSteps(owner);
  const problems = readOnly ? new Map<number, string>() : compensationStepProblems(steps);
  const nodesById = new Map(nodes.map(node => [node.id, node]));
  const headingId = useId();
  const rootRef = useRef<HTMLDivElement | null>(null);
  const setRoot = (element: HTMLDivElement | null) => {
    rootRef.current = element;
    if (canvasRef) (canvasRef as { current: HTMLDivElement | null }).current = element;
  };

  const change = (edit: (current: CompensationStep[]) => CompensationStep[], status: string) => onChangeSteps?.(edit, status);
  const moveFocus = useRef<{ target: number; direction: "up" | "down"; step: CompensationStep; opener: Element | null } | null>(null);
  useLayoutEffect(() => {
    const move = moveFocus.current;
    if (!move) return;
    const step = steps[move.target];
    if (!step || step.name !== move.step.name || step.activity?.nodeId !== move.step.activity?.nodeId ||
      step.compensation?.nodeId !== move.step.compensation?.nodeId) return;
    moveFocus.current = null;
    if (document.activeElement !== document.body && document.activeElement !== move.opener) return;
    const row = rootRef.current?.querySelector<HTMLElement>(`[data-step-index="${move.target}"]`);
    const sameDirection = row?.querySelector<HTMLButtonElement>(`[data-move="${move.direction}"]:enabled`);
    (sameDirection ?? row?.querySelector<HTMLButtonElement>("[data-move]:enabled"))?.focus();
  });
  const moveStep = (index: number, direction: "up" | "down", name: string) => {
    const target = direction === "up" ? index - 1 : index + 1;
    moveFocus.current = { target, direction, step: steps[index], opener: document.activeElement };
    change(current => moveCompensationStep(current, index, target), `Moved ${name} ${direction}`);
  };
  const removeActivity = (step: CompensationStep, index: number, cell: "step" | "compensation") => {
    const property = cell === "step" ? "activity" : "compensation";
    const activity = step[property];
    const name = step.name.trim() || `Step ${index + 1}`;
    change(current => updateCompensationStep(current, index, { [property]: null }),
      cell === "step" ? `Removed the activity from ${name}` : `Removed the compensation for ${name}`);
    if (activity && selectedNodeId === activity.nodeId) onSelect(null);
    queueMicrotask(() => rootRef.current?.querySelector<HTMLElement>(`[data-step-index="${index}"] [data-empty-cell="${cell}"]`)?.focus());
  };
  const request = (target: CompensationActivityTarget, event: MouseEvent<HTMLButtonElement>) => {
    const rect = event.currentTarget.getBoundingClientRect();
    onRequestActivity?.(target, {
      clientX: event.clientX || rect.left + rect.width / 2,
      clientY: event.clientY || rect.top + rect.height / 2
    });
  };

  return (
    <div ref={setRoot} className="wf-compensation-designer" tabIndex={-1} aria-labelledby={headingId}>
      <header className="wf-compensation-heading">
        <h3 id={headingId}>Compensation scope</h3>
        <p>Steps run top to bottom. If a step fails, the steps that completed are undone bottom to top.</p>
      </header>

      {steps.length === 0 ? (
        <section className="wf-compensation-empty" aria-label="Empty compensation scope">
          <h4>No steps yet</h4>
          <p>{readOnly ? "This scope has no steps." : "Add the first step, then pair it with the activity that undoes it."}</p>
          {!readOnly ? (
            <StudioButton type="button" className="wf-compensation-add" onClick={event => request({ kind: "new-step", index: 0 }, event)}>
              <Plus size={14} aria-hidden="true" /> Add first step
            </StudioButton>
          ) : null}
        </section>
      ) : (
        <div className="wf-compensation-table">
          <div className="wf-compensation-rows" role="list" aria-label="Compensation steps">
          {steps.map((step, index) => {
            const name = step.name.trim() || `Step ${index + 1}`;
            const forwardNode = step.activity ? nodesById.get(step.activity.nodeId) : undefined;
            const handlerNode = step.compensation ? nodesById.get(step.compensation.nodeId) : undefined;
            const problem = problems.get(index);
            const problemId = problem ? `${headingId}-problem-${index}` : undefined;
            const handlerLabel = handlerNode?.data.label;
            return (
              <article
                key={index}
                className={`wf-compensation-row${problem ? " has-problem" : ""}`}
                role="listitem"
                aria-label={`Step ${index + 1}, ${name}${handlerLabel ? `, compensated by ${handlerLabel}` : ", no compensation"}`}
                data-step-index={index}
              >
                <header className="wf-compensation-row-heading">
                  <span className="wf-compensation-ordinal" aria-hidden="true">{index + 1}</span>
                  {readOnly ? (
                    <span className="wf-compensation-name">{name}</span>
                  ) : (
                    <StudioField className="wf-compensation-row-name" label={`Name of step ${index + 1}`}><input
                      className="wf-compensation-name-input"
                      aria-label={`Name of step ${index + 1}`}
                      aria-describedby={problemId}
                      aria-invalid={problem ? true : undefined}
                      value={step.name}
                      onChange={event => {
                        const name = event.target.value;
                        change(current => updateCompensationStep(current, index, { name }), `Renamed step ${index + 1}`);
                      }}
                    /></StudioField>
                  )}
                  {!readOnly ? (
                    <div className="wf-compensation-actions" aria-label={`${name} actions`}>
                      <StudioButton type="button" aria-label={`Move ${name} up`} title="Move up" disabled={index === 0}
                        data-move="up" onClick={() => moveStep(index, "up", name)}>
                        <ArrowUp size={14} aria-hidden="true" />
                      </StudioButton>
                      <StudioButton type="button" aria-label={`Move ${name} down`} title="Move down" disabled={index === steps.length - 1}
                        data-move="down" onClick={() => moveStep(index, "down", name)}>
                        <ArrowDown size={14} aria-hidden="true" />
                      </StudioButton>
                      <StudioButton type="button" aria-label={`Delete step ${name}`} title="Delete step"
                        onClick={() => change(current => removeCompensationStep(current, index), `Deleted step ${name}`)}>
                        <Trash2 size={14} aria-hidden="true" />
                      </StudioButton>
                    </div>
                  ) : null}
                </header>

                <div className="wf-compensation-step">
                  <span className="wf-compensation-column-label" aria-hidden="true">Step activity</span>
                  <ActivityCell
                    node={forwardNode}
                    role="step"
                    stepName={name}
                    stepIndex={index}
                    selected={!!step.activity && selectedNodeId === step.activity.nodeId}
                    readOnly={readOnly}
                    onSelect={() => step.activity && onSelect(step.activity.nodeId)}
                    onChoose={event => request({ kind: "step-activity", index }, event)}
                    onRemove={step.activity ? () => removeActivity(step, index, "step") : undefined}
                    onOpenSlot={onOpenSlot}
                  />
                </div>

                <div className="wf-compensation-handler">
                  <span className="wf-compensation-column-label" aria-hidden="true">Compensation</span>
                  {step.compensation ? (
                    <>
                      <ActivityCell
                        node={handlerNode}
                        role="compensation"
                        stepName={name}
                        stepIndex={index}
                        selected={selectedNodeId === step.compensation.nodeId}
                        readOnly={readOnly}
                        onSelect={() => onSelect(step.compensation!.nodeId)}
                        onRemove={() => removeActivity(step, index, "compensation")}
                        onOpenSlot={onOpenSlot}
                      />
                      <span className="wf-compensation-undoes"><Undo2 size={12} aria-hidden="true" /> Undoes: {name}</span>
                    </>
                  ) : readOnly ? (
                    <span className="wf-compensation-none">No compensation</span>
                  ) : (
                    <StudioButton type="button" className="wf-compensation-add" data-empty-cell="compensation" aria-label={`Add compensation for ${name}`} onClick={event => request({ kind: "compensation", index }, event)}>
                      <Plus size={14} aria-hidden="true" /> Add compensation
                    </StudioButton>
                  )}
                </div>


                {problem ? <p className="wf-compensation-problem" id={problemId}><AlertTriangle size={12} aria-hidden="true" /> {problem}</p> : null}
              </article>
            );
          })}
          </div>
          {!readOnly ? (
            <div className="wf-compensation-footer">
              <StudioButton type="button" className="wf-compensation-add" onClick={event => request({ kind: "new-step", index: steps.length }, event)}>
                <Plus size={14} aria-hidden="true" /> Add step
              </StudioButton>
            </div>
          ) : null}
        </div>
      )}
      {children}
    </div>
  );
}

function ActivityCell({
  node,
  role,
  stepName,
  stepIndex,
  selected,
  readOnly,
  onSelect,
  onChoose,
  onRemove,
  onOpenSlot
}: {
  node: Node<WorkflowNodeData> | undefined;
  role: "step" | "compensation";
  stepName: string;
  stepIndex: number;
  selected: boolean;
  readOnly: boolean;
  onSelect(): void;
  onChoose?(event: MouseEvent<HTMLButtonElement>): void;
  onRemove?(): void;
  onOpenSlot?: CompensationScopeDesignerProps["onOpenSlot"];
}) {
  const removeButton = !readOnly && onRemove ? <StudioButton
    type="button"
    className="wf-compensation-icon-button"
    aria-label={role === "step" ? `Remove activity from ${stepName}` : `Remove compensation for ${stepName}`}
    title={role === "step" ? "Remove step activity" : "Remove compensation"}
    onClick={onRemove}
  ><X size={14} aria-hidden="true" /></StudioButton> : null;
  if (!node) {
    if (readOnly) return <span className="wf-compensation-none">No activity</span>;
    return <div className="wf-compensation-cell" data-role={role}>
      {onChoose ? <StudioButton type="button" className="wf-compensation-add" data-empty-cell={role}
        aria-label={`Choose the activity for ${stepName}`} onClick={onChoose}>
        <Plus size={14} aria-hidden="true" /> Choose activity
      </StudioButton> : <span className="wf-compensation-none">No activity</span>}
      {removeButton}
    </div>;
  }

  const { icon, fallback, tone } = resolveNodeActivityVisual(node.data);
  const purpose = role === "step" ? `Step ${stepIndex + 1}, ${stepName}` : `Compensation for ${stepName}`;
  return (
    <div className={`wf-compensation-cell${selected ? " is-selected" : ""}`} data-role={role}>
      <StudioButton
        type="button"
        className="wf-compensation-activity"
        data-graph-node-id={node.id}
        data-cell={role}
        aria-pressed={selected}
        aria-label={`${purpose}: ${node.data.label}`}
        onClick={onSelect}
        onKeyDown={moveFocusBetweenRows}
      >
        <span className="wf-compensation-activity-icon wf-activity-icon" data-icon={icon} data-tone={tone} aria-hidden="true">
          {renderActivityIcon(icon, fallback)}
        </span>
        <span className="wf-compensation-activity-label">{node.data.label}</span>
      </StudioButton>
      {removeButton}
      {onOpenSlot ? node.data.childSlots.map(slot => (
        <StudioButton
          key={slot.id}
          type="button"
          className="wf-compensation-slot"
          aria-label={`Open ${slot.label} of ${node.data.label}`}
          onClick={() => onOpenSlot(node.id, node.data.label, slot)}
        >
          {slot.label} <ChevronRight size={12} aria-hidden="true" />
        </StudioButton>
      )) : null}
    </div>
  );
}

function moveFocusBetweenRows(event: KeyboardEvent<HTMLButtonElement>) {
  if (!["ArrowUp", "ArrowDown", "Home", "End"].includes(event.key)) return;
  const cell = event.currentTarget.dataset.cell;
  const table = event.currentTarget.closest(".wf-compensation-table");
  const cells = Array.from(table?.querySelectorAll<HTMLButtonElement>(`.wf-compensation-activity[data-cell="${cell}"]`) ?? []);
  const index = cells.indexOf(event.currentTarget);
  const target = event.key === "Home" ? 0 : event.key === "End" ? cells.length - 1 : event.key === "ArrowUp" ? index - 1 : index + 1;
  if (target < 0 || target >= cells.length) return;
  event.preventDefault();
  cells[target].focus();
}
