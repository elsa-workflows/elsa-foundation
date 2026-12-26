import { ContextMenu, type OverflowMenuItem } from "@elsa-workflows/studio-ui";
import type { WorkflowPortDescriptor } from "../workflow-model/workflowAdapter";

/** What was right-clicked: the activities that are selected now, a connection, or the canvas itself. The outcomes follow "Add next activity". */
export type CanvasContextMenuTarget = { x: number; y: number } & (
  | { kind: "activities"; nodeId: string }
  | { kind: "outcomes"; nodeId: string; ports: WorkflowPortDescriptor[] }
  | { kind: "connection"; edgeId: string }
  | { kind: "canvas" });

export interface CanvasContextMenuProps {
  target: CanvasContextMenuTarget;
  selectedCount: number;
  canPaste: boolean;
  /** An action that this canvas or this activity doesn't have is left out. */
  addActivity?(): void;
  addAfter(nodeId: string, portName: string): void;
  setAsStart?(): void;
  /** Whether this trigger starts new workflows, for an activity that can. */
  workflowStart?: { enabled: boolean; toggle(): void };
  /** The place of a step in its sequence. The first step can't go up and the last can't go down. */
  move?: { up?(): void; down?(): void };
  copy(): void;
  paste(): void;
  duplicate?(): void;
  deleteActivities(): void;
  insertActivity(edgeId: string): void;
  deleteConnection(edgeId: string): void;
  onClose(): void;
}

export function CanvasContextMenu({ target, selectedCount, canPaste, onClose, ...actions }: CanvasContextMenuProps) {
  const one = selectedCount === 1;
  const paste = { id: "paste", label: "Paste", shortcut: "Mod+V", disabled: !canPaste, title: canPaste ? undefined : "Copy an activity first.", onSelect: actions.paste };
  const separator = { type: "separator" as const };
  const { addActivity, setAsStart, workflowStart, move } = actions;
  const forOne: OverflowMenuItem[] = !one ? [] : [
    ...(addActivity ? [{ id: "add", label: "Add next activity…", onSelect: addActivity }] : []),
    ...(move ? [
      { id: "up", label: "Move up", disabled: !move.up, onSelect: () => move.up?.() },
      { id: "down", label: "Move down", disabled: !move.down, onSelect: () => move.down?.() }
    ] : []),
    ...(setAsStart ? [{ id: "start", label: "Set as start", onSelect: setAsStart }] : []),
    ...(workflowStart ? [{ id: "workflow-start", label: workflowStart.enabled ? "Disable workflow start" : "Enable workflow start", onSelect: workflowStart.toggle }] : [])
  ];
  const items: OverflowMenuItem[] = target.kind === "outcomes" ? target.ports.map(port => (
    { id: port.name, label: port.displayName, onSelect: () => actions.addAfter(target.nodeId, port.name) }
  )) : target.kind === "connection" ? [
    { id: "insert", label: "Insert activity…", onSelect: () => actions.insertActivity(target.edgeId) },
    separator,
    { id: "delete", label: "Delete connection", destructive: true, onSelect: () => actions.deleteConnection(target.edgeId) }
  ] : target.kind === "canvas" ? [
    ...(addActivity ? [{ id: "add", label: "Add activity…", onSelect: addActivity }] : []),
    paste
  ] : [
    ...forOne,
    ...(forOne.length ? [separator] : []),
    { id: "copy", label: "Copy", shortcut: "Mod+C", onSelect: actions.copy },
    paste,
    ...(actions.duplicate ? [{ id: "duplicate", label: "Duplicate", shortcut: "Mod+D", onSelect: actions.duplicate }] : []),
    separator,
    { id: "delete", label: "Delete", shortcut: "Delete", destructive: true, onSelect: actions.deleteActivities }
  ];
  const label = target.kind === "outcomes" ? "Add next activity after" : target.kind === "connection" ? "Connection actions" : target.kind === "canvas" ? "Canvas actions"
    : one ? "Activity actions" : `Actions for ${selectedCount} activities`;
  return <ContextMenu at={target} label={label} items={items} onClose={onClose} />;
}
