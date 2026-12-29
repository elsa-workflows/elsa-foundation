import { useState, type ReactNode } from "react";
import { AlertTriangle, Repeat2 } from "lucide-react";
import type {
  StudioActivityDescriptor,
  StudioActivityPropertyEditorContribution,
  StudioEndpointContext,
  StudioExpressionDescriptor,
  StudioExpressionEditorContribution,
  StudioExpressionEditorEdit,
  StudioExpressionToolingClient
} from "@elsa-workflows/studio-sdk";
import { AdvancedSection, CopyableIdentifier, StudioButton } from "@elsa-workflows/studio-ui";
import type { ActivityAvailabilityDiagnosticEntry, ActivityCatalogItem, ActivityNode, ActivityPresentationRecord, VariableDefinition, WorkflowDefinitionState } from "../workflow-model/workflowTypes";
import type { ActivityDefinitionVersionView, RecommendedActivityDefinition } from "../activity-definitions/activityDefinitionTypes";
import type { ScopedVariableAnalysis } from "../workflow-model/workflowDesignApi";
import { hasSwitchCaseOutgoingConnections, slotCrumbLabel, type ChildSlot } from "../workflow-model/workflowAdapter";
import { getCollectionSlots, isPredicateOnlySwitch, type CollectionSlot } from "../workflow-model/collectionSlots";
import { CollectionSlotEditor } from "./CollectionSlotEditor";
import { CaseConditionEditor } from "./CaseConditionEditor";
import { HttpEndpointResponseWarning } from "./HttpEndpointResponseWarning";
import { withHttpEndpointResponseMode } from "./httpEndpointResponseMode";
import { isHttpEndpointType } from "../test-runs/http/httpTestRequest";
import { getAvailabilityStateLabel } from "../activity-availability/activityAvailability";
import { ActivityPropertiesPanel } from "./ActivityPropertiesPanel";
import type { ActivityDataSelectionHost } from "../expressions/activityDataSelection";
import { ActivityOutputsPanel } from "./ActivityOutputsPanel";
import { IntrinsicInspector } from "./IntrinsicInspector";
import { readIntrinsicDescriptor } from "../workflow-model/intrinsicActivities";
import { ScopedVariablesEditor } from "../editor/WorkflowPropertiesView";
import { readContainerVariables, shadowingWarningMap, writeContainerVariables } from "../variables/scopedVariables";
import { describeSlotContents } from "../editor/editorHelpers";
import { ConnectMenu } from "../canvas/graph";
import { ActivityPresentationFields } from "./ActivityPresentationFields";
import { ActivityVersion } from "./ActivityVersion";

export type ActivityInspectorTabId = "inputs" | "outputs" | "variables" | "slots" | "settings";

interface ActivityInspectorTab {
  id: ActivityInspectorTabId;
  label: string;
  count?: number;
  content: ReactNode;
}

export interface ActivityInspectorProps {
  context: StudioEndpointContext;
  draftId?: string;
  expressionTooling?: StudioExpressionToolingClient;
  expressionEditorSessionScope?: string;
  workflowState?: WorkflowDefinitionState;
  selectedNode: ActivityNode;
  selectedNodeLabel: string;
  selectedActivityType: string;
  selectedPresentation?: ActivityPresentationRecord | null;
  selectedDescriptor: StudioActivityDescriptor | null;
  selectedReusableDefinitionId?: string | null;
  selectedReusableSemanticVersion?: string | null;
  selectedReusableVersion?: ActivityDefinitionVersionView | null;
  selectedReusableVersionStatus?: "idle" | "loading" | "ready" | "failed";
  selectedRecommendedVersion?: RecommendedActivityDefinition | null;
  selectedSlots: ChildSlot[];
  catalog: ActivityCatalogItem[];
  choicesForSlot?(owner: ActivityNode, slot: ChildSlot): ActivityCatalogItem[];
  publishedHttpUrls?: ReactNode;
  bpmnRoutingPanel?: ReactNode;
  bpmnDetailsPanel?: ReactNode;
  catalogByVersion?: Map<string, ActivityCatalogItem>;
  selectedSupportsScopedVariables: boolean;
  readOnly?: boolean;
  propertyEditors: StudioActivityPropertyEditorContribution[];
  expressionEditors: StudioExpressionEditorContribution[];
  expressionDescriptors: StudioExpressionDescriptor[];
  expressionDescriptorStatus: "loading" | "ready" | "failed";
  descriptorStatus: "loading" | "ready" | "failed";
  onRetryExpressionDescriptors(): void;
  scopedVariableAnalysis: ScopedVariableAnalysis;
  /** Source analysis for Choose data on the ordinary activity inputs; absent where the owner offers none. */
  activityDataSelection?: ActivityDataSelectionHost | null;
  focusInputKey?: string | null;
  focusInputRequest?: number;
  onSelectedActivityChange(activity: ActivityNode, edit?: StudioExpressionEditorEdit): void;
  /** Discrete collection operations end the previous property-edit history group. */
  onSelectedStructureChange?(activity: ActivityNode): void;
  onSelectedPresentationChange?(presentation: Pick<ActivityPresentationRecord, "displayName" | "description">): void;
  onChangeReusableVersion?(activity: ActivityNode, version: ActivityDefinitionVersionView): void;
  onEnterSlot(ownerNodeId: string, slot: ChildSlot, label: string): void;
  /** Assigns or replaces the activity of a single-cardinality slot with a fresh instance of `activity`. */
  onReplaceSlotActivity(ownerNodeId: string, slot: ChildSlot, label: string, activity: ActivityCatalogItem): void;
}

