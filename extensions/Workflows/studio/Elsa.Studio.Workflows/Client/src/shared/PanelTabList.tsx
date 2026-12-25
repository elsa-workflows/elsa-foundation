import { StudioTabs } from "@elsa-workflows/studio-ui";
import "../canvas/workbenchPanelStyles.css";
import type { WorkflowEditorPanelTab } from "../editor/editorTypes";

export function PanelTabList({
  label,
  tabs,
  activeTabId,
  onSelect
}: {
  label: string;
  tabs: (Pick<WorkflowEditorPanelTab, "id" | "title"> & Partial<Pick<WorkflowEditorPanelTab, "icon">>)[];
  activeTabId: string;
  onSelect(tabId: string): void;
}) {
  return <StudioTabs compact className="wf-panel-tab-list" ariaLabel={label} activeTab={activeTabId}
    tabs={tabs.map(tab => ({ id: tab.id, label: tab.title, icon: tab.icon, panelIndex: null }))} onSelect={onSelect} />;
}

export function compareWorkflowPanelTabs(left: WorkflowEditorPanelTab, right: WorkflowEditorPanelTab) {
  return left.order - right.order || left.title.localeCompare(right.title);
}
