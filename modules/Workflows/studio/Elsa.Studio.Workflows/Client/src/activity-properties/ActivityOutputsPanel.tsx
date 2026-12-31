import { useId, useState } from "react";
import type { StudioActivityDescriptor, StudioActivityOutputDescriptor, StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import type { ActivityNode, VisibleVariableView } from "../workflow-model/workflowTypes";
import type { ScopedVariableAnalysisStatus } from "../workflow-model/workflowDesignApi";
import { formatTypeName } from "./activityProperties";
import { conversionModeDescriptors, describeInferredSource, isDefaultConversion, readConversionMode } from "./conversionSettings";
import { ConversionControl, useConversionProfiles } from "./ActivityPropertiesPanel";
import { DisclosureChip, FieldMenu } from "./FieldMenu";
import { SensitiveBadge, sensitivityMenuItem } from "./sensitivity";
import { getOutputPropertyName, readOutputCapture, withCaptureConversion, writeOutputCapture, type ActivityOutputCapture } from "./activityOutputCapture";
import { makeVariableReference, referencedVariableKey } from "../variables/scopedVariables";
import { convertibleValue } from "../variables/variableCreation";
import { VariablePicker } from "../variables/VariablePicker";

/**
 * Inspector Outputs editor. An activity output is produced, not authored, but the author may capture its
 * value into a workflow variable (v1: workflow-scope targets only). Each browsable output renders its
 * name/type/description plus a scope-aware variable-target picker ("Capture into…") and an optional
 * conversion control; an empty selection clears the capture. The capture rides the node as a top-level
 * property folded into `node.outputs[]` by the wire layer. The section stays quiet when nothing is bound.
 */
export function ActivityOutputsPanel({
  descriptor,
  activity,
  context,
  visibleVariables,
  scopeStatus,
  scopeRetry,
  showHeading = true,
  emptyLabel = null,
  onChange
}: {
  descriptor: StudioActivityDescriptor | null;
  activity: ActivityNode | null;
  context: StudioEndpointContext;
  visibleVariables: VisibleVariableView[];
  scopeStatus: ScopedVariableAnalysisStatus;
  scopeRetry?: () => void;
  /** Lets an enclosing Inspector tab provide the section context without a duplicate heading. */
  showHeading?: boolean;
  /** Optional empty state for contexts where the absence of outputs should be explicit. */
  emptyLabel?: string | null;
  onChange(activity: ActivityNode): void;
}) {
  const conversionProfiles = useConversionProfiles(context);
  if (!descriptor || !activity) return null;

  const outputs = descriptor.outputs.filter(output => output.isBrowsable !== false);
  if (outputs.length === 0) {
    return emptyLabel ? <p className="wf-muted wf-inspector-tab-empty">{emptyLabel}</p> : null;
  }

  return (
    <div className="wf-outputs">
      {showHeading ? <span className="wf-section-label">Outputs</span> : null}
      {outputs.map(output => (
        <OutputCaptureRow
          key={getOutputPropertyName(output)}
          output={output}
          capture={readOutputCapture(activity, output)}
          visibleVariables={visibleVariables}
          scopeStatus={scopeStatus}
          scopeRetry={scopeRetry}
          conversionProfiles={conversionProfiles}
          onChange={capture => onChange(writeOutputCapture(activity, output, capture))}
        />
      ))}
    </div>
  );
}

function OutputCaptureRow({
  output,
  capture,
  visibleVariables,
  scopeStatus,
  scopeRetry,
  conversionProfiles,
  onChange
}: {
  output: StudioActivityOutputDescriptor;
  capture: ActivityOutputCapture | null;
  visibleVariables: VisibleVariableView[];
  scopeStatus: ScopedVariableAnalysisStatus;
  scopeRetry?: () => void;
  conversionProfiles: ReturnType<typeof useConversionProfiles>;
  onChange(capture: ActivityOutputCapture | null): void;
}) {
  const labelId = useId();
  const [conversionOpen, setConversionOpen] = useState(false);
  const label = output.displayName || output.name;

  const conversionAuthored = capture ? !isDefaultConversion(capture.conversion) : false;
  const conversionMode = readConversionMode(capture?.conversion);
  const conversionModeDisplayName =
    conversionModeDescriptors.find(descriptor => descriptor.mode === conversionMode)?.displayName ?? "Auto";
  const conversionCaption = capture
    ? `${describeInferredSource("Variable", capture.target, conversionMode)} → ${formatTypeName(output.typeName)}`
    : "";

  // Reuse ConversionControl by presenting the capture as a wrapped Variable-expression value; its onChange
  // returns the wrapped shape, so map its `conversion` back onto the capture.
  const wrappedForConversion = capture
    ? { typeName: output.typeName, expression: { type: "Variable", value: capture.target }, conversion: capture.conversion }
    : null;

  return (
    <div className="wf-output-row">
      <div className="wf-output-row-header">
        <span className="wf-output-name" id={labelId}>{label}</span>
        <div className="wf-output-row-header-meta">
          <span className="wf-output-type">{formatTypeName(output.typeName)}</span>
          <SensitiveBadge argument={capture} />
          {capture ? <FieldMenu label={label} items={[
            {
              id: "conversion",
              label: conversionOpen ? "Hide conversion" : "Show conversion",
              description: `${conversionModeDisplayName} · ${conversionCaption}`,
              onSelect: () => setConversionOpen(open => !open)
            },
            sensitivityMenuItem(capture, false, onChange)
          ]} /> : null}
        </div>
      </div>
      {output.description ? <p className="wf-output-description">{output.description}</p> : null}
      <VariablePicker
        label="Capture into"
        labelledBy={labelId}
        variables={visibleVariables.filter(variable => variable.isWorkflowScope)}
        takenNames={visibleVariables.filter(variable => !variable.isWorkflowScope).map(variable => variable.name)}
        value={convertibleValue(output.typeName, output.collectionKind)}
        status={scopeStatus}
        retry={scopeRetry}
        selected={referencedVariableKey(capture?.target ?? null)}
        clearLabel="Not captured"
        onSelect={variable => {
          if (!variable) {
            onChange(null);
            return;
          }
          const target = makeVariableReference(variable.referenceKey, variable.scopeId);
          onChange(capture ? { ...capture, target } : { target });
        }}
      />
      {capture && wrappedForConversion && (conversionOpen || conversionAuthored) ? (
        <div className="wf-conversion-region">
          {conversionOpen ? (
            <ConversionControl
              inputLabel={label}
              targetType={formatTypeName(output.typeName)}
              wrapped={wrappedForConversion}
              profiles={conversionProfiles}
              disabled={false}
              onChange={next => onChange(withCaptureConversion(capture, next.conversion ?? null))}
            />
          ) : (
            <DisclosureChip
              ariaLabel={`Edit ${label} conversion: ${conversionModeDisplayName} (${conversionCaption})`}
              onOpen={() => setConversionOpen(true)}
            >
              {conversionModeDisplayName} · {conversionCaption}
            </DisclosureChip>
          )}
        </div>
      ) : null}
    </div>
  );
}
