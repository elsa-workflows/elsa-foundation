import { useEffect, useId, useRef, type KeyboardEvent, type MutableRefObject, type ReactNode } from "react";
import { ChevronDown, ChevronRight, Folder, Inbox, LayoutList } from "lucide-react";
import { StudioButton } from "@elsa-workflows/studio-ui";
import type { WorkflowFolder } from "../../workflow-model/workflowTypes";
import type { WorkflowFolderSelection } from "../workflowDefinitionBrowseLocation";
import { workflowFolderRootKey, workflowFolderTreeKey } from "./useWorkflowFolderTree";

export interface WorkflowFolderTreeProps {
  roots: WorkflowFolder[];
  children: ReadonlyMap<string, WorkflowFolder[]>;
  continuations: ReadonlyMap<string, string | null>;
  expanded: Set<string>;
  loadingKeys: Set<string>;
  loadFailures: ReadonlyMap<string, string>;
  selection: WorkflowFolderSelection;
  focusedKey: string;
  pendingChildFocusId: string | null;
  keyboardExpansionIntents: MutableRefObject<Set<string>>;
  onFocusedKeyChange(key: string): void;
  onPendingChildFocusChange(folderId: string | null): void;
  onToggle(folder: WorkflowFolder): void;
  onSelect(selection: WorkflowFolderSelection): void;
  onLoadMore(parentId?: string): Promise<void>;
}

function firstDirectFolderChild(parent: HTMLElement) {
  const group = [...parent.children].find(element => element.getAttribute("role") === "group");
  return [...(group?.children ?? [])].find(element =>
    element.getAttribute("role") === "treeitem" && element.getAttribute("data-kind") !== "status"
  ) as HTMLElement | undefined;
}

export function findTreeItemByKey(root: ParentNode | null | undefined, key: string) {
  return [...(root?.querySelectorAll<HTMLElement>("[data-tree-key]") ?? [])]
    .find(item => item.dataset.treeKey === key);
}

