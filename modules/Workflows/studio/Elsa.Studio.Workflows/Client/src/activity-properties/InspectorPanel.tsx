import { useId, useState } from "react";
import { StudioTabPanel, StudioTabs } from "@elsa-workflows/studio-ui";
import type { ActivityAvailabilityDiagnosticEntry, ActivityNode } from "../workflow-model/workflowTypes";
import { ActivityInspectorNotice, activityInspectorTabs, type ActivityInspectorProps, type ActivityInspectorTabId } from "./activityInspectorTabs";

interface InspectorPanelProps extends Omit<ActivityInspectorProps, "selectedNode"> {
  selectedNode: ActivityNode | null;
  selectedNodeAvailability: ActivityAvailabilityDiagnosticEntry | null;
  placementNotice?: string;
  /** The activity is shown because nothing on the canvas is selected: it contains what the canvas shows. */
  inspectingScopeOwner?: boolean;
  activeTabId?: ActivityInspectorTabId;
  onActiveTabChange?(tabId: ActivityInspectorTabId): void;
}

/** The settings of the selected activity with a name and tabs of its own, for a host whose panel has other tabs. */
export function InspectorPanel({ selectedNode, selectedNodeAvailability, placementNotice, inspectingScopeOwner = false, activeTabId, onActiveTabChange, ...props }: InspectorPanelProps) {
  const [localTabId, setLocalTabId] = useState<ActivityInspectorTabId>("inputs");
  const baseId = useId();
  if (!selectedNode) return <p className="wf-muted">Select an activity to set it up.</p>;

  const tabs = activityInspectorTabs({ ...props, selectedNode });
  const requested = activeTabId ?? localTabId;
  const activeTab = tabs.some(tab => tab.id === requested) ? requested : "inputs";
  return <div className="wf-inspector-content">
    <div className="wf-inspector-context">
      <h3>{props.selectedNodeLabel}</h3>
      {inspectingScopeOwner ? <p className="wf-muted wf-inspector-owner-hint">This contains the activities on the canvas. Select one of them to set it up.</p> : null}
      <ActivityInspectorNotice availability={selectedNodeAvailability} placement={placementNotice} />
    </div>
    <StudioTabs baseId={baseId} compact tabs={tabs.map(({ id, label, count }) => ({ id, label, count }))} activeTab={activeTab} ariaLabel="Activity inspector sections"
      onSelect={tabId => (onActiveTabChange ?? setLocalTabId)(tabId as ActivityInspectorTabId)} />
    <div className="wf-inspector-tab-panels">
      {tabs.map((tab, index) => <StudioTabPanel key={tab.id} baseId={baseId} index={index} className="wf-inspector-tab-panel" hidden={tab.id !== activeTab}>{tab.content}</StudioTabPanel>)}
    </div>
  </div>;
}