/** Everything an author can set on one activity, one tab per subject. The host decides where the tabs go. */
export function activityInspectorTabs(props: ActivityInspectorProps): ActivityInspectorTab[] {
  const { selectedNode, selectedDescriptor, selectedSlots, scopedVariableAnalysis, catalog, readOnly = false } = props;
  const catalogItem = readCatalogItem(props);
  const collections = getCollectionSlots(selectedNode, catalogItem);
  const predicateOnly = isPredicateOnlySwitch(selectedNode);
  const inputDescriptor = predicateOnly && selectedDescriptor ? { ...selectedDescriptor,
    inputs: selectedDescriptor.inputs.filter(input => (input.referenceKey ?? input.name) !== "Value") } : selectedDescriptor;
  // These parts have no read-only state of their own. The other ones do, because a reader still opens long values and slots there.
  const lockable = (content: ReactNode) => <fieldset className="wf-inspector-section" disabled={readOnly} aria-disabled={readOnly || undefined}>{content}</fieldset>;
  const tabs: ActivityInspectorTab[] = [
    {
      id: "inputs",
      label: "Inputs",
      count: inputDescriptor?.inputs.filter(input => input.isBrowsable !== false).length,
      content: <>
        {props.publishedHttpUrls}
        {isHttpEndpointType(props.selectedActivityType) ? <HttpEndpointResponseWarning
          rootActivity={props.workflowState?.rootActivity}
          endpointNodeId={selectedNode.nodeId}
          catalog={catalog}
          onUseSync={readOnly ? undefined : () => props.onSelectedActivityChange(withHttpEndpointResponseMode(selectedNode, catalogItem, "Sync"))}
        /> : null}
        {predicateOnly ? <p className="wf-muted">Set each case condition in the Slots tab.</p> : null}
        <ActivityInputs {...props} inputDescriptor={inputDescriptor} catalogItem={catalogItem} />
        {props.bpmnRoutingPanel}
      </>
    },
    {
      id: "outputs",
      label: "Outputs",
      count: selectedDescriptor?.outputs.filter(output => output.isBrowsable !== false).length,
      content: lockable(<ActivityOutputsPanel
        descriptor={selectedDescriptor}
        activity={selectedNode}
        context={props.context}
        visibleVariables={scopedVariableAnalysis.visibleVariables}
        scopeStatus={scopedVariableAnalysis.status}
        scopeRetry={scopedVariableAnalysis.retry}
        showHeading={false}
        emptyLabel="This activity has no outputs."
        onChange={props.onSelectedActivityChange}
      />)
    }
  ];
  if (props.selectedSupportsScopedVariables) tabs.push({
    id: "variables",
    label: "Variables",
    content: lockable(<ContainerVariables {...props} />)
  });
  if (selectedSlots.length || collections.length) tabs.push({
    id: "slots",
    label: "Slots",
    content: <ActivitySlots {...props} collections={collections} />
  });
  tabs.push({ id: "settings", label: "Settings", content: <>{lockable(<ActivitySettings {...props} />)}<ActivityIdentifiers {...props} /></> });
  // The key keeps nothing of one activity on screen for the next one.
  return tabs.map(tab => ({ ...tab, content: <div key={selectedNode.nodeId} className="wf-inspector-section">{tab.content}</div> }));
}

