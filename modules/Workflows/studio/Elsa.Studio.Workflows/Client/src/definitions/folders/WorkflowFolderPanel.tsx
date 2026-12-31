import { Suspense, useEffect, useRef, useState } from "react";
import { FolderPlus } from "lucide-react";
import { lazyComponent, preloadWhenIdle, type StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import { OverflowMenu, StudioAlert, StudioCheckboxField, StudioIconButton, StudioOrganizeSection } from "@elsa-workflows/studio-ui";
import { getDialogs } from "../../shared/dialogs";
import { notifySuccess } from "../../shared/notifications";
import { createWorkflowFolder } from "../../workflow-model/workflowDesignApi";
import type { WorkflowFolder, WorkflowFolderDetail } from "../../workflow-model/workflowTypes";
import type { WorkflowFolderSelection } from "../workflowDefinitionBrowseLocation";
import { useWorkflowFolderTree, workflowFolderTreeKey } from "./useWorkflowFolderTree";
import { WorkflowFolderDeletionDialog } from "./WorkflowFolderDeletionDialog";
import { findTreeItemByKey, WorkflowFolderTree } from "./WorkflowFolderTree";
import "./workflowFolders.css";

const RenameWorkflowFolderDialog = lazyComponent(() => import("./WorkflowFolderMutationDialogs").then(module => ({ default: module.RenameWorkflowFolderDialog })));
const MoveWorkflowFolderDialog = lazyComponent(() => import("./WorkflowFolderMutationDialogs").then(module => ({ default: module.MoveWorkflowFolderDialog })));

/** The folder tree beside the definitions list, with the actions on the chosen folder. */
export function WorkflowFolderPanel({ context, selection, selected, includeDescendants, canManage, onSelect, onIncludeDescendants, onChanged }: {
  context: StudioEndpointContext;
  selection: WorkflowFolderSelection;
  /** The chosen folder with the folders above it, once loaded. */
  selected: WorkflowFolderDetail | null;
  includeDescendants: boolean;
  canManage: boolean;
  onSelect(selection: WorkflowFolderSelection): void;
  onIncludeDescendants(include: boolean): void;
  /** A folder got another name or place, or is gone. */
  onChanged(): void;
}) {
  const tree = useWorkflowFolderTree({ context });
  const { children, continuations, loadPage, invalidatePages } = tree;
  const [expanded, setExpanded] = useState<Set<string>>(() => new Set());
  const [focusedKey, setFocusedKey] = useState("all");
  const [pendingChildFocusId, setPendingChildFocusId] = useState<string | null>(null);
  const keyboardExpansionIntents = useRef(new Set<string>());
  const [dialog, setDialog] = useState<{ kind: "rename" | "move" | "delete"; folder: WorkflowFolder } | null>(null);
  const [error, setError] = useState<string | null>(null);
  const panelRef = useRef<HTMLDivElement>(null);
  const folder = selected?.folder;
  // For what continues after an answer of the server: the user can have gone elsewhere with the browser meanwhile.
  const currentSelection = useRef(selection);
  currentSelection.current = selection;

  useEffect(() => { void loadPage(); }, [loadPage]);
  useEffect(() => preloadWhenIdle(RenameWorkflowFolderDialog, MoveWorkflowFolderDialog), []);

  // Shows where the chosen folder is, also when the address or a saved view chose it or it moved.
  const revealed = useRef("");
  useEffect(() => {
    const place = selected ? JSON.stringify([...selected.ancestors, selected.folder].map(item => item.id)) : "";
    if (selection === "all" || selection === "unfiled") revealed.current = "";
    if (!selected || revealed.current === place) return;
    revealed.current = place;
    setExpanded(current => new Set([...current, ...selected.ancestors.map(ancestor => ancestor.id)]));
    for (const ancestor of selected.ancestors) if (!children.has(ancestor.id)) void loadPage(ancestor.id);
  }, [children, loadPage, selected, selection]);

  const toggle = async (item: WorkflowFolder) => {
    const next = new Set(expanded);
    if (!next.delete(item.id)) next.add(item.id);
    setExpanded(next);
    if (next.has(item.id) && !children.has(item.id)) await loadPage(item.id);
  };
  const choose = (next: WorkflowFolderSelection) => {
    setFocusedKey(typeof next === "object" ? `folder:${next.id}` : next);
    onSelect(next);
  };
  const loadMore = async (parentId?: string) => {
    const next = continuations.get(workflowFolderTreeKey(parentId));
    // Without a next page this repeats a load that failed.
    if (await loadPage(parentId, next, next ? { append: true } : { force: true }))
      setFocusedKey(parentId ? `folder:${parentId}` : "all");
  };
  const reload = async (parentIds: readonly (string | null | undefined)[]) => {
    for (const parentId of new Set(parentIds.map(id => id ?? undefined))) {
      if (!parentId || expanded.has(parentId)) await loadPage(parentId, undefined, { force: true });
      else invalidatePages([parentId]);
    }
  };

  const create = async () => {
    const name = (await getDialogs().prompt({
      title: "New folder", message: folder ? `Name of the new folder in ${folder.name}` : "Name of the new folder", confirmLabel: "Create"
    }))?.trim();
    if (!name) return;
    setError(null);
    try {
      await createWorkflowFolder(context, { name, parentId: folder?.id ?? null });
      if (folder) setExpanded(current => new Set(current).add(folder.id));
      await loadPage(folder?.id, undefined, { force: true });
      notifySuccess(`Created folder ${name}`);
    } catch (caught) { setError(`The folder ${name} could not be created. ${caught instanceof Error ? caught.message : "Check your access and try again."}`); }
  };

  const folderActions = canManage ? <>
    <StudioIconButton variant="ghost" size="sm" aria-label="New folder" disabled={typeof selection === "object" && !folder} onClick={() => void create()}>
      <FolderPlus size={15} aria-hidden="true" />
    </StudioIconButton>
    {folder ? <OverflowMenu ariaLabel={`Actions for folder ${folder.name}`} items={[
      { id: "rename", label: "Rename", onSelect: () => setDialog({ kind: "rename", folder }) },
      { id: "move", label: "Move", onSelect: () => setDialog({ kind: "move", folder }) },
      { id: "delete", label: "Delete", destructive: true, onSelect: () => setDialog({ kind: "delete", folder }) }
    ]} /> : null}
  </> : undefined;

  return <StudioOrganizeSection title="Folders" actions={folderActions}>
    <div ref={panelRef} className="wf-folder-panel">
      {error ? <StudioAlert tone="danger">{error}</StudioAlert> : null}
      <WorkflowFolderTree {...tree} {...{ expanded, selection, focusedKey, pendingChildFocusId, keyboardExpansionIntents }}
        onFocusedKeyChange={setFocusedKey} onPendingChildFocusChange={setPendingChildFocusId} onToggle={toggle} onSelect={choose}
        onLoadMore={loadMore} />
      {typeof selection === "object" ? <StudioCheckboxField label="Include subfolders" checked={includeDescendants} onChange={onIncludeDescendants} /> : null}
      {dialog ? <Suspense fallback={null}>
        {dialog.kind === "rename" ? <RenameWorkflowFolderDialog context={context} folder={dialog.folder} onClose={() => setDialog(null)}
          onRenamed={async () => { await reload([dialog.folder.parentId]); onChanged(); notifySuccess("Folder renamed"); }} /> : null}
        {dialog.kind === "move" ? <MoveWorkflowFolderDialog context={context} folder={dialog.folder} onClose={() => setDialog(null)}
          onMoved={async (parentId, previousParentId) => { await reload([previousParentId, parentId]); onChanged(); notifySuccess("Folder moved"); }} /> : null}
        {dialog.kind === "delete" ? <WorkflowFolderDeletionDialog context={context} folder={dialog.folder} onClose={() => setDialog(null)}
          onDeleted={async preview => {
            setDialog(null);
            const wasShown = typeof currentSelection.current === "object" && currentSelection.current.id === dialog.folder.id;
            if (wasShown) choose(preview.parent ? { id: preview.parent.id } : "unfiled");
            invalidatePages([dialog.folder.id]);
            await reload([preview.parent?.id]);
            onChanged();
            notifySuccess(`Deleted folder ${dialog.folder.name}`);
            if (!wasShown) return;
            // The menu that opened the dialog is gone.
            const next = preview.parent ? `folder:${preview.parent.id}` : "unfiled";
            findTreeItemByKey(panelRef.current, next)?.focus();
          }} /> : null}
      </Suspense> : null}
    </div>
  </StudioOrganizeSection>;
}