export function WorkflowFolderTree(props: WorkflowFolderTreeProps) {
  const {
    roots, children, continuations, expanded, loadingKeys, loadFailures, selection, focusedKey,
    pendingChildFocusId, keyboardExpansionIntents, onFocusedKeyChange, onPendingChildFocusChange,
    onToggle, onSelect, onLoadMore
  } = props;
  const active = typeof selection === "object" ? selection.id : null;
  const treeId = useId().replaceAll(":", "");
  const treeRef = useRef<HTMLDivElement>(null);
  const groupIds = useRef(new Map<string, string>());
  const nextGroupId = useRef(0);

  const groupIdFor = (folderId: string) => {
    const existing = groupIds.current.get(folderId);
    if (existing) return existing;
    const id = `${treeId}-children-${nextGroupId.current++}`;
    groupIds.current.set(folderId, id);
    return id;
  };

  const focusItem = (item: HTMLElement | null | undefined) => {
    if (!item) return;
    onFocusedKeyChange(item.dataset.treeKey ?? "all");
    item.focus();
  };

  useEffect(() => {
    if (!pendingChildFocusId) return;
    const parent = [...(treeRef.current?.querySelectorAll<HTMLElement>("[data-folder-id]") ?? [])]
      .find(item => item.dataset.folderId === pendingChildFocusId);
    if (!parent || document.activeElement !== parent) {
      keyboardExpansionIntents.current.delete(pendingChildFocusId);
      onPendingChildFocusChange(null);
      return;
    }
    const firstChild = firstDirectFolderChild(parent);
    if (firstChild) {
      keyboardExpansionIntents.current.delete(pendingChildFocusId);
      onPendingChildFocusChange(null);
      onFocusedKeyChange(firstChild.dataset.treeKey ?? "all");
      firstChild.focus();
      return;
    }
    const pendingKey = workflowFolderTreeKey(pendingChildFocusId);
    if (loadFailures.has(pendingKey) || (children.has(pendingChildFocusId) && !loadingKeys.has(pendingKey))) {
      keyboardExpansionIntents.current.delete(pendingChildFocusId);
      onPendingChildFocusChange(null);
    }
  }, [children, keyboardExpansionIntents, loadFailures, loadingKeys, onFocusedKeyChange, onPendingChildFocusChange, pendingChildFocusId]);

  // A folder that moved or went away can't stay the item that Tab reaches.
  useEffect(() => { if (!findTreeItemByKey(treeRef.current, focusedKey)) onFocusedKeyChange("all"); });

  const activate = (item: HTMLElement) => {
    const kind = item.dataset.kind;
    if (kind === "folder") onSelect({ id: item.dataset.folderId! });
    else if (kind === "selection") onSelect(item.dataset.selection as "all" | "unfiled");
    else item.click();
  };

  const onKeyDown = (event: KeyboardEvent<HTMLDivElement>) => {
    const current = (event.target as HTMLElement).closest<HTMLElement>('[role="treeitem"]');
    if (!current || !event.currentTarget.contains(current)) return;
    const items = [...event.currentTarget.querySelectorAll<HTMLElement>('[role="treeitem"]:not([data-kind="status"])')];
    const index = items.indexOf(current);
    if (event.key === "ArrowDown") { event.preventDefault(); focusItem(items[index + 1]); return; }
    if (event.key === "ArrowUp") { event.preventDefault(); focusItem(items[index - 1]); return; }
    if (event.key === "Home") { event.preventDefault(); focusItem(items[0]); return; }
    if (event.key === "End") { event.preventDefault(); focusItem(items.at(-1)); return; }
    if (event.key === "Enter" || event.key === " ") { event.preventDefault(); activate(current); return; }
    if (current.dataset.kind !== "folder") return;
    const folder = findFolder(roots, children, current.dataset.folderId!);
    if (!folder) return;
    if (event.key === "ArrowRight") {
      event.preventDefault();
      if (!expanded.has(folder.id)) {
        if (keyboardExpansionIntents.current.has(folder.id)) onPendingChildFocusChange(folder.id);
        else {
          keyboardExpansionIntents.current.add(folder.id);
          void onToggle(folder);
        }
      } else {
        const firstChild = firstDirectFolderChild(current);
        if (firstChild) {
          keyboardExpansionIntents.current.delete(folder.id);
          focusItem(firstChild);
        } else {
          onPendingChildFocusChange(folder.id);
        }
      }
      return;
    }
    if (event.key === "ArrowLeft") {
      event.preventDefault();
      keyboardExpansionIntents.current.delete(folder.id);
      if (pendingChildFocusId === folder.id) onPendingChildFocusChange(null);
      if (expanded.has(folder.id)) void onToggle(folder);
      else focusItem(current.parentElement?.closest<HTMLElement>('[role="treeitem"]') ?? undefined);
    }
  };

  const tabIndexFor = (key: string) => focusedKey === key ? 0 : -1;
  const selectionRow = (label: string, value: "all" | "unfiled") => (
    <div
      key={value}
      role="treeitem"
      tabIndex={tabIndexFor(value)}
      data-tree-key={value}
      data-kind="selection"
      data-selection={value}
      aria-selected={selection === value}
      className="wf-folder-tree-row"
      onFocus={event => {
        if (event.currentTarget === event.target) onFocusedKeyChange(value);
      }}
      onClick={() => onSelect(value)}
    >{value === "all" ? <LayoutList size={14} aria-hidden="true" /> : <Inbox size={14} aria-hidden="true" />}<span>{label}</span></div>
  );

  const actionRow = (parentId: string | undefined, kind: "load-more" | "retry", label: string, announcement?: string) => {
    const parentKey = workflowFolderTreeKey(parentId);
    const key = `${kind}:${parentKey}`;
    const loading = loadingKeys.has(parentKey);
    return (
      <StudioButton
        type="button"
        role="treeitem"
        tabIndex={tabIndexFor(key)}
        data-tree-key={key}
        data-kind={kind}
        className="wf-folder-load-more"
        aria-disabled={loading}
        onFocus={() => onFocusedKeyChange(key)}
        onClick={event => {
          if (loading) return;
          const tree = event.currentTarget.closest<HTMLElement>('[role="tree"]');
          const survivorKey = parentId ? `folder:${parentId}` : "all";
          onFocusedKeyChange(survivorKey);
          requestAnimationFrame(() => findTreeItemByKey(tree, survivorKey)?.focus());
          void onLoadMore(parentId);
        }}
      >
        {announcement ? <span role="alert">{announcement} </span> : null}
        {loading ? "Loading folders…" : label}
      </StudioButton>
    );
  };

  const folderRows = (items: WorkflowFolder[], level: number, parentId?: string): ReactNode => {
    const parentKey = workflowFolderTreeKey(parentId);
    const loading = loadingKeys.has(parentKey);
    // Preserve room for controls and a truncated name even at the supported 16 levels.
    const indentation = `clamp(0px, ${level * 14}px, calc(100% - 112px))`;
    return <>
      {items.map(folder => {
        const key = `folder:${folder.id}`;
        const groupId = groupIdFor(folder.id);
        return (
          <div
            key={folder.id}
            role="treeitem"
            tabIndex={tabIndexFor(key)}
            data-tree-key={key}
            data-kind="folder"
            data-folder-id={folder.id}
            aria-expanded={expanded.has(folder.id)}
            aria-selected={folder.id === active}
            aria-controls={groupId}
            className="wf-folder-tree-item"
            onFocus={event => {
              if ((event.target as HTMLElement).closest('[role="treeitem"]') === event.currentTarget) onFocusedKeyChange(key);
            }}
            onClick={event => {
              if ((event.target as HTMLElement).closest('[role="treeitem"]') === event.currentTarget) {
                event.currentTarget.focus();
                onSelect({ id: folder.id });
              }
            }}
          >
            <div className="wf-folder-tree-folder" style={{ paddingInlineStart: indentation }}>
              <StudioButton
                variant="ghost"
                size="sm"
                tabIndex={-1}
                aria-label={`${expanded.has(folder.id) ? "Collapse" : "Expand"} ${folder.name}`}
                aria-expanded={expanded.has(folder.id)}
                aria-controls={groupId}
                onClick={event => {
                  event.stopPropagation();
                  keyboardExpansionIntents.current.delete(folder.id);
                  if (pendingChildFocusId === folder.id) onPendingChildFocusChange(null);
                  event.currentTarget.closest<HTMLElement>('[role="treeitem"]')?.focus();
                  void onToggle(folder);
                }}
              >{expanded.has(folder.id) ? <ChevronDown size={14} /> : <ChevronRight size={14} />}</StudioButton>
              <span className="wf-folder-tree-row"><Folder size={14} /><span className="wf-folder-tree-label" title={folder.name}>{folder.name}</span></span>
            </div>
            {expanded.has(folder.id) ? (
              <div id={groupId} role="group" aria-busy={loadingKeys.has(workflowFolderTreeKey(folder.id))}>
                {folderRows(children.get(folder.id) ?? [], level + 1, folder.id)}
              </div>
            ) : null}
          </div>
        );
      })}
      {loading && items.length === 0 ? (
        <div role="treeitem" tabIndex={-1} data-kind="status" aria-disabled="true" className="wf-folder-loading">
          <span role="status">Loading folders…</span>
        </div>
      ) : null}
      {loadFailures.has(parentKey) ? (
        actionRow(parentId, "retry", "Retry loading folders", `Couldn't load folders. ${loadFailures.get(parentKey)}`)
      ) : continuations.get(parentKey) ? actionRow(parentId, "load-more", "Load more folders") : null}
    </>;
  };

  return (
    <div
      ref={treeRef}
      role="tree"
      aria-label="Workflow folders"
      aria-busy={loadingKeys.has(workflowFolderRootKey)}
      className="wf-folder-tree"
      onKeyDown={onKeyDown}
      onPointerDown={() => {
        keyboardExpansionIntents.current.clear();
        onPendingChildFocusChange(null);
      }}
    >
      {selectionRow("All workflows", "all")}
      {selectionRow("Unfiled", "unfiled")}
      {folderRows(roots, 0)}
    </div>
  );
}

function findFolder(roots: WorkflowFolder[], children: ReadonlyMap<string, WorkflowFolder[]>, id: string): WorkflowFolder | undefined {
  return [...roots, ...[...children.values()].flat()].find(folder => folder.id === id);
}