/** All tabs of an activity below each other, without the inputs or outputs it doesn't have. */
export function ActivityInspectorSections({ tabs }: { tabs: ActivityInspectorTab[] }) {
  return tabs.filter(tab => tab.count !== 0).map(tab => <section key={tab.id} className="wf-inspector-part" aria-label={tab.label}>
    {/* The editor of the variables has a heading of its own, beside its button. */}
    {tab.id === "variables" ? null : <h4>{tab.label}</h4>}
    {tab.content}
  </section>);
}

/** What the author must know about the activity on every tab. */
export function ActivityInspectorNotice({ availability, placement }: { availability: ActivityAvailabilityDiagnosticEntry | null; placement?: string }) {
  return <>
    {availability ? <div className="wf-availability-notice">
      <AlertTriangle size={14} aria-hidden="true" />
      <span>No longer available for new use · {getAvailabilityStateLabel(availability.state)}</span>
    </div> : null}
    {placement ? <p className="wf-muted" role="note">{placement} This existing activity is preserved.</p> : null}
  </>;
}

function readCatalogItem({ catalog, catalogByVersion, selectedNode }: ActivityInspectorProps) {
  return catalogByVersion?.get(selectedNode.activityVersionId) ?? catalog.find(item => item.activityVersionId === selectedNode.activityVersionId);
}

function ActivityInputs({ inputDescriptor, catalogItem, ...props }: ActivityInspectorProps & { inputDescriptor: StudioActivityDescriptor | null; catalogItem?: ActivityCatalogItem }) {
  // Set Variable and Set Output also have a target, beside the value.
  const intrinsic = readIntrinsicDescriptor(catalogItem);
  const shared = {
    readOnly: props.readOnly,
    context: props.context,
    draftId: props.draftId,
    expressionTooling: props.expressionTooling,
    expressionEditorSessionScope: props.expressionEditorSessionScope,
    workflowState: props.workflowState,
    activity: props.selectedNode,
    descriptor: inputDescriptor,
    editors: props.propertyEditors,
    expressionEditors: props.expressionEditors,
    expressionDescriptors: props.expressionDescriptors,
    expressionDescriptorStatus: props.expressionDescriptorStatus,
    onRetryDescriptors: props.onRetryExpressionDescriptors,
    descriptorStatus: props.descriptorStatus,
    visibleVariables: props.scopedVariableAnalysis.visibleVariables,
    scopeStatus: props.scopedVariableAnalysis.status,
    scopeRetry: props.scopedVariableAnalysis.retry,
    scriptWrites: props.scopedVariableAnalysis.scriptWrites,
    showHeading: false,
    emptyLabel: "This activity has no inputs.",
    focusInputKey: props.focusInputKey,
    focusInputRequest: props.focusInputRequest,
    onChange: props.onSelectedActivityChange
  };
  return intrinsic ? <IntrinsicInspector {...shared} intrinsic={intrinsic} />
    : <ActivityPropertiesPanel {...shared} activityDataSelection={props.activityDataSelection} />;
}

function ContainerVariables({ context, selectedNode, scopedVariableAnalysis, onSelectedActivityChange }: ActivityInspectorProps) {
  return (
    <div className="wf-container-variables">
      <ScopedVariablesEditor
        context={context}
        variables={readContainerVariables(selectedNode)}
        emptyLabel="Only the activities inside this one can use a variable that you add here."
        warnings={shadowingWarningMap(scopedVariableAnalysis.shadowingWarnings, selectedNode.nodeId)}
        onChange={next => onSelectedActivityChange(writeContainerVariables(selectedNode, next as VariableDefinition[]))}
      />
    </div>
  );
}

/** The open menu to choose another activity. It holds only the ID of the slot, because the slot can change or leave while the menu is open. */
interface SlotPickerState {
  slotId: string;
  collectionItemLabel?: string;
  clientX: number;
  clientY: number;
}

