import { ExpressionEditorWithDataInsertion } from "../expressions/ExpressionEditorWithDataInsertion";
import type { StudioExpressionEditorEdit } from "@elsa-workflows/studio-sdk";
import { type KeyboardEvent as ReactKeyboardEvent, type ReactNode, memo, useCallback, useEffect, useId, useLayoutEffect, useMemo, useRef, useState } from "react";
import { createPortal } from "react-dom";
import { Maximize2, X } from "lucide-react";
import { StudioButton, AdvancedSection, AnchoredPopover, StudioField, StudioFieldAdornmentProvider, type OverflowMenuItem } from "@elsa-workflows/studio-ui";
import {
  authSessionEndedEvent,
  authSessionStartedEvent,
  expressionEditorSessionEndedEvent,
  expressionToolingAuthorizationRestoredEvent
} from "@elsa-workflows/studio-sdk";
import type {
  StudioActivityDescriptor,
  StudioActivityCustomProperties,
  StudioActivityInputDescriptor,
  StudioActivityPropertyGroupDescriptor,
  StudioActivityPropertyEditorContribution,
  StudioActivityPropertyEditorContext,
  StudioActivityPropertyEditorGroupInput,
  StudioExpressionEditorContribution,
  StudioExpressionEditorContext,
  StudioExpressionEditorDiagnostic,
  StudioExpressionEditorProps,
  StudioExpressionAuthoringContext,
  StudioExpressionDocument,
  StudioExpressionToolingClient,
  StudioExpressionToolingResult,
  StudioExpressionValidationResult,
  StudioExpressionDescriptor,
  StudioExpressionEditingMode
} from "@elsa-workflows/studio-sdk";
import { objectExpressionEditorId } from "../expressions/objectExpressionEditor";
import { isJsonElementTypeName } from "../workflow-model/jsonType";
import type { ActivityNode, ScriptBodyWriteSet, VisibleVariableView, WorkflowDefinitionState } from "../workflow-model/workflowTypes";
import type { StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import type { ScopedVariableAnalysisStatus } from "../workflow-model/workflowDesignApi";
import {
  acceptsOnlySecretReference,
  clearInputValue,
  formatInputTypeName,
  getInputPropertyName,
  getLiteralEditorValue,
  conflictsWithStructuredEditor,
  describeCollectionForInput,
  describeDictionaryForInput,
  getLiteralDefaultValue,
  hasAuthoredInput,
  isRepeaterOptOut,
  isStringType,
  readCollectionKind,
  readPortableExpressionDefinition,
  readWrappedInput,
  secretSyntax,
  toLiteralCollection,
  unsetInput,
  withConversion,
  withLiteralValue,
  withExpression,
  writeInputValue,
  type WrappedActivityInputValue
} from "./activityProperties";
import { clearSecretOnlyInput, isMaskedInput, planInputSyntaxTransition, showsMaskedValue } from "./maskedInput";
import {
  builtInConversionProfiles,
  conversionModeDescriptors,
  describeInferredSource,
  isDefaultConversion,
  readConversionMode,
  readConversionProfile,
  withConversionMode,
  withConversionProfile,
  type ConversionMode,
  type ConversionProfileReference
} from "./conversionSettings";
import { listConversionProfiles } from "../expressions/expressionsApi";
import { DisclosureChip, FieldMenu, fieldMenuTrigger } from "./FieldMenu";
import { SensitiveBadge, sensitivityMenuItem } from "./sensitivity";
import { readOptionsProvider, useActivityInputOptions } from "./activityInputOptions";
import {
  readWorkflowInputs,
  useWorkflowReferenceAuthoring,
  WorkflowReferenceAuthoringProvider
} from "../expressions/workflowReferenceAuthoring";
import { CollectionValueEditor } from "./CollectionValueEditor";
import { DictionaryValueEditor } from "./DictionaryValueEditor";
import { useInputDrafts } from "./inputDrafts";
import { JsonInputEditor } from "./JsonInputEditor";
import { ReportedPropertyEditor } from "./ReportedPropertyEditor";
import { dictionaryEntries } from "./dictionaryEditorModel";
import { useDialogFocus } from "../shared/useDialogFocus";
import { advanceActivityExpressionRevision, createActivityExpressionDocument } from "../expressions/activityExpressionDocument";
import type { ActivityDataBinding } from "../expressions/activityDataSelectionApi";
import {
  activityResultExpressionDescriptor,
  activityResultSyntax,
  chooseActivityOutputDescriptor,
  offersActivityData,
  type ActivityDataSelectionHost
} from "../expressions/activityDataSelection";
import { ActivityDataBindingChangeProvider, ActivityDataSelectionProvider, DataChooser, focusBeside, useActivityDataSelectionAvailable } from "../expressions/ActivityDataChooser";
import { activityDataMemberDescriptors } from "../expressions/activityDataPickerModel";
import { isVariableReferenceInput, VariableReferenceInputRow, VariableWritesSummary, WorkflowStateEffectsSummary } from "../variables/variableReferenceInput";
// Imported directly. As a lazy component it was missing from the row's first commits on a fresh page, so a reopened
// expression showed no bindings (#4743). The module is already in this graph through ExpressionEditorWithDataInsertion.
import { readWorkflowInputExpressionArguments, readWorkflowRequestMemberKey, WorkflowInputArgumentBindings } from "../expressions/workflowInputArgumentBindings";

const inlineTextEditorIds = new Set([
  "studio.property.singleline",
  "studio.property.text-fallback",
  "studio.property.checkbox"
]);
const inlineSyntaxEditorIds = new Set([
  ...inlineTextEditorIds,
  "studio.property.number",
  "studio.property.timespan",
  "studio.property.dropdown",
  "studio.property.combobox"
]);
const inlineTextTypeNames = new Set(["string", "system.string", "text", "uri", "system.uri"]);
// The built-in masked editor: the only editor a masked literal is given.
const maskedPropertyEditorId = "studio.property.password";

export interface ActivityPropertiesPanelProps {
  context?: StudioEndpointContext;
  draftId?: string;
  expressionTooling?: StudioExpressionToolingClient;
  workflowState?: WorkflowDefinitionState;
  activity: ActivityNode;
  descriptor: StudioActivityDescriptor | null;
  editors: StudioActivityPropertyEditorContribution[];
  expressionEditors: StudioExpressionEditorContribution[];
  expressionDescriptors: StudioExpressionDescriptor[];
  expressionDescriptorStatus: "loading" | "ready" | "failed";
  readOnly?: boolean;
  onRetryDescriptors?: () => void;
  descriptorStatus: "loading" | "ready" | "failed";
  // Variables visible from this activity's scope (nearest-scope first) for the Variable picker, plus
  // the analysis status so the picker can explain an absent backend endpoint instead of showing empty.
  visibleVariables: VisibleVariableView[];
  scopeStatus: ScopedVariableAnalysisStatus;
  scopeRetry?: () => void;
  /** The selected script activity's may-write set from the scope analysis (spec 1231 FR-036), when it has one. */
  scriptWrites?: ScriptBodyWriteSet | null;
  expressionEditorSessionScope?: string;
  /** Lets an enclosing Inspector tab provide the section context without a duplicate heading. */
  showHeading?: boolean;
  /** Overrides the standalone empty-state copy when the panel is presented as activity inputs. */
  emptyLabel?: string;
  /** Input key requested by the validation panel, if this activity owns the current finding. */
  focusInputKey?: string | null;
  /** Increments for repeated requests to focus the same input. */
  focusInputRequest?: number;
  /**
   * The document owner's source analysis for Choose data. Only a surface that owns an analyzable document passes
   * one; without it no input offers Choose data, and a stored activity output still renders as a reference.
   */
  activityDataSelection?: ActivityDataSelectionHost | null;
  onChange(activity: ActivityNode, edit?: StudioExpressionEditorEdit): void;
}

export function ActivityPropertiesPanel({
  context = unavailableEndpointContext,
  draftId = "transient",
  expressionTooling,
  workflowState = {},
  activity,
  descriptor,
  editors,
  expressionEditors,
  expressionDescriptors,
  expressionDescriptorStatus,
  readOnly = false,
  onRetryDescriptors,
  descriptorStatus,
  visibleVariables,
  scopeStatus,
  scopeRetry,
  scriptWrites,
  expressionEditorSessionScope,
  showHeading = true,
  emptyLabel = "This activity does not expose editable properties.",
  focusInputKey,
  focusInputRequest,
  activityDataSelection = null,
  onChange
}: ActivityPropertiesPanelProps) {
  const isActivityDefinitionGraph = useWorkflowReferenceAuthoring()?.inputBindingTarget === "referenceKey";
  const generatedExpressionEditorSessionScope = useId();
  const propertyGroupId = useId();
  const effectiveExpressionEditorSessionScope = expressionEditorSessionScope ?? generatedExpressionEditorSessionScope;
  const latestActivity = useRef(activity);
  const latestReadOnly = useRef(readOnly);
  latestReadOnly.current = readOnly;
  const renderedActivity = useRef(activity);
  if (renderedActivity.current !== activity) {
    latestActivity.current = activity;
    renderedActivity.current = activity;
  }
  const commitInputChange = useCallback((nextActivity: ActivityNode, input: StudioActivityInputDescriptor | StudioActivityInputDescriptor[], edit?: StudioExpressionEditorEdit) => {
    if (latestReadOnly.current) return;
    const current = latestActivity.current;
    if (current.nodeId !== nextActivity.nodeId) {
      if (edit) onChange(nextActivity, edit); else onChange(nextActivity);
      return;
    }
    const next = { ...current };
    for (const item of Array.isArray(input) ? input : [input]) {
      const propertyName = getInputPropertyName(item);
      if (Object.prototype.hasOwnProperty.call(nextActivity, propertyName)) next[propertyName] = nextActivity[propertyName];
      else delete next[propertyName];
    }
    latestActivity.current = next;
    if (edit) onChange(next, edit); else onChange(next);
  }, [onChange]);
  const conversionProfiles = useConversionProfiles(context);
  const [activeToolingProperty, setActiveToolingProperty] = useState<string>();
  const [rowDisclosureErrors, setRowDisclosureErrors] = useState<Record<string, true>>({});
  const [rowDisclosureFailures, setRowDisclosureFailures] = useState<Record<string, true>>({});
  const [rowDisclosureFallbacks, setRowDisclosureFallbacks] = useState<Record<string, true>>({});
  const toolingAuthorization = useExpressionToolingAuthorization(effectiveExpressionEditorSessionScope);
  const activateToolingProperty = useCallback((property: string) => setActiveToolingProperty(property), []);
  const reportDisclosureError = useCallback((key: string, hasError: boolean) => {
    setRowDisclosureErrors(current => updateDisclosureSignal(current, key, hasError));
  }, []);
  const reportDisclosureFailure = useCallback((key: string, hasFailure: boolean) => {
    setRowDisclosureFailures(current => updateDisclosureSignal(current, key, hasFailure));
  }, []);
  const reportDisclosureFallback = useCallback((key: string, shouldForceOpen: boolean) => {
    setRowDisclosureFallbacks(current => updateDisclosureSignal(current, key, shouldForceOpen));
  }, []);

  useEffect(() => {
    if (expressionEditorSessionScope) return;
    return () => {
      window.dispatchEvent(new CustomEvent(expressionEditorSessionEndedEvent, {
        detail: { scope: effectiveExpressionEditorSessionScope }
      }));
    };
  }, [effectiveExpressionEditorSessionScope, expressionEditorSessionScope]);

  if (descriptorStatus === "loading") {
    return <p className="wf-muted">Loading activity properties...</p>;
  }

  if (!descriptor) {
    return <p className="wf-muted">No activity descriptor is available for this activity.</p>;
  }

  const inputs = descriptor.inputs.filter(input => input.isBrowsable !== false);

  if (inputs.length === 0) {
    return (
      <>
        <VariableWritesSummary activity={activity} descriptor={descriptor} visibleVariables={visibleVariables} scopeReady={scopeStatus === "ready"} workflowState={workflowState} scriptWrites={scriptWrites} />
      <WorkflowStateEffectsSummary descriptor={descriptor} scriptWrites={scriptWrites} />
        <p className="wf-muted">{emptyLabel}</p>
      </>
    );
  }

  const groups = groupInputs(inputs, readPropertyGroupMetadata(descriptor.customProperties));
  const directGroups = partitionInputGroups(groups, input => !isOptionalTier(input));
  const optionalGroups = partitionInputGroups(groups, isOptionalTier);
  const optionalInputs = optionalGroups.flatMap(group => group.inputs);
  const configuredOptionalCount = optionalInputs.filter(input => hasStoredInputValue(activity, input)).length;
  const optionalHasError = optionalInputs.some(input => hasDisclosureSignal(rowDisclosureErrors, disclosureSignalKey(draftId, activity, input)));
  const optionalHasFailure = optionalInputs.some(input => rowDisclosureFailures[disclosureSignalKey(draftId, activity, input)] === true);
  const optionalHasUnreportedEditor = optionalInputs.some(input => hasDisclosureSignal(
    rowDisclosureFallbacks, disclosureSignalKey(draftId, activity, input)
  ));
  const propertyEditorContext = (input: StudioActivityInputDescriptor): StudioActivityPropertyEditorContext => ({
    activity,
    activityId: activity.nodeId,
    expressionDescriptors,
    readOnly: readOnly || input.isReadOnly === true,
    inputValues: readLiteralInputValues(activity, descriptor),
    setLiteralInputs: () => undefined
  });
  const renderPropertyRow = (input: StudioActivityInputDescriptor, options: {
    forceExpressionEditor?: boolean;
    readOnly?: boolean;
    onChange?: PropertyRowProps["onChange"];
  } = {}) => isVariableReferenceInput(input) ? (
    // A variable-reference input binds a declared variable in scope and nothing else (spec 1231 FR-036).
    <VariableReferenceInputRow
      key={input.name}
      activity={activity}
      input={input}
      readOnly={readOnly || options.readOnly === true}
      expressionDescriptors={expressionDescriptors}
      onChange={options.onChange ?? commitInputChange}
    />
  ) : (
    <MemoizedPropertyRow
      key={input.name}
      activity={activity}
      activityDescriptor={descriptor}
      isActivityDefinitionGraph={isActivityDefinitionGraph}
      readOnly={readOnly || options.readOnly === true}
      endpointContext={context}
      draftId={draftId}
      expressionTooling={expressionTooling}
      workflowState={workflowState}
      expressionEditorSessionScope={effectiveExpressionEditorSessionScope}
      toolingAuthorizationAvailable={toolingAuthorization.available}
      toolingAuthorizationEpoch={toolingAuthorization.epoch}
      toolingAuthorizationConfirmationRequired={toolingAuthorization.confirmationRequired}
      onToolingAuthorizationConfirmed={toolingAuthorization.confirm}
      input={input}
      focusInputKey={focusInputKey}
      focusInputRequest={focusInputRequest}
      editors={editors}
      expressionEditors={expressionEditors}
      expressionDescriptors={expressionDescriptors}
      conversionProfiles={conversionProfiles}
      toolingActive={activeToolingProperty === `${activity.nodeId}\u001f${input.referenceKey?.trim() || input.name}`}
      onToolingFocus={activateToolingProperty}
      disclosureSignalKey={disclosureSignalKey(draftId, activity, input)}
      onDisclosureErrorChange={reportDisclosureError}
      onDisclosureFailureChange={reportDisclosureFailure}
      onDisclosureFallbackChange={reportDisclosureFallback}
      forceExpressionEditor={options.forceExpressionEditor}
      onChange={options.onChange ?? commitInputChange}
    />
  );
  const renderPropertyRows = (inputsToRender: StudioActivityInputDescriptor[]) => {
    const rows: ReactNode[] = [];
    let index = 0;
    while (index < inputsToRender.length) {
      const input = inputsToRender[index];
      const propertyGroup = resolveEditor(editors, input, propertyEditorContext(input))?.propertyGroup;
      if (!propertyGroup) {
        rows.push(renderPropertyRow(input));
        index++;
        continue;
      }

      const groupedInputs = [input];
      let nextIndex = index + 1;
      while (nextIndex < inputsToRender.length) {
        const nextInput = inputsToRender[nextIndex];
        const nextGroup = resolveEditor(editors, nextInput, propertyEditorContext(nextInput))?.propertyGroup;
        if (!samePropertyEditorGroup(propertyGroup, nextGroup)) break;
        groupedInputs.push(nextInput);
        nextIndex++;
      }
      const descriptionId = propertyGroup.description ? `${propertyGroupId}-${index}-description` : undefined;
      const inputKeys = propertyGroup.inputKeys ?? [];
      const isCompleteGroup = propertyGroup.component && inputKeys.length > 0 && groupedInputs.length === inputKeys.length &&
        inputKeys.every(key => groupedInputs.some(item => propertyEditorInputKey(item) === key));
      const canRenderGroupEditor = isCompleteGroup && groupedInputs.every(item => !isMaskedInput(item) && !acceptsOnlySecretReference(item));
      if (canRenderGroupEditor && propertyGroup.component) {
        const GroupEditor = propertyGroup.component;
        const groupReadOnly = readOnly || groupedInputs.some(item => item.isReadOnly === true);
        const groupInputs = groupedInputs.map(item => readPropertyEditorGroupInput(activity, item));
        const groupContext: StudioActivityPropertyEditorContext = {
          ...propertyEditorContext(groupedInputs[0]),
          readOnly: groupReadOnly,
          setLiteralInputs: groupReadOnly ? undefined : values => {
            const entries = Object.entries(values);
            const targets = entries.map(([key]) => groupedInputs.find(item => propertyEditorInputKey(item) === key));
            if (latestReadOnly.current || latestActivity.current.nodeId !== activity.nodeId || entries.length === 0 ||
              targets.some((target, targetIndex) => !target || target.isReadOnly === true || isMaskedInput(target) ||
                acceptsOnlySecretReference(target) || propertyEditorInputKey(target) !== entries[targetIndex]?.[0])) return;

            let nextActivity = latestActivity.current;
            for (const [index, entry] of entries.entries()) {
              const target = targets[index]!;
              nextActivity = writeInputValue(nextActivity, target, target.isWrapped === false
                ? entry[1]
                : withExpression(readWrappedInput(nextActivity, target), "Literal", entry[1]));
            }
            commitInputChange(nextActivity, targets as StudioActivityInputDescriptor[]);
          }
        };
        const onGroupLiteralChange = (inputKey: string, value: unknown) => {
          const target = groupedInputs.find(item => propertyEditorInputKey(item) === inputKey);
          if (!target || groupReadOnly || latestReadOnly.current || latestActivity.current.nodeId !== activity.nodeId) return;
          const sibling = groupedInputs.find(item => item !== target);
          const siblingState = sibling ? readPropertyEditorGroupInput(latestActivity.current, sibling) : undefined;
          if (value != null && siblingState && isPropertyEditorGroupInputAssigned(siblingState) && !groupContext.setLiteralInputs) return;
          const current = latestActivity.current;
          const nextActivity = writeInputValue(current, target, target.isWrapped === false
            ? value
            : withExpression(readWrappedInput(current, target), "Literal", value));
          commitInputChange(nextActivity, target);
        };
        const renderExpressionEditor = (inputKey: string) => {
          const target = groupedInputs.find(item => propertyEditorInputKey(item) === inputKey);
          const sibling = groupedInputs.find(item => item !== target);
          if (!target || !sibling || isMaskedInput(target) || acceptsOnlySecretReference(target)) return null;
          const onExpressionChange: PropertyRowProps["onChange"] = (nextActivity, changedInput, edit) => {
            const changedInputs = Array.isArray(changedInput) ? changedInput : [changedInput];
            if (!changedInputs.some(item => propertyEditorInputKey(item) === inputKey)) {
              commitInputChange(nextActivity, changedInput, edit);
              return;
            }
            const nextSyntax = target.isWrapped === false ? "Literal" : readWrappedInput(nextActivity, target).expression.type;
            if (nextSyntax === "Literal") {
              commitInputChange(nextActivity, changedInput, edit);
              return;
            }
            if (propertyGroup.preserveSiblingOnExpression) {
              commitInputChange(nextActivity, changedInput, edit);
              return;
            }
            if (groupReadOnly || sibling.isReadOnly === true || isMaskedInput(sibling) || acceptsOnlySecretReference(sibling)) return;
            const clearedSibling = writeInputValue(nextActivity, sibling, sibling.isWrapped === false
              ? null
              : withExpression(readWrappedInput(nextActivity, sibling), "Literal", null));
            commitInputChange(clearedSibling, [target, sibling], edit);
          };
          return renderPropertyRow(target, { forceExpressionEditor: true, readOnly: groupReadOnly, onChange: onExpressionChange });
        };
        const validationKey = `${disclosureSignalKey(draftId, activity, groupedInputs[0])}\u001e${propertyGroup.id}`;
        rows.push(
          <fieldset key={`${propertyGroup.id}-${input.name}`} className="wf-property-editor-group" aria-describedby={descriptionId}>
            <legend>{propertyGroup.label}</legend>
            {propertyGroup.description ? <p id={descriptionId}>{propertyGroup.description}</p> : null}
            <GroupEditor
              inputs={groupInputs}
              context={groupContext}
              disabled={groupReadOnly}
              renderExpressionEditor={renderExpressionEditor}
              onChange={onGroupLiteralChange}
              onValidationChange={hasError => reportDisclosureError(validationKey, hasError)}
            />
          </fieldset>
        );
        index = nextIndex;
        continue;
      }
      rows.push(
        <fieldset key={`${propertyGroup.id}-${input.name}`} className="wf-property-editor-group" aria-describedby={descriptionId}>
          <legend>{propertyGroup.label}</legend>
          {propertyGroup.description ? <p id={descriptionId}>{propertyGroup.description}</p> : null}
          {groupedInputs.map(item => renderPropertyRow(item))}
        </fieldset>
      );
      index = nextIndex;
    }
    return rows;
  };
  const renderGroups = (groupsToRender: typeof groups) => groupsToRender.map(group => (
    <section key={group.category} className="wf-property-group">
      {groupsToRender.length > 1 || group.configured || group.category !== "General" ? <h4>{group.label}</h4> : null}
      {renderPropertyRows(group.inputs)}
    </section>
  ));
  return (
    <WorkflowReferenceAuthoringProvider
      workflowState={workflowState}
      workflowInputs={readWorkflowInputs(workflowState.inputs)}
      visibleVariables={visibleVariables}
      status={scopeStatus}
      retry={scopeRetry}
    >
    <ActivityDataSelectionProvider host={activityDataSelection}>
    <div className="wf-properties">
      {showHeading ? <span className="wf-section-label">Properties</span> : null}
      <ExpressionDescriptorStatus
        status={expressionDescriptorStatus}
        hasSnapshot={expressionDescriptors.length > 0}
        onRetry={onRetryDescriptors}
      />
      <VariableWritesSummary activity={activity} descriptor={descriptor} visibleVariables={visibleVariables} scopeReady={scopeStatus === "ready"} workflowState={workflowState} scriptWrites={scriptWrites} />
      <WorkflowStateEffectsSummary descriptor={descriptor} scriptWrites={scriptWrites} />
      {renderGroups(directGroups)}
      {optionalGroups.length > 0 ? (
        <AdvancedSection
          key={[draftId, activity.activityVersionId, activity.nodeId].join("\u001f")}
          label="More options"
          setCount={configuredOptionalCount}
          defaultOpen={configuredOptionalCount > 0}
          allowCollapseWhenSet
          hasError={optionalHasError}
          forceOpen={optionalHasFailure || optionalHasUnreportedEditor}
        >
          {renderGroups(optionalGroups)}
        </AdvancedSection>
      ) : null}
    </div>
    </ActivityDataSelectionProvider>
    </WorkflowReferenceAuthoringProvider>
  );
}

function ExpressionDescriptorStatus({
  status,
  hasSnapshot,
  onRetry
}: {
  status: "loading" | "ready" | "failed";
  hasSnapshot: boolean;
  onRetry?: () => void;
}) {
  if (status === "loading") {
    return <p className="wf-muted" role="status">{hasSnapshot
      ? "Refreshing expression types... Using the last loaded metadata."
      : "Loading expression types..."}</p>;
  }
  if (status === "ready" && !hasSnapshot) {
    return <p className="wf-muted" role="status">No expression types are available.</p>;
  }
  if (status !== "failed") return null;
  return (
    <div className="wf-property-options-error" role="alert">
      <span>{hasSnapshot
        ? "Expression types could not be refreshed. Using the last loaded metadata."
        : "Expression types could not be loaded."}</span>
      {onRetry ? <StudioButton type="button" className="wf-expression-descriptors-retry" onClick={onRetry}>Retry</StudioButton> : null}
    </div>
  );
}

const unavailableEndpointContext = {} as StudioEndpointContext;
const authoringContextDebounceMs = 180;
const validationIdleDebounceMs = 900;

function useExpressionToolingSnapshot(
  tooling: StudioExpressionToolingClient | undefined,
  document: StudioExpressionDocument,
  workflowState: WorkflowDefinitionState,
  enabled: boolean,
  authorizationScope: string,
  authorizationEpoch: number,
  authorizationConfirmationRequired: boolean,
  onAuthorizationConfirmed: () => void
) {
  const [authoringContext, setAuthoringContext] =
    useState<StudioExpressionToolingResult<StudioExpressionAuthoringContext>>();
  const [validation, setValidation] =
    useState<StudioExpressionToolingResult<StudioExpressionValidationResult>>();
  const snapshotScope = useRef<{
    tooling: StudioExpressionToolingClient;
    documentId: string;
    expressionType: string;
    authorizationScope: string;
    authorizationEpoch: number;
  } | undefined>(undefined);
  const previousSourceRef = useRef<string | undefined>(undefined);
  const hadVisibleErrorRef = useRef(false);
  const validateNowRef = useRef<() => void>(() => {});
  const validateNow = useCallback(() => validateNowRef.current(), []);

  useEffect(() => {
    if (!tooling || !enabled) {
      snapshotScope.current = undefined;
      previousSourceRef.current = undefined;
      hadVisibleErrorRef.current = false;
      validateNowRef.current = () => {};
      setAuthoringContext(undefined);
      setValidation(undefined);
      return;
    }

    const previousScope = snapshotScope.current;
    const sameScope = previousScope?.tooling === tooling &&
      previousScope.documentId === document.id &&
      previousScope.expressionType === document.expressionType &&
      previousScope.authorizationScope === authorizationScope &&
      previousScope.authorizationEpoch === authorizationEpoch;
    const isBlankSource = document.source.trim().length === 0;
    const sourceChanged = sameScope && previousSourceRef.current !== document.source;
    const hadVisibleError = sameScope && hadVisibleErrorRef.current;
    snapshotScope.current = {
      tooling, documentId: document.id, expressionType: document.expressionType, authorizationScope, authorizationEpoch
    };
    previousSourceRef.current = document.source;
    if (!sameScope) hadVisibleErrorRef.current = false;
    // Payloads are revision-bound; availability is not. Keep only the generic status while
    // refreshing this expression, so typing clears stale assistance without toggling its hint.
    setAuthoringContext(current => sameScope ? toolingStatusOnly(current) : undefined);
    if (isBlankSource) {
      hadVisibleErrorRef.current = false;
      setValidation(undefined);
    } else {
      setValidation(current => sameScope ? toolingStatusOnly(current) : undefined);
    }

    const controller = new AbortController();
    let contextPromise: Promise<StudioExpressionToolingResult<StudioExpressionAuthoringContext> | undefined> | undefined;
    let contextTimer: number | undefined;
    let fastValidationTimer: number | undefined;
    let validationTimer: number | undefined;
    let pendingErrorValidation: StudioExpressionToolingResult<StudioExpressionValidationResult> | undefined;
    let validationStarted = false;
    let immediateReveal = false;

    const clearValidationTimers = () => {
      if (fastValidationTimer !== undefined) {
        window.clearTimeout(fastValidationTimer);
        fastValidationTimer = undefined;
      }
      if (validationTimer !== undefined) {
        window.clearTimeout(validationTimer);
        validationTimer = undefined;
      }
    };

    const clearAllTimers = () => {
      if (contextTimer !== undefined) {
        window.clearTimeout(contextTimer);
        contextTimer = undefined;
      }
      clearValidationTimers();
    };

    const ensureAuthoringContext = () => {
      if (contextPromise) return contextPromise;
      if (contextTimer !== undefined) {
        window.clearTimeout(contextTimer);
        contextTimer = undefined;
      }
      contextPromise = (async () => {
        try {
          const nextContext = await tooling.getAuthoringContext(document, workflowState, controller.signal);
          if (controller.signal.aborted) return undefined;
          setAuthoringContext(nextContext);
          if ((nextContext.state !== "ready" && nextContext.state !== "supported-empty") || !nextContext.data) {
            clearValidationTimers();
            hadVisibleErrorRef.current = false;
            setValidation(undefined);
            return undefined;
          }
          if (authorizationConfirmationRequired) onAuthorizationConfirmed();
          if (nextContext.data.capabilities?.semanticValidation === false) {
            clearValidationTimers();
            hadVisibleErrorRef.current = false;
            setValidation(undefined);
            return undefined;
          }
          return nextContext;
        } catch {
          if (controller.signal.aborted) return undefined;
          clearValidationTimers();
          const unavailable: StudioExpressionToolingResult<never> = {
            state: "unavailable",
            contractVersion: 1,
            expressionType: document.expressionType
          };
          setAuthoringContext(unavailable);
          hadVisibleErrorRef.current = false;
          setValidation(undefined);
          return undefined;
        }
      })();
      return contextPromise;
    };

    const commitValidation = (nextValidation: StudioExpressionToolingResult<StudioExpressionValidationResult>) => {
      if (controller.signal.aborted) return;
      clearValidationTimers();
      hadVisibleErrorRef.current = hasValidationErrorDiagnostic(nextValidation);
      setValidation(nextValidation);
    };

    const runValidation = (revealErrorsNow: boolean) => {
      if (isBlankSource) return;
      if (revealErrorsNow) {
        immediateReveal = true;
        clearValidationTimers();
        if (pendingErrorValidation) {
          const ready = pendingErrorValidation;
          pendingErrorValidation = undefined;
          commitValidation(ready);
          return;
        }
      }
      if (validationStarted) return;
      validationStarted = true;
      void (async () => {
        const nextContext = await ensureAuthoringContext();
        if (controller.signal.aborted || !nextContext?.data) return;
        try {
          const nextValidation = await tooling.validate(document, nextContext.data, controller.signal);
          if (controller.signal.aborted) return;
          // Reward early: valid results (and non-diagnostic statuses) apply right away.
          // Punish late: new or remaining errors surface on initial focus, on blur, or after an idle pause.
          if (!hasValidationErrorDiagnostic(nextValidation) || immediateReveal) {
            pendingErrorValidation = undefined;
            commitValidation(nextValidation);
            return;
          }
          pendingErrorValidation = nextValidation;
        } catch {
          if (controller.signal.aborted) return;
          clearValidationTimers();
          const unavailable: StudioExpressionToolingResult<never> = {
            state: "unavailable",
            contractVersion: 1,
            expressionType: document.expressionType
          };
          setAuthoringContext(unavailable);
          hadVisibleErrorRef.current = false;
          setValidation(undefined);
        }
      })();
    };

    contextTimer = window.setTimeout(() => {
      contextTimer = undefined;
      void ensureAuthoringContext();
    }, authoringContextDebounceMs);

    if (!isBlankSource) {
      if (!sourceChanged) {
        validationTimer = window.setTimeout(() => {
          validationTimer = undefined;
          runValidation(true);
        }, authoringContextDebounceMs);
      } else {
        if (hadVisibleError) {
          fastValidationTimer = window.setTimeout(() => {
            fastValidationTimer = undefined;
            runValidation(false);
          }, authoringContextDebounceMs);
        }
        validationTimer = window.setTimeout(() => {
          validationTimer = undefined;
          runValidation(true);
        }, validationIdleDebounceMs);
      }
    }

    const flushValidation = () => {
      clearAllTimers();
      if (isBlankSource) return;
      runValidation(true);
    };
    validateNowRef.current = flushValidation;

    return () => {
      if (validateNowRef.current === flushValidation) validateNowRef.current = () => {};
      clearAllTimers();
      controller.abort();
    };
  }, [
    authorizationConfirmationRequired,
    authorizationEpoch,
    authorizationScope,
    document,
    enabled,
    onAuthorizationConfirmed,
    tooling,
    workflowState
  ]);

  return { authoringContext, validation, validateNow };
}

function hasValidationErrorDiagnostic(
  snapshot: StudioExpressionToolingResult<StudioExpressionValidationResult> | undefined
) {
  return snapshot?.data?.diagnostics.some(diagnostic => diagnostic.severity === "error") ?? false;
}

function toolingStatusOnly<T>(snapshot: StudioExpressionToolingResult<T> | undefined): StudioExpressionToolingResult<T> | undefined {
  return snapshot ? {
    state: snapshot.state,
    contractVersion: snapshot.contractVersion,
    expressionType: snapshot.expressionType
  } : undefined;
}

function useExpressionToolingAuthorization(scope: string) {
  const [state, setState] = useState({ available: true, confirmationRequired: false, epoch: 0 });
  useEffect(() => {
    const revoke = () => setState(current => ({
      available: false,
      confirmationRequired: true,
      epoch: current.epoch + 1
    }));
    const restore = () => setState(current => ({
      available: true,
      confirmationRequired: true,
      epoch: current.epoch + 1
    }));
    window.addEventListener(authSessionEndedEvent, revoke);
    window.addEventListener(authSessionStartedEvent, restore);
    return () => {
      window.removeEventListener(authSessionEndedEvent, revoke);
      window.removeEventListener(authSessionStartedEvent, restore);
    };
  }, []);
  const confirm = useCallback(() => {
    setState(current => ({ ...current, confirmationRequired: false }));
    window.dispatchEvent(new CustomEvent(expressionToolingAuthorizationRestoredEvent, {
      detail: { scope }
    }));
  }, [scope]);
  return { ...state, confirm };
}

type PropertyRowProps = {
  readOnly: boolean;
  activity: ActivityNode;
  activityDescriptor: StudioActivityDescriptor;
  isActivityDefinitionGraph: boolean;
  endpointContext: StudioEndpointContext;
  draftId: string;
  expressionTooling?: StudioExpressionToolingClient;
  workflowState: WorkflowDefinitionState;
  expressionEditorSessionScope: string;
  toolingAuthorizationAvailable: boolean;
  toolingAuthorizationEpoch: number;
  toolingAuthorizationConfirmationRequired: boolean;
  onToolingAuthorizationConfirmed(): void;
  input: StudioActivityInputDescriptor;
  focusInputKey?: string | null;
  focusInputRequest?: number;
  editors: StudioActivityPropertyEditorContribution[];
  expressionEditors: StudioExpressionEditorContribution[];
  expressionDescriptors: StudioExpressionDescriptor[];
  conversionProfiles: ConversionProfileReference[];
  toolingActive: boolean;
  onToolingFocus(property: string): void;
  disclosureSignalKey: string;
  onDisclosureErrorChange(key: string, hasError: boolean): void;
  onDisclosureFailureChange(key: string, hasFailure: boolean): void;
  onDisclosureFallbackChange(key: string, shouldForceOpen: boolean): void;
  forceExpressionEditor?: boolean;
  onChange(activity: ActivityNode, input: StudioActivityInputDescriptor | StudioActivityInputDescriptor[], edit?: StudioExpressionEditorEdit): void;
};

function PropertyRow({
  readOnly: panelReadOnly,
  activity,
  activityDescriptor,
  isActivityDefinitionGraph,
  endpointContext,
  draftId,
  expressionTooling,
  workflowState,
  expressionEditorSessionScope,
  toolingAuthorizationAvailable,
  toolingAuthorizationEpoch,
  toolingAuthorizationConfirmationRequired,
  onToolingAuthorizationConfirmed,
  input,
  focusInputKey,
  focusInputRequest,
  editors,
  expressionEditors,
  expressionDescriptors,
  conversionProfiles,
  toolingActive,
  onToolingFocus,
  disclosureSignalKey,
  onDisclosureErrorChange,
  onDisclosureFailureChange,
  onDisclosureFallbackChange,
  forceExpressionEditor,
  onChange
}: PropertyRowProps) {
  const readOnly = panelReadOnly || input.isReadOnly === true;
  // A secret-only input offers the secret picker and nothing else: no other syntax, no literal or expanded
  // editor and no conversion control, so no control on the row can write anything but a Secret Reference
  // or a clear (elsa-foundation spec 188, workflow secret safety).
  const secretOnly = acceptsOnlySecretReference(input);
  const dynamicOptions = useActivityInputOptions(endpointContext, workflowState, activity, activityDescriptor, input);
  const [failedOptionsScope, setFailedOptionsScope] = useState<string>();
  const reportedEditorSignals = useRef(new Set<string>());
  const reportedEditorFallbackSignals = useRef(new Set<string>());
  const currentDisclosureScope = useRef(disclosureSignalKey);
  currentDisclosureScope.current = disclosureSignalKey;
  const reportEditorValidation = useCallback((instanceKey: string, hasError: boolean) => {
    if (currentDisclosureScope.current !== disclosureSignalKey) return;
    const signalKey = `${disclosureSignalKey}\u001e${instanceKey}`;
    if (hasError) reportedEditorSignals.current.add(signalKey);
    else reportedEditorSignals.current.delete(signalKey);
    onDisclosureErrorChange(signalKey, hasError);
  }, [disclosureSignalKey, onDisclosureErrorChange]);
  const reportEditorFallback = useCallback((instanceKey: string, shouldForceOpen: boolean) => {
    if (currentDisclosureScope.current !== disclosureSignalKey) return;
    const signalKey = `${disclosureSignalKey}\u001e${instanceKey}`;
    if (shouldForceOpen) reportedEditorFallbackSignals.current.add(signalKey);
    else reportedEditorFallbackSignals.current.delete(signalKey);
    onDisclosureFallbackChange(signalKey, shouldForceOpen);
  }, [disclosureSignalKey, onDisclosureFallbackChange]);
  useEffect(() => {
    const scopeKey = disclosureSignalKey;
    return () => {
      const prefix = `${scopeKey}\u001e`;
      for (const key of [...reportedEditorSignals.current]) {
        if (!key.startsWith(prefix)) continue;
        reportedEditorSignals.current.delete(key);
        onDisclosureErrorChange(key, false);
      }
      for (const key of [...reportedEditorFallbackSignals.current]) {
        if (!key.startsWith(prefix)) continue;
        reportedEditorFallbackSignals.current.delete(key);
        onDisclosureFallbackChange(key, false);
      }
    };
  }, [disclosureSignalKey, onDisclosureErrorChange, onDisclosureFallbackChange]);
  useEffect(() => {
    if (dynamicOptions.status === "error") setFailedOptionsScope(disclosureSignalKey);
    else if (dynamicOptions.status === "ready" || dynamicOptions.status === "idle") setFailedOptionsScope(undefined);
  }, [disclosureSignalKey, dynamicOptions.status]);
  const provider = readOptionsProvider(input);
  const effectiveInput = provider ? {
    ...input,
    uiSpecifications: { ...input.uiSpecifications, options: dynamicOptions.options }
  } : input;
  const takesUnlistedValues = input.uiHint?.toLowerCase() === "combobox";
  const editorDisabled = readOnly || (!!provider && !takesUnlistedValues && dynamicOptions.status !== "ready");
  const context: StudioActivityPropertyEditorContext = {
    activity, activityId: activity.nodeId, expressionDescriptors, readOnly: editorDisabled,
    inputValues: readLiteralInputValues(activity, activityDescriptor),
    setLiteralInputs: values => {
      const current = latestProperty.current;
      if (current.editorDisabled || current.activity.nodeId !== activity.nodeId) return;
      let next = current.activity;
      const changed: StudioActivityInputDescriptor[] = [];
      for (const [key, value] of Object.entries(values)) {
        const target = current.activityDescriptor.inputs.find(item => (item.referenceKey || item.name) === key);
        if (!target || target.isReadOnly || isMaskedInput(target) || acceptsOnlySecretReference(target) || isVariableReferenceInput(target)) continue;
        changed.push(target);
        next = writeInputValue(next, target, target.isWrapped === false ? value : withExpression(readWrappedInput(next, target), "Literal", value));
      }
      current.onChange(next, changed);
    }
  };
  const editor = forceExpressionEditor ? undefined : resolveEditor(editors, effectiveInput, context);
  const wrapped = input.isWrapped !== false ? readWrappedInput(activity, input) : null;
  const syntax = wrapped?.expression.type ?? (secretOnly ? secretSyntax : "Literal");
  const dataSelectionAvailable = useActivityDataSelectionAvailable();
  const dataReferenceDescriptor = [activityResultExpressionDescriptor, ...activityDataMemberDescriptors,
    { type: "WorkflowRequest", displayName: "Request input", editingMode: "reference" as const }].find(descriptor => descriptor.type === syntax);
  const offersChooseData = dataSelectionAvailable && wrapped != null && !dataReferenceDescriptor &&
    offersActivityData(input, readOnly, editor?.id);
  // A stored activity output is a reference the server's expression catalog does not list. Naming it lets the syntax
  // picker show the current mode and keep the way back to a fixed value or an expression. Where Choose data is
  // offered, the picker also lists "Activity output…", which opens the chooser without switching anything yet.
  const listsActivityOutput = expressionDescriptors.some(descriptor => descriptor.type === activityResultSyntax);
  // Listed first (it sorts first by name too), so the entry is visible without scrolling the picker.
  const rowDescriptors = dataReferenceDescriptor && !expressionDescriptors.some(descriptor => descriptor.type === syntax)
    ? [dataReferenceDescriptor, ...expressionDescriptors]
    : offersChooseData && !listsActivityOutput
      ? [chooseActivityOutputDescriptor, ...expressionDescriptors]
      : expressionDescriptors;
  const syntaxDescriptors = secretOnly
    ? rowDescriptors.filter(descriptor => descriptor.type === secretSyntax)
    : rowDescriptors;
  const expressionDescriptor = rowDescriptors.find(descriptor => descriptor.type === syntax);
  const editingMode = expressionDescriptor?.editingMode;
  // A masked input shows what it stores only under author code or a reference (showsMaskedValue); under any other
  // syntax, Literal and Object included, its value is masked. This flag is read, from the row's current state, by
  // the value editor, canExpandEditor (and through it the expanded editor) and the inline expression context, and
  // it blanks the expression documents; a new surface that renders the row's value must read it too. Secret-only
  // inputs, a subset of masked inputs, take their own branch below, and their documents carry nothing either.
  const valueMasked = !secretOnly && isMaskedInput(input) && !showsMaskedValue(editingMode);
  const value = getLiteralEditorValue(activity, input);
  const portableDefinition = wrapped ? readPortableExpressionDefinition(value, syntax) : null;
  const workflowInputs = readWorkflowInputs(workflowState.inputs);
  const hasWorkflowInputBinding = Object.values(portableDefinition?.parameters ?? {}).some(binding => {
    const record = asRecord(binding);
    return typeof record?.kind === "string" && record.kind.toLowerCase() === "workflowrequest";
  });
  const activityInputReferenceKey = readWorkflowRequestMemberKey(value, syntax);
  const editorValue = portableDefinition?.source ?? value;
  const expressionSource = valueMasked || secretOnly || editorValue == null ? "" : String(editorValue);
  const documentVersions = useRef(new Map<string, { key: string; version: number }>());
  const propertyKey = input.referenceKey?.trim() || input.name;
  const toolingPropertyKey = `${activity.nodeId}\u001f${propertyKey}`;
  const activateTooling = useCallback(() => onToolingFocus(toolingPropertyKey), [onToolingFocus, toolingPropertyKey]);
  const documentKey = `${draftId}\u001f${activity.nodeId}\u001f${propertyKey}\u001f${syntax}`;
  const previousDocumentVersion = documentVersions.current.get(documentKey);
  const documentVersion = advanceActivityExpressionRevision(previousDocumentVersion, expressionSource,
    valueMasked || secretOnly ? null : portableDefinition);
  documentVersions.current.set(documentKey, documentVersion);
  const expressionDocument = useMemo(() => createActivityExpressionDocument({
    draftId,
    activityId: activity.nodeId,
    propertyKey,
    expressionType: syntax,
    source: expressionSource,
    sourceVersion: documentVersion.version
  }), [activity.nodeId, documentVersion.version, draftId, expressionSource, propertyKey, syntax]);
  const toolingSnapshot = useExpressionToolingSnapshot(
    expressionTooling,
    expressionDocument,
    workflowState,
    toolingAuthorizationAvailable && toolingActive && wrapped != null && editingMode === "text",
    expressionEditorSessionScope,
    toolingAuthorizationEpoch,
    toolingAuthorizationConfirmationRequired,
    onToolingAuthorizationConfirmed
  );
  // A value whose shape disagrees with the editor is left to the generic Object editor — routing it here
  // would let that editor coerce the authored value away on first edit. A module-owned expression editor
  // that claims this input (not the generic Object JSON editor) replaces the dictionary table.
  const genericDictionaryType = wrapped && !isRepeaterOptOut(effectiveInput) && (editingMode === "literal" || syntax === "Object")
    && !conflictsWithStructuredEditor("dictionary", value)
    ? describeDictionaryForInput(effectiveInput)
    : null;
  const collectionType = wrapped && editingMode === "literal" && !isRepeaterOptOut(effectiveInput)
    && !conflictsWithStructuredEditor("collection", value)
    ? describeCollectionForInput(effectiveInput)
    : null;
  const makeExpressionContext = (
    targetSyntax: string,
    surface: StudioExpressionEditorContext["surface"] = "inline"
  ): StudioExpressionEditorContext => ({
    activity,
    descriptor: effectiveInput,
    expressionDescriptors,
    readOnly,
    surface,
    syntax: targetSyntax,
    document: targetSyntax === syntax ? expressionDocument : createActivityExpressionDocument({
      draftId,
      activityId: activity.nodeId,
      propertyKey,
      expressionType: targetSyntax,
      source: expressionSource,
      sourceVersion: 0
    }),
    tooling: expressionTooling,
    editorSessionScope: expressionEditorSessionScope,
    onFocus: activateTooling,
    onBlur: toolingSnapshot.validateNow,
    authoringContext: targetSyntax === syntax ? toolingSnapshot.authoringContext : undefined,
    validation: targetSyntax === syntax ? toolingSnapshot.validation : undefined
  });
  const inlineExpressionContext: StudioExpressionEditorContext | null = wrapped && !valueMasked ? makeExpressionContext(syntax) : null;
  const currentRequiresAdmission = editingMode === "structured" || editingMode === "reference";
  const admittedExpressionEditor = inlineExpressionContext && currentRequiresAdmission
    ? resolveAdmittedExpressionEditor(expressionEditors, inlineExpressionContext)
    : null;
  const inlineExpressionEditor = inlineExpressionContext
    ? currentRequiresAdmission ? admittedExpressionEditor : resolveExpressionEditor(expressionEditors, inlineExpressionContext)
    : null;
  const takesJson = !!wrapped && !valueMasked && isJsonElementTypeName(input.typeName) &&
    (syntax === "Object" || (syntax === "Literal" && !forceExpressionEditor)) &&
    (readCollectionKind(input) ?? "single") === "single" &&
    (!editor || editor.id === "studio.property.text-fallback") &&
    (!inlineExpressionEditor || inlineExpressionEditor.id === objectExpressionEditorId);
  const moduleOwnedStructured = replacesGenericDictionaryEditor(inlineExpressionEditor, syntax);
  const dictionaryType = moduleOwnedStructured ? null : genericDictionaryType;
  const InlineExpressionEditorComponent = inlineExpressionEditor?.surfaces.inline;
  const inlineDiagnosticProvider = inlineExpressionContext
    ? resolveExpressionDiagnosticProvider(expressionEditors, inlineExpressionContext)
    : null;
  const inlineDiagnostics = inlineDiagnosticProvider && inlineExpressionContext
    ? getExpressionEditorDiagnostics(inlineDiagnosticProvider, inlineExpressionContext, editorValue)
    : [];
  const semanticValidation = toolingSnapshot.validation;
  const semanticValidationData = semanticValidation?.data;
  const currentSemanticDiagnostics = semanticValidation?.state === "ready" && semanticValidationData &&
    semanticValidationData.documentId === expressionDocument.id &&
    semanticValidationData.sourceVersion === expressionDocument.sourceVersion &&
    semanticValidationData.contextVersion === semanticValidation.contextVersion &&
    semanticValidationData.contextVersion === toolingSnapshot.authoringContext?.data?.version
    ? semanticValidationData.diagnostics
    : [];
  const hasRowError = inlineDiagnostics.some(diagnostic => diagnostic.severity === "error") ||
    currentSemanticDiagnostics.some(diagnostic => diagnostic.severity === "error");
  useEffect(() => {
    onDisclosureErrorChange(disclosureSignalKey, hasRowError);
    return () => onDisclosureErrorChange(disclosureSignalKey, false);
  }, [disclosureSignalKey, hasRowError, onDisclosureErrorChange]);
  const hasSelectedInlineExpressionEditor = Boolean(InlineExpressionEditorComponent && inlineExpressionContext);
  useEffect(() => {
    reportEditorFallback("inline-expression", hasSelectedInlineExpressionEditor);
    return () => reportEditorFallback("inline-expression", false);
  }, [hasSelectedInlineExpressionEditor, reportEditorFallback]);
  useEffect(() => {
    const hasFailure = failedOptionsScope === disclosureSignalKey;
    onDisclosureFailureChange(disclosureSignalKey, hasFailure);
    return () => onDisclosureFailureChange(disclosureSignalKey, false);
  }, [disclosureSignalKey, failedOptionsScope, onDisclosureFailureChange]);
  // The type decides whether an input is a list: `uiHint: "singleline"` is common on list inputs too.
  const structuredCollectionType = !moduleOwnedStructured && editingMode === "structured" && admittedExpressionEditor && !isRepeaterOptOut(effectiveInput)
    ? describeCollectionForInput(effectiveInput)
    : null;
  const isCollectionEditor = dictionaryType != null || collectionType != null || structuredCollectionType != null;
  const canExpandEditor = Boolean(wrapped && !secretOnly && !valueMasked && (
    takesJson ||
    dictionaryType != null ||
    editingMode === "text" ||
    (moduleOwnedStructured && !!inlineExpressionEditor?.surfaces.expanded) ||
    (!isCollectionEditor && editingMode === "structured" && !!inlineExpressionEditor?.surfaces.expanded) ||
    (!isCollectionEditor && editingMode === "literal" && isExpandableTextInput(input, editor?.id))
  ));
  const inputDrafts = useInputDrafts();
  const [expandRequested, setExpandRequested] = useState(false);
  // The expanded editor is open only while the row may expand, whatever opened it and whatever changed since.
  const expanded = expandRequested && canExpandEditor;
  const [focusRequested, setFocusRequested] = useState(false);
  const [conversionOpen, setConversionOpen] = useState(false);
  const [canSerializeJsonString, setCanSerializeJsonString] = useState(false);
  const [inputBindingsOpen, setInputBindingsOpen] = useState(false);
  const [pendingTransition, setPendingTransition] = useState<{
    descriptor: StudioExpressionDescriptor;
    nextValue: unknown;
    replacesValue: boolean;
    discardedBindingCount: number;
  } | null>(null);
  const [chooser, setChooser] = useState<{ nodeId: string; from: "menu" | "syntax" } | null>(null);
  const rowRef = useRef<HTMLDivElement>(null);
  const isValidationFocusTarget = !!focusInputKey &&
    (input.name === focusInputKey || input.referenceKey?.trim() === focusInputKey);
  const portalThemeRef = useRef<HTMLDivElement>(null);
  const cancelTransitionRef = useRef<HTMLButtonElement>(null);
  const chooserAnchorRef = useRef<HTMLSpanElement>(null);
  const transitionDescriptionId = useId();
  const conversionMode = wrapped ? readConversionMode(wrapped.conversion) : "auto";
  const conversionAuthored = wrapped ? !isDefaultConversion(wrapped.conversion) : false;
  const conversionModeDisplayName =
    conversionModeDescriptors.find(descriptor => descriptor.mode === conversionMode)?.displayName ?? "Auto";
  const conversionCaption = wrapped
    ? `${describeInferredSource(wrapped.expression.type, wrapped.expression.value, conversionMode)} → ${formatInputTypeName(input)}`
    : "";
  const latestProperty = useRef({ activity, input, onChange, activityDescriptor, editorDisabled });
  latestProperty.current = { activity, input, onChange, activityDescriptor, editorDisabled };

  useLayoutEffect(() => {
    if (!expanded) return;
    const source = rowRef.current?.closest(workflowThemeScopeSelector) ?? null;
    const apply = () => copyThemeCustomProperties(source, portalThemeRef.current);
    apply();
    const observer = new MutationObserver(apply);
    const root = (rowRef.current?.ownerDocument ?? document).documentElement;
    observer.observe(root, { attributes: true, attributeFilter: [...workflowThemeRootAttributes] });
    if (source) observer.observe(source, { attributes: true, attributeFilter: ["class", "style"] });
    return () => observer.disconnect();
  }, [expanded]);

  // A change that leaves the row unexpandable has already closed the expanded editor (`expanded`). Drop the request
  // so it does not reopen by itself, and bring focus back to the row only when focus went with the editor: focus
  // the author moved elsewhere, such as onto another activity, stays put. Focus moves here rather than in an
  // animation frame because dropping the request re-runs this effect, whose cleanup would cancel the frame; the
  // field focus below still runs later and wins.
  useEffect(() => {
    if (!expandRequested || canExpandEditor) return;
    setExpandRequested(false);
    const focused = document.activeElement;
    if (focused && focused !== document.body && !rowRef.current?.contains(focused)) return;
    rowRef.current?.querySelector<HTMLButtonElement>(".wf-syntax-picker-trigger")?.focus();
  }, [canExpandEditor, expandRequested]);

  useEffect(() => {
    if (!focusRequested) return;
    const frame = requestAnimationFrame(() => {
      const editor = rowRef.current?.querySelector<HTMLElement>(
        "input:not(:disabled), textarea:not(:disabled), select:not(:disabled), [contenteditable='true'], [data-studio-code-editor] > .studio-code-editor-preview:not(:disabled)"
      );
      if (editor) editor.focus();
      // A picker that still loads its choices can't take the focus; the syntax picker beside it can.
      else if (!rowRef.current?.contains(document.activeElement)) rowRef.current?.querySelector<HTMLElement>(".wf-syntax-picker-trigger")?.focus();
      setFocusRequested(false);
    });
    return () => cancelAnimationFrame(frame);
  }, [focusRequested]);

  useEffect(() => {
    if (!isValidationFocusTarget || focusInputRequest == null) return;
    setFocusRequested(true);
  }, [focusInputKey, focusInputRequest, isValidationFocusTarget]);

  useEffect(() => {
    if (!pendingTransition) return;
    const frame = requestAnimationFrame(() => cancelTransitionRef.current?.focus());
    return () => cancelAnimationFrame(frame);
  }, [pendingTransition]);

  useEffect(() => {
    if (!conversionOpen) return;
    // Scoped to the conversion control — a bare trigger query would hit the row's own syntax picker.
    const frame = requestAnimationFrame(() =>
      rowRef.current?.querySelector<HTMLButtonElement>(".wf-conversion-control .wf-syntax-picker-trigger")?.focus());
    return () => cancelAnimationFrame(frame);
  }, [conversionOpen]);

  // A cleared activity output leaves the row untouched; once it renders that way, focus moves to its menu
  // (or, where it has none, the syntax picker) instead of falling to the document with the removed reference.
  const focusAfterClear = useRef(false);
  useEffect(() => {
    if (!focusAfterClear.current || syntax === activityResultSyntax) return;
    focusAfterClear.current = false;
    const frame = requestAnimationFrame(() => {
      (fieldMenuTrigger(rowRef.current) ?? rowRef.current?.querySelector<HTMLButtonElement>(".wf-syntax-picker-trigger"))?.focus();
    });
    return () => cancelAnimationFrame(frame);
  }, [syntax]);

  const closeConversion = () => {
    setConversionOpen(false);
    requestAnimationFrame(() => fieldMenuTrigger(rowRef.current)?.focus());
  };

  const setRaw = useCallback((nextValue: unknown, edit?: StudioExpressionEditorEdit) => {
    const current = latestProperty.current;
    const currentWrapped = current.input.isWrapped !== false
      ? readWrappedInput(current.activity, current.input)
      : null;
    const cleared = clearSecretOnlyInput(current.activity, current.input, nextValue);
    if (cleared) {
      current.onChange(cleared, current.input);
      return;
    }
    const clearsReference = nextValue === null &&
      (currentWrapped?.expression.type === "Connection" || currentWrapped?.expression.type === activityResultSyntax ||
        currentWrapped?.expression.type === "WorkflowRequest" || activityDataMemberDescriptors.some(descriptor => descriptor.type === currentWrapped?.expression.type));
    if (clearsReference) {
      // Clearing a reference unbinds the input, so it is untouched again rather than holding an empty reference.
      current.onChange(unsetInput(current.activity, current.input), current.input);
      if (currentWrapped?.expression.type !== "Connection") focusAfterClear.current = true;
      return;
    }
    const portableDefinition = currentWrapped
      ? readPortableExpressionDefinition(currentWrapped.expression.value, currentWrapped.expression.type)
      : null;
    const next = currentWrapped
      ? withLiteralValue(currentWrapped, portableDefinition && typeof nextValue === "string" && !edit
        ? { ...portableDefinition, source: nextValue }
        : nextValue)
      : nextValue;
    const nextActivity = writeInputValue(current.activity, current.input, next);
    if (edit) current.onChange(nextActivity, current.input, edit); else current.onChange(nextActivity, current.input);
  }, []);

  const getUnavailableReason = (descriptor: StudioExpressionDescriptor): string | null => {
    if (descriptor.editingMode === "literal" || descriptor.editingMode === "text") return null;
    // Listed only where Choose data is offered; it opens the chooser rather than an editor of its own.
    if (descriptor === chooseActivityOutputDescriptor) return null;
    const targetContext = makeExpressionContext(descriptor.type);
    const candidates = expressionEditors.filter(editor => editor.supports(targetContext));
    if (!candidates.some(editor => !!editor.surfaces.inline)) {
      return `${descriptor.displayName || descriptor.type} requires an inline editor Contribution.`;
    }
    if (!candidates.some(editor => !!editor.surfaces.inline && !!editor.createDefaultValue)) {
      return `${descriptor.displayName || descriptor.type} requires a default value factory.`;
    }
    return null;
  };

  const getTargetDefaultValue = (descriptor: StudioExpressionDescriptor): unknown => {
    if (descriptor.editingMode === "literal") return getLiteralDefaultValue(input);
    const targetContext = makeExpressionContext(descriptor.type);
    const provider = descriptor.editingMode === "structured" || descriptor.editingMode === "reference"
      ? resolveAdmittedExpressionEditor(expressionEditors, targetContext)
      : resolveExpressionDefaultProvider(expressionEditors, targetContext);
    if (provider?.createDefaultValue) return provider.createDefaultValue(targetContext);
    if (descriptor.editingMode === "text") return "";
    return null;
  };

  const applyTransition = (descriptor: StudioExpressionDescriptor, nextValue: unknown) => {
    if (!wrapped) return;
    setPendingTransition(null);
    setFocusRequested(true);
    onChange(nextValue === null && descriptor.editingMode === "literal"
      ? clearInputValue(activity, input)
      : writeInputValue(activity, input, withExpression(wrapped, descriptor.type, nextValue)), input);
  };

  const cancelTransition = () => {
    setPendingTransition(null);
    requestAnimationFrame(() => rowRef.current?.querySelector<HTMLButtonElement>(".wf-syntax-picker-trigger")?.focus());
  };

  const closeExpanded = () => {
    setExpandRequested(false);
    requestAnimationFrame(() => rowRef.current?.querySelector<HTMLButtonElement>(
      ".wf-dictionary-open-expanded, .wf-expression-expand-button"
    )?.focus());
  };

  const setSyntax = (nextSyntax: string) => {
    if (!wrapped || nextSyntax === syntax) return;
    // "Activity output…" opens the chooser; the input changes only once an output is chosen.
    if (nextSyntax === activityResultSyntax && offersChooseData) {
      setChooser({ nodeId: activity.nodeId, from: "syntax" });
      return;
    }
    const nextDescriptor = expressionDescriptors.find(descriptor => descriptor.type === nextSyntax);
    if (!nextDescriptor || getUnavailableReason(nextDescriptor)) return;
    // Text that isn't JSON yet goes along: the author may find out here that it is an expression.
    const unfinishedJson = takesJson ? inputDrafts.read<string>(activity, input) : null;
    const transitionValue = unfinishedJson ?? portableDefinition?.source ?? value;
    const transition = planInputSyntaxTransition(
      input,
      unfinishedJson ? "literal" : editingMode ?? "structured",
      nextDescriptor.editingMode,
      transitionValue,
      getTargetDefaultValue(nextDescriptor)
    );
    const discardedBindingCount = portableDefinition && nextDescriptor.editingMode !== "text"
      ? Object.keys(portableDefinition.parameters).length
      : 0;
    const requiresConfirmation = transition.requiresConfirmation || discardedBindingCount > 0;
    const nextValue = portableDefinition
      ? nextDescriptor.editingMode === "text"
        ? { ...portableDefinition, language: nextSyntax }
        : nextDescriptor.editingMode === "literal"
          ? isStringType(input.typeName)
            ? portableDefinition.source
            : transition.nextValue
          : transition.nextValue
      : transition.nextValue;
    if (requiresConfirmation) {
      setExpandRequested(false);
      setPendingTransition({
        descriptor: nextDescriptor,
        nextValue,
        replacesValue: transition.requiresConfirmation,
        discardedBindingCount
      });
      return;
    }
    applyTransition(nextDescriptor, nextValue);
  };

  // Stores the server's binding unchanged as one edit. Replacing authored content asks first, as any lossy
  // syntax switch does; an untouched input has nothing to lose.
  const chooseData = (binding: ActivityDataBinding) => {
    if (!wrapped || latestProperty.current.editorDisabled || latestProperty.current.activity.nodeId !== activity.nodeId) return;
    const descriptor = binding.expressionType === activityResultSyntax
      ? expressionDescriptors.find(candidate => candidate.type === activityResultSyntax) ?? activityResultExpressionDescriptor
      : expressionDescriptors.find(candidate => candidate.type === binding.expressionType)
        ?? activityDataMemberDescriptors.find(candidate => candidate.type === binding.expressionType)
        ?? (binding.expressionType === "WorkflowRequest" ? { type: "WorkflowRequest", displayName: "Request input", editingMode: "reference" as const } : undefined);
    if (!descriptor) return;
    const untouched = !Object.prototype.hasOwnProperty.call(latestProperty.current.activity, getInputPropertyName(input));
    const dataKinds = [activityResultSyntax, "Variable", "Input", "WorkflowRequest", ...activityDataMemberDescriptors.map(descriptor => descriptor.type)];
    const replacesReference = editingMode === "reference" && descriptor.editingMode === "reference" && dataKinds.includes(syntax) && dataKinds.includes(binding.expressionType);
    const replacesValue = !untouched && !replacesReference && planInputSyntaxTransition(
      input,
      editingMode ?? "structured",
      descriptor.editingMode,
      portableDefinition?.source ?? value,
      binding.value
    ).requiresConfirmation;
    const discardedBindingCount = portableDefinition ? Object.keys(portableDefinition.parameters).length : 0;
    if (replacesValue || discardedBindingCount > 0) {
      setExpandRequested(false);
      setPendingTransition({ descriptor, nextValue: binding.value, replacesValue, discardedBindingCount });
      return;
    }
    applyTransition(descriptor, binding.value);
  };
  // The chooser opens from the Choose data action or the syntax picker's "Activity output…" entry, for this activity
  // only: showing another activity in the same row closes it, so a pending choice cannot land in that activity's input.
  const chooserOpen = chooser?.nodeId === activity.nodeId;
  const closeChooser = (focus: "opener" | "next" | "previous" | "none") => {
    const from = chooser?.from;
    setChooser(null);
    if (focus === "none") return;
    const opener = (from === "syntax" ? rowRef.current?.querySelector<HTMLElement>(".wf-syntax-picker-trigger") : null)
      ?? fieldMenuTrigger(rowRef.current);
    if (focus === "opener") opener?.focus();
    else focusBeside(opener, focus);
  };
  // The whole collection concept resolves to a single node: a collection-scoped editor when one claims
  // the value (e.g. a multi-select for option sets), otherwise a repeater of per-element editors.
  const collectionEditor = collectionType
    ? (
      <CollectionValueEditor
        input={effectiveInput}
        elementTypeName={collectionType.elementTypeName}
        value={value}
        editors={editors}
        context={context}
        disabled={editorDisabled}
        validationScopeKey={disclosureSignalKey}
        onValidationChange={reportEditorValidation}
        onDisclosureFallbackChange={reportEditorFallback}
        onChange={setRaw}
      />
    )
    : null;
  const dictionaryEditor = dictionaryType ? (
    <DictionaryValueEditor
      key={expanded ? "dictionary-inline-expanded" : "dictionary-inline-collapsed"}
      input={effectiveInput}
      valueTypeName={dictionaryType.valueTypeName}
      value={value}
      editors={editors}
      context={context}
      disabled={editorDisabled}
      validationScopeKey={disclosureSignalKey}
      onValidationChange={reportEditorValidation}
      onDisclosureFallbackChange={reportEditorFallback}
      onOpenExpanded={() => setExpandRequested(true)}
      onChange={setRaw}
    />
  ) : null;
  const contributedExpressionEditor = InlineExpressionEditorComponent && inlineExpressionContext ? (
    <ActivityDataBindingChangeProvider onSelect={chooseData} onOpenConversion={() => setConversionOpen(true)}
      onJsonSerializationAvailabilityChange={setCanSerializeJsonString}><ExpressionEditorWithDataInsertion
      editor={InlineExpressionEditorComponent} contribution={inlineExpressionEditor} ownerValue={value}
      descriptor={effectiveInput}
      syntax={syntax}
      value={editorValue}
      disabled={editingMode === "structured" ? editorDisabled : readOnly}
      initialFocus={focusRequested && !expanded}
      context={inlineExpressionContext}
      onExpand={secretOnly ? undefined : () => {
        activateTooling();
        setExpandRequested(true);
      }}
      onChange={setRaw}
      onValidationChange={hasError => reportEditorValidation("expression", hasError)}
    /></ActivityDataBindingChangeProvider>
  ) : null;
  // A secret-only input never falls back to a text or literal editor: without a secret picker it shows the
  // same unavailable state any syntax without an editor shows.
  const valueEditor = forceExpressionEditor && syntax === "Literal" ? (
    <p className="wf-expression-editor-hint" role="status">Choose an expression syntax to configure this assignment.</p>
  ) : secretOnly ? (
    contributedExpressionEditor ?? <UnavailableExpressionEditor syntax={syntax} />
  ) : valueMasked ? (
    // Only the masked editor, for a single value in a known literal mode: any other editor would show the value and
    // the masked editor cannot edit a dictionary or a list, so everything else says the value is masked.
    editingMode === "literal" && editor?.id === maskedPropertyEditorId && !dictionaryType && !collectionType
      ? renderEditor(editor, effectiveInput, value, editorDisabled, context, setRaw, disclosureSignalKey, reportEditorValidation, reportEditorFallback)
      : (
        <p className="wf-expression-editor-hint" role="status">
          This value is masked. It is preserved and read-only here.
        </p>
      )
  ) : takesJson ? (
    <JsonInputEditor activity={activity} input={effectiveInput} disabled={editorDisabled} initialFocus={focusRequested && !expanded}
      onChange={next => onChange(next, input)} />
  ) : editingMode === "text" && inlineExpressionContext ? (
    contributedExpressionEditor ?? (
      <GenericTextExpressionEditor
        descriptor={effectiveInput}
        syntax={syntax}
        value={editorValue}
        disabled={readOnly}
        initialFocus={focusRequested && !expanded}
        context={inlineExpressionContext}
        onChange={setRaw}
      />
    )
  ) : dictionaryEditor ?? collectionEditor ?? contributedExpressionEditor ?? (editingMode === "literal"
    ? renderEditor(editor, effectiveInput, value, editorDisabled, context, setRaw, disclosureSignalKey, reportEditorValidation, reportEditorFallback)
    : <UnavailableExpressionEditor syntax={syntax} />);
  const isEmptyActivityJavaScriptValue = isActivityDefinitionGraph && syntax.toLowerCase() === "javascript" &&
    portableDefinition == null && (value == null || (typeof value === "string" && value.trim().length === 0));
  const canEditWorkflowInputArguments = wrapped != null && !secretOnly && !valueMasked && editingMode === "text" &&
    syntax.toLowerCase() === "javascript" && (workflowInputs.length > 0 || hasWorkflowInputBinding) &&
    (value == null || typeof value !== "object" || portableDefinition != null);
  const canBindActivityInputDirectly = isActivityDefinitionGraph && wrapped != null && !secretOnly && !valueMasked &&
    (workflowInputs.length > 0 || activityInputReferenceKey != null) &&
    (syntax.toLowerCase() === "workflowrequest" || isEmptyActivityJavaScriptValue || (syntax.toLowerCase() === "literal" &&
      (value == null || typeof value !== "object" || portableDefinition != null)));
  const inputBindingMode = canEditWorkflowInputArguments && canBindActivityInputDirectly ? "both"
    : canEditWorkflowInputArguments ? "arguments"
      : canBindActivityInputDirectly ? "direct" : null;
  const canRevealInputBindings = canEditWorkflowInputArguments || canBindActivityInputDirectly;
  const workflowInputBindingCount = readWorkflowInputExpressionArguments(value, syntax).length;
  const activityInputBindingCount = canEditWorkflowInputArguments ? workflowInputBindingCount : activityInputReferenceKey ? 1 : 0;
  const inputBindingsOpenForCurrentValue = inputBindingsOpen && canRevealInputBindings;
  useLayoutEffect(() => {
    if (!canRevealInputBindings && inputBindingsOpen) setInputBindingsOpen(false);
  }, [canRevealInputBindings, inputBindingsOpen]);
  // A single session must never be mounted into two editor engines at once. While the dialog owns the
  // text document, the field only shows the text; closing remounts the editor from the same URI-scoped session.
  const renderedValueEditor = expanded && editingMode === "text"
    ? <code className="wf-expression-source">{expressionSource}</code>
    : valueEditor;
  const editorPresentsField = !(forceExpressionEditor && syntax === "Literal") && !dictionaryType && !collectionType && !(expanded && editingMode === "text") && (
    takesJson || (contributedExpressionEditor ? Boolean(inlineExpressionEditor?.presentsField)
      : !secretOnly && (valueMasked ? editingMode === "literal" && editor?.id === maskedPropertyEditorId
        : editingMode === "text" && inlineExpressionContext ? true
        : editingMode === "literal" && (!editor || editor.presentsField)))
  );
  // A single value holds the picker at its end. A list, a dictionary and an editor with a layout of its own get a line above
  // them for it, so that it stands at the same place for every kind of value.
  const holdsPicker = !isCollectionEditor && !moduleOwnedStructured &&
    (editorPresentsField || editingMode === "text" || editingMode === "structured" ||
      !(editingMode === "reference" && contributedExpressionEditor) && isSingleLineInput(input, editor?.id));
  // In a property group Literal gives the value back to the editor of the group, so there it stays in the list.
  const listsOneJsonSyntax = takesJson && !forceExpressionEditor;
  const syntaxPicker = wrapped ? <SyntaxPicker
    label={`${input.displayName || input.name} expression syntax`}
    value={syntax}
    descriptors={listsOneJsonSyntax ? withOneJsonSyntax(syntaxDescriptors, syntax) : syntaxDescriptors}
    getUnavailableReason={getUnavailableReason}
    disabled={readOnly}
    variant="inline"
    onChange={setSyntax}
  /> : null;
  const collectionSummary = dictionaryType ? countLabel(dictionaryEntries(value).length, "entry", "entries")
    : collectionType ? countLabel(toLiteralCollection(value).length, "item", "items")
    : isCollectionEditor ? "List" : null;
  const canRevealConversion = !!wrapped && !secretOnly;
  const inputBindingKind = isActivityDefinitionGraph ? "activity input" : "workflow input";
  const menuItems: OverflowMenuItem[] = [];
  if (offersChooseData) menuItems.push({
    id: "data",
    label: "Choose data…",
    description: "Use data from earlier in the workflow",
    onSelect: () => setChooser({ nodeId: activity.nodeId, from: "menu" })
  });
  if (canRevealInputBindings) menuItems.push({
    id: "bindings",
    label: `${inputBindingsOpenForCurrentValue ? "Hide" : "Show"} ${inputBindingKind} bindings`,
    onSelect: () => setInputBindingsOpen(open => !open)
  });
  if (canRevealConversion) menuItems.push({
    id: "conversion",
    label: conversionOpen ? "Hide conversion" : "Show conversion",
    description: `${conversionModeDisplayName} · ${conversionCaption}`,
    onSelect: () => setConversionOpen(open => !open)
  });
  // An input that the activity itself declares sensitive is never recorded, so it has nothing to choose. The mark is part
  // of an authored value: marking an unset input would store its default as if the author had typed it.
  if (wrapped && hasAuthoredInput(activity, input) && !isMaskedInput(input))
    menuItems.push(sensitivityMenuItem(wrapped, readOnly, next => onChange(writeInputValue(activity, input, next), input)));
  const fieldEditor = editorPresentsField
    ? <StudioFieldAdornmentProvider labelHidden trailing={holdsPicker ? syntaxPicker : null}>{renderedValueEditor}</StudioFieldAdornmentProvider>
    : renderedValueEditor;

  return (
    <div ref={rowRef} className="wf-property-row" role="group" aria-label={`${input.displayName || input.name} property`}>
      <div className="wf-property-row-header">
        {/* An editor that presents the field keeps its own label for screen readers, so the caption takes only the click. */}
        <span className="wf-property-row-caption" aria-hidden={editorPresentsField || undefined}
          onClick={() => rowRef.current?.querySelector<HTMLLabelElement>("label[data-hidden='true'], [data-hidden='true'] > label")?.control?.focus()}>{input.displayName || input.name}</span>
        <SensitiveBadge argument={wrapped} />
        {!canRevealConversion ? <span className="wf-property-row-type">{formatInputTypeName(input)}</span> : null}
        {canExpandEditor && !dictionaryType ? <StudioButton
          type="button"
          className="wf-expression-expand-button"
          aria-label={`Open expanded ${input.displayName || input.name} editor`}
          title="Open expanded editor"
          onClick={() => setExpandRequested(true)}
        ><Maximize2 size={13} /></StudioButton> : null}
        <FieldMenu label={input.displayName || input.name} items={menuItems} anchorRef={chooserAnchorRef} />
        {offersChooseData && chooserOpen ? <DataChooser
          target={{ nodeId: activity.nodeId, inputKey: getInputPropertyName(input) }}
          inputLabel={input.displayName || input.name}
          anchorRef={chooserAnchorRef}
          onClose={closeChooser}
          onSelect={chooseData}
        /> : null}
      </div>
      {input.description ? <p>{input.description}</p> : null}
      {syntaxPicker && holdsPicker ? (
        <div className={`wf-expression-field${editorPresentsField ? "" : " wf-expression-field--boxed"}`}>
          <div className="wf-expression-editor">
            {fieldEditor}
            {renderExpressionDiagnostics(inlineDiagnostics)}
          </div>
          {editorPresentsField ? null : syntaxPicker}
        </div>
      ) : (
        <>
          {syntaxPicker ? <div className="wf-expression-field wf-expression-field--boxed">
            <span className="wf-expression-editor wf-expression-kind">{collectionSummary}</span>
            {syntaxPicker}
          </div> : null}
          {fieldEditor}
          {renderExpressionDiagnostics(inlineDiagnostics)}
        </>
      )}
      {canRevealInputBindings && activityInputBindingCount > 0 && !inputBindingsOpenForCurrentValue ? (
        <DisclosureChip onOpen={() => setInputBindingsOpen(true)}>
          {activityInputBindingCount} {inputBindingKind} {activityInputBindingCount === 1 ? "binding" : "bindings"}
        </DisclosureChip>
      ) : null}
      {inputBindingMode ? (
        <WorkflowInputArgumentBindings
          inputs={workflowInputs}
          inputBindingTarget={isActivityDefinitionGraph ? "referenceKey" : "name"}
          bindingMode={inputBindingMode}
          value={value}
          syntax={syntax}
          activityInput={input}
          wrapped={wrapped!}
          disabled={readOnly}
          expanded={inputBindingsOpenForCurrentValue}
          onChange={next => onChange(writeInputValue(activity, input, next), input)}
          onDirectInputSelect={canBindActivityInputDirectly ? selected => chooseData({
            expressionType: "WorkflowRequest",
            value: { memberKey: selected.referenceKey, path: null }
          }) : undefined}
          onExpandedChange={setInputBindingsOpen}
          onEscape={() => fieldMenuTrigger(rowRef.current)?.focus()}
        />
      ) : null}
      {wrapped && !secretOnly && (conversionOpen || conversionAuthored) ? (
        <div className="wf-conversion-region">
          {conversionOpen ? (
            <div
              onKeyDown={event => {
                // The nested mode picker preventDefaults its own Escape (closing its listbox) — only
                // an unhandled Escape collapses the reveal.
                if (event.key !== "Escape" || event.defaultPrevented) return;
                event.preventDefault();
                event.stopPropagation();
                closeConversion();
              }}
            >
              <p className="wf-conversion-expected-type">Expected type: {formatInputTypeName(input)}</p>
              <ConversionControl
                inputLabel={input.displayName || input.name}
                targetType={formatInputTypeName(input)}
                wrapped={wrapped}
                profiles={conversionProfiles}
                canSerializeJsonString={canSerializeJsonString}
                disabled={readOnly}
                onChange={next => onChange(writeInputValue(activity, input, next), input)}
              />
            </div>
          ) : (
            <DisclosureChip
              ariaLabel={`Edit ${input.displayName || input.name} conversion: ${conversionModeDisplayName} (${conversionCaption})`}
              onOpen={() => setConversionOpen(true)}
            >
              {conversionModeDisplayName} · {conversionCaption}
            </DisclosureChip>
          )}
        </div>
      ) : null}
      {pendingTransition ? (
        <div
          className="wf-expression-transition-confirmation"
          role="alertdialog"
          aria-label="Confirm expression type change"
          aria-describedby={transitionDescriptionId}
          onKeyDown={event => {
            if (event.key !== "Escape") return;
            event.preventDefault();
            cancelTransition();
          }}
        >
          <p id={transitionDescriptionId}>
            {pendingTransition.discardedBindingCount > 0
              ? pendingTransition.replacesValue
                ? `Switching to ${pendingTransition.descriptor.displayName || pendingTransition.descriptor.type} will replace the current value and remove ${pendingTransition.discardedBindingCount} expression binding${pendingTransition.discardedBindingCount === 1 ? "" : "s"}.`
                : `Switching to ${pendingTransition.descriptor.displayName || pendingTransition.descriptor.type} will keep the source text as a Literal value and remove ${pendingTransition.discardedBindingCount} expression binding${pendingTransition.discardedBindingCount === 1 ? "" : "s"}.`
              : `Switching to ${pendingTransition.descriptor.displayName || pendingTransition.descriptor.type} will replace the current value.`}
          </p>
          <div>
            <StudioButton
              type="button"
              onClick={() => applyTransition(pendingTransition.descriptor, pendingTransition.nextValue)}
            >
              {pendingTransition.discardedBindingCount > 0
                ? pendingTransition.replacesValue
                  ? `Replace value and remove ${pendingTransition.discardedBindingCount} binding${pendingTransition.discardedBindingCount === 1 ? "" : "s"}`
                  : `Remove ${pendingTransition.discardedBindingCount} binding${pendingTransition.discardedBindingCount === 1 ? "" : "s"}`
                : "Replace value"}
            </StudioButton>
            <StudioButton
              ref={cancelTransitionRef}
              type="button"
              onClick={cancelTransition}
            >
              Cancel
            </StudioButton>
          </div>
        </div>
      ) : null}
      {provider && dynamicOptions.status === "loading" ? (
        <p className="wf-property-options-status" role="status">Loading options...</p>
      ) : null}
      {provider && dynamicOptions.status === "error" ? (
        <div className="wf-property-options-error" role="alert">
          <span>Options are unavailable.</span>
          <StudioButton type="button" onClick={dynamicOptions.retry}>Retry</StudioButton>
        </div>
      ) : null}
      {provider && !takesUnlistedValues && dynamicOptions.status === "ready" && dynamicOptions.options.length === 0 ? (
        <p className="wf-property-options-status" role="status">No options available.</p>
      ) : null}
      {/* User interaction opens this after rowRef mounts. The overlay is position:fixed and must
          escape inspector overflow, so every expanded property-editor dialog portals to the owner
          document body for every Studio embedder, not only Decisions Inputs. Embedders stamp
          --wf-* / host tokens on .wf-tokens, .wf-editor, or .wf-page; copy those custom
          properties onto this wrapper so the dialog keeps the embedder palette instead of
          document fallbacks. */}
      {expanded ? createPortal(
        <div className="wf-tokens" ref={portalThemeRef}>
          <ExpandedPropertyEditor
            input={input}
            takesJson={takesJson}
            value={editorValue}
            ownerValue={value}
            syntax={syntax}
            editingMode={editingMode}
            descriptors={listsOneJsonSyntax ? withOneJsonSyntax(expressionDescriptors, syntax) : expressionDescriptors}
            getUnavailableReason={getUnavailableReason}
            activity={activity}
            propertyEditors={editors}
            expressionEditors={expressionEditors}
            validationScopeKey={disclosureSignalKey}
            onValidationChange={reportEditorValidation}
            onDisclosureFallbackChange={reportEditorFallback}
            expressionContext={makeExpressionContext(syntax, "expanded")}
            disabled={readOnly}
            wrapped={wrapped}
            conversionProfiles={conversionProfiles}
            onChange={setRaw}
            onJsonChange={next => onChange(next, input)}
            onConversionChange={next => onChange(writeInputValue(activity, input, next), input)}
            onSyntaxChange={setSyntax}
            onClose={closeExpanded}
          />
        </div>,
        (rowRef.current?.ownerDocument ?? document).body
      ) : null}
    </div>
  );
}

const MemoizedPropertyRow = memo(PropertyRow, arePropertyRowPropsEqual);

/**
 * Reuse a row across a sibling input edit unless the row reads the activity: through a property editor or an
 * expression editor contribution that opted into activity context (`readsActivityContext`).
 */
function arePropertyRowPropsEqual(previous: PropertyRowProps, next: PropertyRowProps) {
  if (
    previous.readOnly !== next.readOnly ||
    previous.isActivityDefinitionGraph !== next.isActivityDefinitionGraph ||
    previous.activityDescriptor !== next.activityDescriptor ||
    previous.endpointContext !== next.endpointContext ||
    previous.draftId !== next.draftId ||
    previous.focusInputKey !== next.focusInputKey ||
    previous.focusInputRequest !== next.focusInputRequest ||
    previous.expressionTooling !== next.expressionTooling ||
    previous.expressionEditorSessionScope !== next.expressionEditorSessionScope ||
    previous.toolingAuthorizationAvailable !== next.toolingAuthorizationAvailable ||
    previous.toolingAuthorizationEpoch !== next.toolingAuthorizationEpoch ||
    previous.toolingAuthorizationConfirmationRequired !== next.toolingAuthorizationConfirmationRequired ||
    previous.onToolingAuthorizationConfirmed !== next.onToolingAuthorizationConfirmed ||
    previous.input !== next.input ||
    previous.editors !== next.editors ||
    previous.expressionEditors !== next.expressionEditors ||
    previous.expressionDescriptors !== next.expressionDescriptors ||
    previous.conversionProfiles !== next.conversionProfiles ||
    previous.toolingActive !== next.toolingActive ||
    previous.onToolingFocus !== next.onToolingFocus ||
    previous.disclosureSignalKey !== next.disclosureSignalKey ||
    previous.onDisclosureErrorChange !== next.onDisclosureErrorChange ||
    previous.onDisclosureFailureChange !== next.onDisclosureFailureChange ||
    previous.onDisclosureFallbackChange !== next.onDisclosureFallbackChange ||
    previous.forceExpressionEditor !== next.forceExpressionEditor ||
    previous.onChange !== next.onChange
  ) return false;

  // Input bindings, dynamic options and the active code editor observe workflow state; inactive previews do not.
  if (previous.workflowState !== next.workflowState && (
    previous.workflowState.inputs !== next.workflowState.inputs ||
    previous.toolingActive || readOptionsProvider(previous.input)
  )) {
    return false;
  }

  if (previous.activity === next.activity) return true;
  const propertyName = getInputPropertyName(previous.input);
  if (!Object.is(previous.activity[propertyName], next.activity[propertyName])) return false;
  if (!hasSameActivityMetadata(previous.activity, next.activity, previous.activityDescriptor.inputs)) return false;
  // Property editor contributions that opted into activity context read sibling inputs, such as FormId with FormVersion.
  if (resolvesActivityContextEditor(previous) || resolvesActivityContextEditor(next)) return false;
  // Evaluate Decision Inputs (and similar) read sibling activity values such as the Decision pin.
  return !expressionEditorReadsActivity(previous) && !expressionEditorReadsActivity(next);
}

function hasSameActivityMetadata(
  previous: ActivityNode,
  next: ActivityNode,
  inputs: StudioActivityInputDescriptor[]
) {
  const inputPropertyNames = new Set(inputs.map(getInputPropertyName));
  const propertyNames = new Set([...Object.keys(previous), ...Object.keys(next)]);
  for (const propertyName of propertyNames) {
    if (inputPropertyNames.has(propertyName)) continue;
    if (!Object.is(previous[propertyName], next[propertyName])) return false;
  }
  return true;
}

function expressionEditorReadsActivity(props: PropertyRowProps) {
  const syntax = props.input.isWrapped === false
    ? undefined
    : readWrappedInput(props.activity, props.input).expression.type;
  if (!syntax) return false;
  return props.expressionEditors.some(editor => editor.readsActivityContext === true && editor.supports({
    syntax,
    surface: "inline",
    descriptor: props.input,
    activity: props.activity,
    expressionDescriptors: props.expressionDescriptors
  }));
}

const workflowThemeScopeSelector = ".wf-tokens, .wf-editor, .wf-page";
const workflowThemeRootAttributes = [
  "class",
  "style",
  "data-theme",
  "data-theme-mode",
  "data-theme-appearance",
  "data-color-scheme"
] as const;

function isCopiedThemeCustomProperty(name: string) {
  return name.startsWith("--wf-") || name.startsWith("--studio-") || name.startsWith("--xy-");
}

function copyThemeCustomProperties(source: Element | null, target: HTMLElement | null) {
  if (!source || !target || source === target) return;
  const next = new Map<string, string>();
  const styles = getComputedStyle(source);
  for (let index = 0; index < styles.length; index++) {
    const name = styles.item(index);
    if (!isCopiedThemeCustomProperty(name)) continue;
    const value = styles.getPropertyValue(name);
    if (value !== "") next.set(name, value);
  }
  if (next.size === 0 && source instanceof HTMLElement) {
    const inline = source.style;
    for (let index = 0; index < inline.length; index++) {
      const name = inline.item(index);
      if (!isCopiedThemeCustomProperty(name)) continue;
      const value = inline.getPropertyValue(name);
      if (value !== "") next.set(name, value);
    }
  }
  for (let index = target.style.length - 1; index >= 0; index--) {
    const name = target.style.item(index);
    if (isCopiedThemeCustomProperty(name) && !next.has(name)) target.style.removeProperty(name);
  }
  for (const [name, value] of next) {
    if (target.style.getPropertyValue(name) !== value) target.style.setProperty(name, value);
  }
}


function ExpandedPropertyEditor({
  input,
  takesJson,
  value,
  ownerValue,
  syntax,
  editingMode,
  descriptors,
  getUnavailableReason,
  activity,
  propertyEditors,
  expressionEditors,
  validationScopeKey,
  onValidationChange,
  onDisclosureFallbackChange,
  expressionContext,
  disabled,
  wrapped,
  conversionProfiles,
  onChange,
  onJsonChange,
  onConversionChange,
  onSyntaxChange,
  onClose
}: {
  input: StudioActivityInputDescriptor;
  takesJson: boolean;
  value: unknown;
  ownerValue: unknown;
  syntax: string;
  editingMode: StudioExpressionEditingMode | undefined;
  descriptors: StudioExpressionDescriptor[];
  getUnavailableReason(descriptor: StudioExpressionDescriptor): string | null;
  activity: ActivityNode;
  propertyEditors: StudioActivityPropertyEditorContribution[];
  expressionEditors: StudioExpressionEditorContribution[];
  validationScopeKey: string;
  onValidationChange(instanceKey: string, hasError: boolean): void;
  onDisclosureFallbackChange(instanceKey: string, shouldForceOpen: boolean): void;
  expressionContext: StudioExpressionEditorContext;
  disabled: boolean;
  wrapped: WrappedActivityInputValue | null;
  conversionProfiles: ConversionProfileReference[];
  onChange(value: unknown, edit?: StudioExpressionEditorEdit): void;
  onJsonChange(next: ActivityNode): void;
  onConversionChange(next: WrappedActivityInputValue): void;
  onSyntaxChange(value: string): void;
  onClose(): void;
}) {
  const titleId = useId();
  const dialogRef = useRef<HTMLElement>(null);
  const fallbackEditorRef = useRef<HTMLTextAreaElement>(null);
  const [dataPanel, setDataPanel] = useState<HTMLElement | null>(null);
  const displayName = input.displayName || input.name;
  const expressionEditor = resolveExpressionEditor(expressionEditors, expressionContext);
  const ExpressionEditorComponent = expressionEditor?.surfaces.expanded;
  const diagnosticProvider = resolveExpressionDiagnosticProvider(expressionEditors, expressionContext);
  const diagnostics = diagnosticProvider ? getExpressionEditorDiagnostics(diagnosticProvider, expressionContext, value) : [];
  const useTextFallback = editingMode === "text";
  const dictionaryType = (editingMode === "literal" || syntax === "Object") && !isRepeaterOptOut(input)
    && !conflictsWithStructuredEditor("dictionary", value)
    && !replacesGenericDictionaryEditor(expressionEditor, syntax)
    ? describeDictionaryForInput(input)
    : null;
  const fallbackHint = useTextFallback && !ExpressionEditorComponent
    ? getExpressionEditorFallbackHint(expressionEditors, expressionContext)
    : null;

  useLayoutEffect(() => {
    const dialog = dialogRef.current;
    if (!dialog || dialog.querySelector("[data-dialog-initial-focus]")) return;
    const body = dialog.querySelector(".wf-property-editor-body");
    const preferred = body?.querySelector<HTMLElement>(
      "input:not([type='hidden']):not(:disabled), textarea:not(:disabled), select:not(:disabled), [contenteditable='true']"
    );
    preferred?.setAttribute("data-dialog-initial-focus", "");
  }, []);

  useEffect(() => {
    if (!ExpressionEditorComponent) fallbackEditorRef.current?.focus();
  }, [ExpressionEditorComponent, syntax]);

  useDialogFocus(dialogRef, onClose);

  return (
    <div className="wf-property-editor-backdrop">
      <section
        ref={dialogRef}
        className="wf-property-editor-dialog"
        role="dialog"
        aria-modal="true"
        aria-labelledby={titleId}
        tabIndex={-1}
      >
        <header>
          <div>
            <h3 id={titleId}>{displayName}</h3>
            <p>{[input.description, formatInputTypeName(input)].filter(Boolean).join(" · ")}</p>
          </div>
          <SyntaxPicker
            label={`${displayName} expression syntax`}
            value={syntax}
            descriptors={descriptors}
            getUnavailableReason={getUnavailableReason}
            disabled={disabled}
            onChange={onSyntaxChange}
          />
          <StudioButton type="button" variant="ghost" className="wf-property-editor-close" aria-label={`Close ${displayName} editor`} onClick={onClose}>
            <X size={16} aria-hidden="true" />
          </StudioButton>
        </header>
        <div className="wf-property-editor-body">
          <div className="wf-property-editor-main">
            {takesJson ? (
              <StudioFieldAdornmentProvider labelHidden>
                <JsonInputEditor activity={activity} input={input} disabled={disabled} initialFocus expanded onChange={onJsonChange} />
              </StudioFieldAdornmentProvider>
            ) : dictionaryType ? (
              <DictionaryValueEditor
                input={input}
                valueTypeName={dictionaryType.valueTypeName}
                value={value}
                editors={propertyEditors}
                context={{ activity, expressionDescriptors: descriptors, readOnly: disabled }}
                disabled={disabled}
                validationScopeKey={validationScopeKey}
                onValidationChange={onValidationChange}
                onDisclosureFallbackChange={onDisclosureFallbackChange}
                variant="expanded"
                onChange={onChange}
              />
            ) : ExpressionEditorComponent ? (
              <ExpressionEditorWithDataInsertion editor={ExpressionEditorComponent} contribution={expressionEditor} ownerValue={ownerValue}
                dataPanel={dataPanel}
                descriptor={input}
                syntax={syntax}
                value={value}
                disabled={disabled}
                initialFocus
                context={expressionContext}
                onChange={onChange}
                onValidationChange={hasError => onValidationChange("expression-expanded", hasError)}
              />
            ) : useTextFallback || editingMode === "literal" ? (
              <>
                {fallbackHint ? (
                  <p className="wf-expression-editor-hint">
                    {fallbackHint}
                  </p>
                ) : null}
                <textarea
                  aria-label={`${displayName} expanded value`}
                  value={value == null ? "" : String(value)}
                  disabled={disabled}
                  spellCheck={false}
                  ref={fallbackEditorRef}
                  data-dialog-initial-focus=""
                  onChange={event => onChange(event.target.value)}
                />
              </>
            ) : (
              <UnavailableExpressionEditor syntax={syntax} />
            )}
            {renderExpressionDiagnostics(diagnostics)}
            {/* A dictionary typed here is saved as it is. The field menu still offers its conversion. */}
            {wrapped && (!dictionaryType || !isDefaultConversion(wrapped.conversion)) ? (
              <ConversionControl
                inputLabel={displayName}
                targetType={formatInputTypeName(input)}
                wrapped={wrapped}
                profiles={conversionProfiles}
                disabled={disabled}
                onChange={onConversionChange}
              />
            ) : null}
          </div>
          <div ref={setDataPanel} className="wf-property-editor-data" />
        </div>
        <footer>
          <span>{disabled ? "Read-only" : "Changes update the draft immediately."}</span>
          <StudioButton type="button" variant="primary" onClick={onClose}>Done</StudioButton>
        </footer>
      </section>
    </div>
  );
}

/** Literal and Object open the same JSON field, so only the one in use is listed. */
function withOneJsonSyntax(descriptors: StudioExpressionDescriptor[], syntax: string) {
  return descriptors.filter(({ type }) => type === syntax || (type !== "Literal" && type !== "Object"));
}

function countLabel(count: number, singular: string, plural: string) {
  return count === 0 ? `No ${plural}` : `${count} ${count === 1 ? singular : plural}`;
}

function renderEditor(
  editor: StudioActivityPropertyEditorContribution | undefined,
  input: StudioActivityInputDescriptor,
  value: unknown,
  disabled: boolean,
  context: StudioActivityPropertyEditorContext,
  onChange: (value: unknown) => void,
  validationScopeKey: string,
  onValidationChange: (instanceKey: string, hasError: boolean) => void,
  onDisclosureFallbackChange: (instanceKey: string, shouldForceOpen: boolean) => void
) {
  return editor ? (
    <ReportedPropertyEditor
      key={`${validationScopeKey}\u001fscalar\u001f${editor.id}`}
      editor={editor}
      descriptor={input}
      value={value}
      disabled={disabled}
      context={context}
      onChange={onChange}
      validationInstanceKey="scalar"
      onValidationChange={onValidationChange}
      onDisclosureFallbackChange={onDisclosureFallbackChange}
    />
  ) : (
    <StudioField label={input.displayName || input.name}><input type="text" value={value == null ? "" : String(value)} disabled={disabled} onChange={event => onChange(event.target.value)} /></StudioField>
  );
}

function GenericTextExpressionEditor({ descriptor, syntax, value, disabled, initialFocus, onChange }: StudioExpressionEditorProps) {
  const inputRef = useRef<HTMLTextAreaElement>(null);

  useEffect(() => {
    if (initialFocus) inputRef.current?.focus();
  }, [initialFocus, syntax]);

  return (
    <StudioField label={`${descriptor.displayName || descriptor.name} expression`}><textarea
      className="studio-growing-text"
      rows={1}
      aria-label={`${descriptor.displayName || descriptor.name} expression`}
      value={value == null ? "" : String(value)}
      disabled={disabled}
      ref={inputRef}
      spellCheck={false}
      autoCapitalize="off"
      autoCorrect="off"
      onChange={event => onChange(event.target.value)}
    /></StudioField>
  );
}

function UnavailableExpressionEditor({ syntax }: { syntax: string }) {
  return (
    <p className="wf-expression-editor-hint" role="status">
      No editor is available for {syntax}. The current value is preserved and read-only.
    </p>
  );
}

// Conversion modes reuse the SyntaxPicker listbox; only `type`/`displayName` are read by the picker.
const conversionModePickerDescriptors: StudioExpressionDescriptor[] = conversionModeDescriptors.map(descriptor => ({
  type: descriptor.mode,
  displayName: descriptor.displayName,
  description: descriptor.description,
  editingMode: "literal"
}));

// One request per shell; failures fall back to the built-in profiles (suggestions only — the Profile
// mode keeps free-form id/version entry, so an unreachable listing never blocks authoring).
const conversionProfilesCache = new Map<string, Promise<ConversionProfileReference[]>>();

export function useConversionProfiles(context: StudioEndpointContext): ConversionProfileReference[] {
  const [profiles, setProfiles] = useState<ConversionProfileReference[]>(builtInConversionProfiles);

  useEffect(() => {
    let cancelled = false;
    const key = context.baseUrl ?? "";
    let request = conversionProfilesCache.get(key);
    if (!request) {
      request = listConversionProfiles(context).catch(() => {
        conversionProfilesCache.delete(key);
        return builtInConversionProfiles;
      });
      conversionProfilesCache.set(key, request);
    }
    request.then(result => {
      if (!cancelled) setProfiles(result);
    });
    return () => {
      cancelled = true;
    };
  }, [context]);

  return profiles;
}

/**
 * The binding-edge conversion controls (#449, foundation #782): a mode picker defaulting to Auto, a
 * profile id/version pair for the Profile mode, and the inferred source-representation → destination
 * caption. The authored request lives on the wrapped input value and rides the wire as
 * `ArgumentState.conversion`; the published pinned plan is inspected in the Executable Inspector.
 */
export function ConversionControl({
  inputLabel,
  targetType,
  wrapped,
  profiles,
  canSerializeJsonString = false,
  disabled,
  onChange
}: {
  inputLabel: string;
  targetType: string;
  wrapped: WrappedActivityInputValue;
  profiles: ConversionProfileReference[];
  canSerializeJsonString?: boolean;
  disabled: boolean;
  onChange(next: WrappedActivityInputValue): void;
}) {
  const datalistId = useId();
  const mode = readConversionMode(wrapped.conversion);
  const profile = readConversionProfile(wrapped.conversion);
  const suggestedProfiles = profiles.filter(candidate => candidate.id !== "elsa.json-string" ||
    canSerializeJsonString || (mode === "profile" && profile?.id === candidate.id));

  const setMode = (nextMode: string) => {
    onChange(withConversion(wrapped, withConversionMode(wrapped.conversion, nextMode as ConversionMode)));
  };

  const setProfile = (next: ConversionProfileReference) => {
    onChange(withConversion(wrapped, withConversionProfile(wrapped.conversion, next)));
  };

  const setProfileId = (id: string) => {
    // Selecting a known profile id fills the version when the author hasn't typed one yet.
    const known = profiles.find(candidate => candidate.id === id);
    setProfile({ id, version: profile?.version || (known?.version ?? "") });
  };

  return (
    <div className="wf-conversion-control">
      <div className="wf-conversion-row">
        <span className="wf-conversion-label">Conversion</span>
        <SyntaxPicker
          label={`${inputLabel} conversion mode`}
          value={mode}
          descriptors={conversionModePickerDescriptors.filter(descriptor =>
            descriptor.type !== "jsonString" || canSerializeJsonString || mode === "jsonString")}
          disabled={disabled}
          onChange={setMode}
        />
        <span
          className="wf-conversion-caption"
          title="Inferred while authoring; the published executable's pinned plan is authoritative."
        >
          {describeInferredSource(wrapped.expression.type, wrapped.expression.value, mode)} → {targetType}
        </span>
      </div>
      {mode === "profile" ? (
        <div className="wf-conversion-profile">
          <StudioField label={`${inputLabel} conversion profile id`}><input
            type="text"
            aria-label={`${inputLabel} conversion profile id`}
            placeholder="Profile id"
            list={datalistId}
            value={profile?.id ?? ""}
            disabled={disabled}
            spellCheck={false}
            autoCapitalize="off"
            autoCorrect="off"
            onChange={event => setProfileId(event.target.value)}
          /></StudioField>
          <StudioField label={`${inputLabel} conversion profile version`}><input
            type="text"
            aria-label={`${inputLabel} conversion profile version`}
            placeholder="Version"
            value={profile?.version ?? ""}
            disabled={disabled}
            spellCheck={false}
            onChange={event => setProfile({ id: profile?.id ?? "", version: event.target.value })}
          /></StudioField>
          <datalist id={datalistId}>
            {suggestedProfiles.map(candidate => (
              <option key={`${candidate.id}@${candidate.version}`} value={candidate.id}>
                {`${candidate.id}@${candidate.version}`}
              </option>
            ))}
          </datalist>
        </div>
      ) : null}
    </div>
  );
}

/** What the button inside a field says: "fx" offers an expression, anything else names what the field holds now. */
function syntaxMark(syntax: string, descriptor: StudioExpressionDescriptor | undefined) {
  return syntax === "Literal" ? "fx" : descriptor?.shortName || descriptor?.displayName || syntax;
}

export function SyntaxPicker({
  label,
  value,
  descriptors,
  getUnavailableReason = () => null,
  disabled,
  variant = "block",
  onChange
}: {
  label: string;
  value: string;
  descriptors: StudioExpressionDescriptor[];
  getUnavailableReason?(descriptor: StudioExpressionDescriptor): string | null;
  disabled: boolean;
  variant?: "block" | "inline";
  onChange(value: string): void;
}) {
  const [open, setOpen] = useState(false);
  const [activeIndex, setActiveIndex] = useState(-1);
  const listboxId = useId();
  const triggerRef = useRef<HTMLButtonElement>(null);
  const optionRefs = useRef<Array<HTMLButtonElement | null>>([]);
  const selected = descriptors.find(descriptor => descriptor.type === value);
  const selectedName = selected?.displayName || selected?.type || value;
  const inline = variant === "inline";
  const selectedIndex = Math.max(0, descriptors.findIndex(descriptor => descriptor.type === value));
  const unavailableReasons = descriptors.map(getUnavailableReason);
  const availableIndices = descriptors.flatMap((_, index) => unavailableReasons[index] ? [] : [index]);

  const className = [
    "wf-syntax-picker-trigger",
    inline ? variant : "",
    inline && value === "Literal" ? "literal" : "",
    open ? "open" : ""
  ].filter(Boolean).join(" ");

  // The code editor keeps its text clear of an inline picker, which lies on top of it.
  useEffect(() => {
    const picker = triggerRef.current?.parentElement;
    const field = picker?.closest<HTMLElement>(".wf-expression-field");
    if (!inline || !field || typeof ResizeObserver === "undefined") return;
    const observer = new ResizeObserver(() => field.style.setProperty("--wf-expression-picker-width", `${picker!.offsetWidth}px`));
    observer.observe(picker!);
    return () => observer.disconnect();
  }, [inline]);

  useEffect(() => {
    if (!open) return;
    const frame = requestAnimationFrame(() => {
      if (activeIndex >= 0) optionRefs.current[activeIndex]?.focus();
    });
    return () => cancelAnimationFrame(frame);
  }, [activeIndex, open]);

  const openPicker = (index = selectedIndex) => {
    if (disabled) return;
    setActiveIndex(unavailableReasons[index] ? availableIndices[0] ?? -1 : index);
    setOpen(true);
  };

  const closePicker = (restoreFocus: boolean) => {
    setOpen(false);
    if (restoreFocus) triggerRef.current?.focus();
  };

  const focusOption = (index: number, direction: 1 | -1) => {
    if (availableIndices.length === 0) return;
    let nextIndex = (index + descriptors.length) % descriptors.length;
    while (unavailableReasons[nextIndex]) {
      nextIndex = (nextIndex + direction + descriptors.length) % descriptors.length;
    }
    setActiveIndex(nextIndex);
    optionRefs.current[nextIndex]?.focus();
  };

  const selectOption = (index: number) => {
    const descriptor = descriptors[index];
    if (disabled || !descriptor || unavailableReasons[index]) return;
    onChange(descriptor.type);
    closePicker(true);
  };

  const handleTriggerKeyDown = (event: ReactKeyboardEvent<HTMLButtonElement>) => {
    if (open && event.key === "Escape") {
      event.preventDefault();
      closePicker(true);
      return;
    }
    if (open && event.key === "Tab") {
      setOpen(false);
      return;
    }
    if (event.key === "ArrowDown" || event.key === "ArrowUp" || event.key === "Home" || event.key === "End") {
      event.preventDefault();
      const index = event.key === "Home"
        ? availableIndices[0] ?? -1
        : event.key === "End"
          ? availableIndices.at(-1) ?? -1
          : selectedIndex;
      openPicker(index);
    }
  };

  const handleListboxKeyDown = (event: ReactKeyboardEvent<HTMLDivElement>) => {
    const focusedIndex = Math.max(0, optionRefs.current.findIndex(option => option === event.target));
    if (event.key === "ArrowDown") {
      event.preventDefault();
      focusOption(focusedIndex + 1, 1);
    } else if (event.key === "ArrowUp") {
      event.preventDefault();
      focusOption(focusedIndex - 1, -1);
    } else if (event.key === "Home") {
      event.preventDefault();
      if (availableIndices[0] != null) focusOption(availableIndices[0], 1);
    } else if (event.key === "End") {
      event.preventDefault();
      if (availableIndices.at(-1) != null) focusOption(availableIndices.at(-1)!, -1);
    } else if (event.key === "Enter" || event.key === " ") {
      event.preventDefault();
      selectOption(focusedIndex);
    } else if (event.key === "Escape") {
      event.preventDefault();
      closePicker(true);
    } else if (event.key === "Tab") {
      setOpen(false);
    }
  };

  return (
    <div className={["wf-syntax-picker", inline ? variant : ""].filter(Boolean).join(" ")}>
      <StudioButton
        ref={triggerRef}
        type="button"
        className={className}
        aria-label={inline ? `${label}: ${selectedName}` : label}
        aria-haspopup="listbox"
        aria-expanded={open}
        aria-controls={listboxId}
        title={inline ? selectedName : undefined}
        disabled={disabled}
        onClick={() => open ? closePicker(false) : openPicker()}
        onKeyDown={handleTriggerKeyDown}
      >
        <span>{inline ? syntaxMark(value, selected) : selectedName}</span>
      </StudioButton>
      <AnchoredPopover
        anchorRef={triggerRef}
        open={open}
        className="wf-syntax-picker-menu"
        minWidth={inline ? 176 : 0}
        onDismiss={reason => closePicker(reason !== "anchor-hidden")}
      >
        <div id={listboxId} role="listbox" aria-label={label} onKeyDown={handleListboxKeyDown}>
          {descriptors.map((descriptor, index) => {
            const optionLabel = descriptor.displayName || descriptor.type;
            const selectedOption = descriptor.type === value;
            const unavailableReason = unavailableReasons[index];
            return (
              <StudioButton
                ref={element => { optionRefs.current[index] = element; }}
                type="button"
                role="option"
                aria-label={unavailableReason ? `${optionLabel} — ${unavailableReason}` : optionLabel}
                aria-selected={selectedOption}
                aria-disabled={unavailableReason ? true : undefined}
                disabled={disabled || !!unavailableReason}
                title={unavailableReason ?? undefined}
                tabIndex={-1}
                key={descriptor.type}
                className={selectedOption ? "selected" : ""}
                onFocus={() => setActiveIndex(index)}
                onClick={() => selectOption(index)}
              >
                <span>{optionLabel}</span>
                {unavailableReason ? <small>{unavailableReason}</small> : null}
              </StudioButton>
            );
          })}
        </div>
      </AnchoredPopover>
    </div>
  );
}

function replacesGenericDictionaryEditor(
  editor: StudioExpressionEditorContribution | null | undefined,
  syntax: string
) {
  return !!editor && editor.id !== objectExpressionEditorId && (syntax === "Object" || syntax === "Literal");
}

/** Literal values of the activity's other readable inputs, keyed as property editor contributions address them. */
function readLiteralInputValues(activity: ActivityNode, activityDescriptor: StudioActivityDescriptor) {
  return Object.fromEntries(activityDescriptor.inputs
    .filter(item => !isMaskedInput(item) && !acceptsOnlySecretReference(item) && !isVariableReferenceInput(item) && (item.isWrapped === false || ["Literal", "Object"].includes(readWrappedInput(activity, item).expression.type)))
    .map(item => [item.referenceKey || item.name, getLiteralEditorValue(activity, item)]));
}

// The row resolves with its live dynamic options and editor-disabled state, which the comparator cannot see.
// Any opted-in contribution that supports this input under either read-only state counts, so the row errs toward refreshing.
function resolvesActivityContextEditor(props: PropertyRowProps) {
  const contextual = props.editors.filter(editor => editor.readsActivityContext === true);
  if (contextual.length === 0) return false;
  const context = {
    activity: props.activity,
    activityId: props.activity.nodeId,
    expressionDescriptors: props.expressionDescriptors,
    inputValues: readLiteralInputValues(props.activity, props.activityDescriptor),
    setLiteralInputs: () => undefined
  };
  return contextual.some(editor => editor.supports(props.input, { ...context, readOnly: false }) || editor.supports(props.input, { ...context, readOnly: true }));
}

function resolveEditor(
  editors: StudioActivityPropertyEditorContribution[],
  input: StudioActivityInputDescriptor,
  context: StudioActivityPropertyEditorContext
) {
  return [...editors]
    .sort((left, right) => (left.order ?? 500) - (right.order ?? 500))
    .find(editor => editor.supports(input, context));
}

function samePropertyEditorGroup(
  left: StudioActivityPropertyEditorContribution["propertyGroup"],
  right: StudioActivityPropertyEditorContribution["propertyGroup"] | undefined
) {
  return !!left && !!right && left.id === right.id && left.label === right.label && left.description === right.description &&
    left.component === right.component && left.inputKeys?.length === right.inputKeys?.length &&
    (left.inputKeys ?? []).every((key, index) => key === right.inputKeys?.[index]);
}

function propertyEditorInputKey(input: StudioActivityInputDescriptor) {
  return input.referenceKey?.trim() || input.name;
}

function readPropertyEditorGroupInput(activity: ActivityNode, input: StudioActivityInputDescriptor): StudioActivityPropertyEditorGroupInput {
  const wrapped = input.isWrapped === false ? null : readWrappedInput(activity, input);
  const syntax = wrapped?.expression.type ?? "Literal";
  const expressionValue = syntax === "Literal" ? undefined : wrapped?.expression.value;
  return {
    descriptor: input,
    value: syntax === "Literal" ? getLiteralEditorValue(activity, input) : expressionValue,
    syntax,
    expressionValue,
    readOnly: input.isReadOnly === true
  };
}

function isPropertyEditorGroupInputAssigned(input: StudioActivityPropertyEditorGroupInput) {
  return input.syntax !== "Literal" || (typeof input.value === "string" && input.value.trim().length > 0);
}

function resolveExpressionEditor(
  editors: StudioExpressionEditorContribution[],
  context: StudioExpressionEditorContext
) {
  return [...editors]
    .sort((left, right) => (left.order ?? 500) - (right.order ?? 500))
    .find(editor => !!editor.surfaces[context.surface] && editor.supports(context));
}

function resolveAdmittedExpressionEditor(
  editors: StudioExpressionEditorContribution[],
  context: StudioExpressionEditorContext
) {
  return [...editors]
    .sort((left, right) => (left.order ?? 500) - (right.order ?? 500))
    .find(editor => !!editor.surfaces.inline && !!editor.createDefaultValue && editor.supports(context));
}

function resolveExpressionDefaultProvider(
  editors: StudioExpressionEditorContribution[],
  context: StudioExpressionEditorContext
) {
  return [...editors]
    .sort((left, right) => (left.order ?? 500) - (right.order ?? 500))
    .find(editor => !!editor.createDefaultValue && editor.supports(context));
}

function resolveExpressionDiagnosticProvider(
  editors: StudioExpressionEditorContribution[],
  context: StudioExpressionEditorContext
) {
  return [...editors]
    .sort((left, right) => (left.order ?? 500) - (right.order ?? 500))
    .find(editor => !!editor.diagnostics && editor.supports(context));
}

function getExpressionEditorDiagnostics(
  editor: StudioExpressionEditorContribution,
  context: StudioExpressionEditorContext,
  value: unknown
) {
  return editor.diagnostics?.(context, value) ?? [];
}

function getExpressionEditorFallbackHint(
  editors: StudioExpressionEditorContribution[],
  context: StudioExpressionEditorContext
) {
  if (context.syntax.toLowerCase() === "literal") return null;

  const metadata = [...editors]
    .sort((left, right) => (left.order ?? 500) - (right.order ?? 500))
    .find(editor => editor.supports(context) && editor.metadata)?.metadata;

  if (!metadata) return `No enhanced editor is registered for ${context.syntax}. Using the generic text editor.`;

  const displayName = metadata.displayName?.trim() || "enhanced editor";
  const installHint = metadata.installHint?.trim();
  const baseHint = `No ${displayName} is registered for ${context.syntax}. Using the generic text editor.`;
  return installHint ? `${baseHint} ${installHint}` : baseHint;
}

function renderExpressionDiagnostics(diagnostics: StudioExpressionEditorDiagnostic[]) {
  if (diagnostics.length === 0) return null;

  return (
    <div className="wf-expression-editor-diagnostics" role="status">
      {diagnostics.map((diagnostic, index) => {
        const severity = diagnostic.severity ?? "info";
        return (
          <p key={`${diagnostic.code ?? "diagnostic"}-${index}`} className={`wf-expression-editor-diagnostic ${severity}`}>
            {diagnostic.code ? <span>{diagnostic.code}</span> : null}
            {diagnostic.message}
          </p>
        );
      })}
    </div>
  );
}

type ResolvedPropertyGroupMetadata = Required<StudioActivityPropertyGroupDescriptor>;

function readPropertyGroupMetadata(customProperties: StudioActivityCustomProperties | undefined): ResolvedPropertyGroupMetadata[] {
  if (!customProperties) return [];

  const candidates = customProperties.propertyGroups;
  if (!Array.isArray(candidates)) return [];

  const groups: ResolvedPropertyGroupMetadata[] = [];
  const seen = new Set<string>();
  candidates.forEach((candidate, index) => {
    const record = asRecord(candidate);
    const category = readFirstNonEmptyString(record?.category, record?.name, record?.id);
    if (!category || seen.has(category)) return;

    const label = readFirstNonEmptyString(record?.label, record?.displayName) ?? category;
    const configuredOrder = typeof record?.order === "number" && Number.isFinite(record.order) ? record.order : index;
    groups.push({ category, label, order: configuredOrder });
    seen.add(category);
  });
  return groups;
}

function asRecord(value: unknown): Record<string, unknown> | null {
  return value != null && typeof value === "object" && !Array.isArray(value)
    ? value as Record<string, unknown>
    : null;
}

function readNonEmptyString(value: unknown): string | null {
  return typeof value === "string" && value.trim() ? value.trim() : null;
}

function readFirstNonEmptyString(...values: unknown[]): string | null {
  for (const value of values) {
    const text = readNonEmptyString(value);
    if (text) return text;
  }

  return null;
}

function isOptionalTier(input: StudioActivityInputDescriptor) {
  return input.tier === "optional" && input.isRequired !== true;
}

function hasDisclosureSignal(signals: Record<string, true>, rowKey: string) {
  return signals[rowKey] === true || Object.keys(signals).some(key => key.startsWith(`${rowKey}\u001e`));
}

function updateDisclosureSignal(current: Record<string, true>, key: string, enabled: boolean): Record<string, true> {
  if (enabled) return current[key] ? current : { ...current, [key]: true as const };
  if (!current[key]) return current;
  const next = { ...current };
  delete next[key];
  return next;
}

function partitionInputGroups(
  groups: ReturnType<typeof groupInputs>,
  shouldInclude: (input: StudioActivityInputDescriptor) => boolean
) {
  return groups
    .map(group => ({ ...group, inputs: group.inputs.filter(shouldInclude) }))
    .filter(group => group.inputs.length > 0);
}

function hasStoredInputValue(activity: ActivityNode, input: StudioActivityInputDescriptor) {
  const propertyName = getInputPropertyName(input);
  if (Object.prototype.hasOwnProperty.call(activity, propertyName)) return true;

  return Array.isArray(activity.inputs) && activity.inputs.some(argument => {
    const record = asRecord(argument);
    return record?.referenceKey === propertyName;
  });
}

function disclosureSignalKey(draftId: string, activity: ActivityNode, input: StudioActivityInputDescriptor) {
  return [draftId, activity.activityVersionId, activity.nodeId, getInputPropertyName(input)].join("\u001f");
}

function groupInputs(inputs: StudioActivityInputDescriptor[], metadata: ResolvedPropertyGroupMetadata[]) {
  const metadataByCategory = new Map(metadata.map(group => [group.category, group]));
  const groups = new Map<string, StudioActivityInputDescriptor[]>();
  // Preserve the catalog delivery order (author-intended: the primary field stays first) and only let an
  // explicit `order` override it. Ties keep the original index, never alphabetical — sorting by name is
  // what pushed the primary input (e.g. Url) to the bottom.
  const orderedInputs = inputs
    .map((input, index) => ({ input, index }))
    .sort((left, right) =>
      (left.input.order ?? left.index) - (right.input.order ?? right.index) ||
      left.index - right.index)
    .map(entry => entry.input);

  for (const input of orderedInputs) {
    const category = input.category?.trim() || "General";
    const group = groups.get(category);
    if (group) group.push(input);
    else groups.set(category, [input]);
  }

  return [...groups.entries()]
    .map(([category, groupedInputs]) => {
      const configured = metadataByCategory.get(category);
      return {
        category,
        label: configured?.label ?? category,
        order: configured?.order ?? Math.min(...groupedInputs.map(input => input.order ?? 0)),
        configured: configured != null,
        inputs: groupedInputs
      };
    })
    .sort((left, right) =>
      left.order - right.order ||
      left.category.localeCompare(right.category)
    );
}

function isSingleLineInput(input: StudioActivityInputDescriptor, editorId: string | undefined) {
  if (input.uiHint?.toLowerCase() === "multiline") return false;
  // Without a Contribution, renderEditor uses a single-line input for any scalar type.
  return !editorId || inlineSyntaxEditorIds.has(editorId);
}

function isExpandableTextInput(input: StudioActivityInputDescriptor, editorId: string | undefined) {
  const uiHint = input.uiHint?.toLowerCase();
  if (uiHint === "checkbox" || uiHint === "dropdown" || uiHint === "combobox") return false;
  if (editorId && !inlineTextEditorIds.has(editorId) && uiHint !== "multiline") return false;

  const normalizedType = input.typeName.split(",", 1)[0]?.trim().toLowerCase();
  return inlineTextTypeNames.has(normalizedType) ||
    uiHint === "singleline" ||
    uiHint === "multiline";
}
