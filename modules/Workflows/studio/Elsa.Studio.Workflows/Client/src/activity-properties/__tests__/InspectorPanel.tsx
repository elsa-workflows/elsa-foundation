import { useId, useState } from "react";
import { StudioTabPanel, StudioTabs } from "@elsa-workflows/studio-ui";
import type { ActivityAvailabilityDiagnosticEntry, ActivityNode } from "../../workflow-model/workflowTypes";
import { ActivityInspectorNotice, activityInspectorTabs, type ActivityInspectorProps, type ActivityInspectorTabId } from "../activityInspectorTabs";

interface InspectorPanelProps extends Omit<ActivityInspectorProps, "selectedNode"> {
  selectedNode: ActivityNode | null;
  selectedNodeAvailability: ActivityAvailabilityDiagnosticEntry | null;
  placementNotice?: string;
  activeTabId?: ActivityInspectorTabId;
  onActiveTabChange?(tabId: ActivityInspectorTabId): void;
}

/** Shows the inspector tabs of an activity without the editor page around them. */
export function InspectorPanel({ selectedNode, selectedNodeAvailability, placementNotice, activeTabId, onActiveTabChange, ...props }: InspectorPanelProps) {
  const [localTabId, setLocalTabId] = useState<ActivityInspectorTabId>("inputs");
  const baseId = useId();
  if (!selectedNode) return <p className="wf-muted">Select an activity to see its settings.</p>;

  const tabs = activityInspectorTabs({ ...props, selectedNode });
  const requested = activeTabId ?? localTabId;
  const activeTab = tabs.some(tab => tab.id === requested) ? requested : "inputs";
  return <>
    <h3>{props.selectedNodeLabel}</h3>
    <ActivityInspectorNotice availability={selectedNodeAvailability} placement={placementNotice} />
    <StudioTabs baseId={baseId} compact tabs={tabs.map(({ id, label, count }) => ({ id, label, count }))} activeTab={activeTab} ariaLabel="Activity inspector sections"
      onSelect={tabId => (onActiveTabChange ?? setLocalTabId)(tabId as ActivityInspectorTabId)} />
    {tabs.map((tab, index) => <StudioTabPanel key={tab.id} baseId={baseId} index={index} hidden={tab.id !== activeTab}>{tab.content}</StudioTabPanel>)}
  </>;
}