function ActivitySlots({
  collections, selectedNode, selectedNodeLabel, selectedSlots, catalog, choicesForSlot, catalogByVersion, readOnly = false,
  context, draftId, expressionTooling, expressionEditorSessionScope, workflowState, propertyEditors, expressionEditors,
  expressionDescriptors, expressionDescriptorStatus, descriptorStatus, onRetryExpressionDescriptors, scopedVariableAnalysis,
  onSelectedActivityChange, onSelectedStructureChange, onEnterSlot, onReplaceSlotActivity
}: ActivityInspectorProps & { collections: CollectionSlot[] }) {
  const [slotPicker, setSlotPicker] = useState<SlotPickerState | null>(null);
  const pickedSlot = slotPicker ? selectedSlots.find(slot => slot.id === slotPicker.slotId && slot.collectionItemLabel === slotPicker.collectionItemLabel) : undefined;
  if (slotPicker && !pickedSlot) setSlotPicker(null);
  const renderSlot = (slot: ChildSlot) => {
    const label = slotCrumbLabel(selectedNodeLabel, slot);
    return <div className="wf-slot-row" key={slot.id}>
      <StudioButton type="button" onClick={() => onEnterSlot(selectedNode.nodeId, slot, label)}>
        {slot.label}<small>{describeSlotContents(slot, catalogByVersion)}</small>
      </StudioButton>
      {!readOnly && slot.cardinality === "single" ? <StudioButton
        type="button" className="wf-slot-change"
        aria-label={`${slot.activities.length > 0 ? "Change" : "Choose"} ${slot.label} activity`}
        title={slot.activities.length > 0 ? "Change activity" : "Choose activity"}
        onClick={event => setSlotPicker({ slotId: slot.id, collectionItemLabel: slot.collectionItemLabel, clientX: event.clientX, clientY: event.clientY })}
      ><Repeat2 size={14} /></StudioButton> : null}
    </div>;
  };
  return <>
    <div className="wf-slot-list">
      {collections.map(collection => <CollectionSlotEditor
        hasOutgoingConnections={workflowState?.rootActivity ? index => hasSwitchCaseOutgoingConnections(workflowState.rootActivity!, selectedNode, index, catalogByVersion) : undefined}
        key={collection.property} activity={selectedNode} collection={collection} readOnly={readOnly}
        onChange={next => { setSlotPicker(null); (onSelectedStructureChange ?? onSelectedActivityChange)(next); }}
        renderCondition={item => <CaseConditionEditor
          collection={collection} item={item} activity={selectedNode} readOnly={readOnly}
          context={context} draftId={draftId} expressionTooling={expressionTooling} expressionEditorSessionScope={expressionEditorSessionScope}
          workflowState={workflowState} editors={propertyEditors} expressionEditors={expressionEditors}
          expressionDescriptors={expressionDescriptors} expressionDescriptorStatus={expressionDescriptorStatus}
          descriptorStatus={descriptorStatus} onRetryDescriptors={onRetryExpressionDescriptors}
          visibleVariables={scopedVariableAnalysis.visibleVariables} scopeStatus={scopedVariableAnalysis.status} scopeRetry={scopedVariableAnalysis.retry}
          onChange={onSelectedActivityChange} />}
        renderBranch={index => {
          const slot = selectedSlots.find(candidate => candidate.collectionProperty === collection.property && candidate.collectionIndex === index);
          return slot ? renderSlot(slot) : null;
        }}
      />)}
      {selectedSlots.filter(slot => !collections.some(collection => collection.property === slot.collectionProperty)).map(renderSlot)}
    </div>
    {slotPicker && pickedSlot ? <ConnectMenu
      clientX={slotPicker.clientX}
      clientY={slotPicker.clientY}
      activities={choicesForSlot?.(selectedNode, pickedSlot) ?? catalog}
      onPick={activity => {
        setSlotPicker(null);
        onReplaceSlotActivity(selectedNode.nodeId, pickedSlot, slotCrumbLabel(selectedNodeLabel, pickedSlot), activity);
      }}
      onClose={() => setSlotPicker(null)}
    /> : null}
  </>;
}

function ActivitySettings(props: ActivityInspectorProps) {
  const { selectedNode, selectedReusableDefinitionId } = props;
  return <>
    {props.bpmnDetailsPanel}
    <ActivityPresentationFields presentation={props.selectedPresentation} label={props.selectedNodeLabel} onChange={props.onSelectedPresentationChange} />
    {selectedReusableDefinitionId ? <ActivityVersion
      node={selectedNode}
      definitionId={selectedReusableDefinitionId}
      semanticVersion={props.selectedReusableSemanticVersion}
      version={props.selectedReusableVersion}
      status={props.selectedReusableVersionStatus ?? "idle"}
      recommendation={props.selectedRecommendedVersion}
      onChangeVersion={props.onChangeReusableVersion}
    /> : null}
  </>;
}

function ActivityIdentifiers({ selectedNode, selectedActivityType, selectedReusableDefinitionId }: ActivityInspectorProps) {
  return <AdvancedSection label="Identifiers">
    <CopyableIdentifier label="Node ID" value={selectedNode.nodeId} />
    <CopyableIdentifier label="Activity type" value={selectedActivityType} />
    <CopyableIdentifier label="Activity version ID" value={selectedNode.activityVersionId} />
    {selectedReusableDefinitionId ? <CopyableIdentifier label="Activity definition ID" value={selectedReusableDefinitionId} /> : null}
  </AdvancedSection>;
}
