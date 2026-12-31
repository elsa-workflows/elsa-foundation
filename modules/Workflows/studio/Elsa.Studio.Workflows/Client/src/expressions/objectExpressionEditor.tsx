import { Suspense, useEffect, useRef } from "react";
import {
  lazyComponent,
  type StudioActivityPropertyEditorContribution,
  type StudioExpressionEditorContribution,
  type StudioExpressionEditorProps
} from "@elsa-workflows/studio-sdk";
import {
  conflictsWithStructuredEditor,
  describeCollectionForInput,
  describeDictionaryForInput,
  isRepeaterOptOut
} from "../activity-properties/activityProperties";
import { CollectionValueEditor } from "../activity-properties/CollectionValueEditor";
import { normalizeWireValue, parseJson } from "./jsonValue";

export const DictionaryValueEditor = lazyComponent(() => import("../activity-properties/DictionaryValueEditor").then(module => ({ default: module.DictionaryValueEditor })));
export const GenericObjectExpandedEditor = lazyComponent(() => import("./GenericObjectExpandedEditor").then(module => ({ default: module.GenericObjectExpandedEditor })));

const objectSyntax = "Object";

export function ObjectInlineEditor({
  descriptor,
  value,
  disabled = false,
  initialFocus,
  context,
  onChange,
  propertyEditors
}: StudioExpressionEditorProps & { propertyEditors: StudioActivityPropertyEditorContribution[] }) {
  const summaryRef = useRef<HTMLDivElement>(null);
  // Shape-checked: an array on a dictionary input (or an object on a collection input) must stay in the
  // JSON editor below, or the structured editor would coerce the authored value away on first edit.
  const structured = !isRepeaterOptOut(descriptor);
  const dictionaryType = structured && !conflictsWithStructuredEditor("dictionary", value)
    ? describeDictionaryForInput(descriptor)
    : null;
  const collectionType = structured && !conflictsWithStructuredEditor("collection", value)
    ? describeCollectionForInput(descriptor)
    : null;

  useEffect(() => {
    if (initialFocus && !dictionaryType && !collectionType) summaryRef.current?.focus();
  }, [collectionType, dictionaryType, initialFocus]);

  if (dictionaryType) {
    return (
      <Suspense fallback={<DictionaryEditorFallback variant="inline" />}>
        <DictionaryValueEditor
          input={descriptor}
          valueTypeName={dictionaryType.valueTypeName}
          value={value}
          editors={propertyEditors}
          context={{
            activity: context.activity,
            expressionDescriptors: context.expressionDescriptors,
            readOnly: disabled
          }}
          disabled={disabled}
          onChange={onChange}
        />
      </Suspense>
    );
  }

  if (collectionType) {
    return (
      <CollectionValueEditor
        input={descriptor}
        elementTypeName={collectionType.elementTypeName}
        value={value}
        editors={propertyEditors}
        context={{
          activity: context.activity,
          expressionDescriptors: context.expressionDescriptors,
          readOnly: disabled
        }}
        disabled={disabled}
        onChange={onChange}
      />
    );
  }

  return (
    <div
      ref={summaryRef}
      className="wf-object-expression-summary"
      role="status"
      tabIndex={-1}
      aria-label={`${descriptor.displayName || descriptor.name} object summary`}
    >
      <span>{summarizeValue(value)}</span>
      <small>Open the expanded editor to edit JSON.</small>
    </div>
  );
}

export function ObjectExpandedEditor({
  descriptor,
  value,
  disabled = false,
  initialFocus,
  context,
  onChange,
  propertyEditors = []
}: StudioExpressionEditorProps & { propertyEditors?: StudioActivityPropertyEditorContribution[] }) {
  const dictionaryType = !isRepeaterOptOut(descriptor) && !conflictsWithStructuredEditor("dictionary", value)
    ? describeDictionaryForInput(descriptor)
    : null;
  if (dictionaryType) {
    return (
      <Suspense fallback={<DictionaryEditorFallback variant="expanded" />}>
        <DictionaryValueEditor
          input={descriptor}
          valueTypeName={dictionaryType.valueTypeName}
          value={value}
          editors={propertyEditors}
          context={{
            activity: context.activity,
            expressionDescriptors: context.expressionDescriptors,
            readOnly: disabled
          }}
          disabled={disabled}
          variant="expanded"
          onChange={onChange}
        />
      </Suspense>
    );
  }
  return (
    <Suspense fallback={<p role="status">Loading JSON editor…</p>}>
      <GenericObjectExpandedEditor
        descriptor={descriptor}
        syntax={objectSyntax}
        value={value}
        disabled={disabled}
        initialFocus={initialFocus}
        context={context}
        onChange={onChange}
      />
    </Suspense>
  );
}

function summarizeValue(value: unknown) {
  const normalized = normalizeWireValue(value);
  if (Array.isArray(normalized)) return `${normalized.length} ${normalized.length === 1 ? "item" : "items"}`;
  if (normalized && typeof normalized === "object") {
    const count = Object.keys(normalized).length;
    return `${count} ${count === 1 ? "property" : "properties"}`;
  }
  if (normalized == null) return "Empty object";
  if (typeof value === "string" && !parseJson(value).ok) return "Invalid JSON value";
  return "JSON value";
}

function DictionaryEditorFallback({ variant }: { variant: "inline" | "expanded" }) {
  return (
    <div
      className={`wf-dictionary-editor wf-dictionary-editor-loading ${variant}`}
      role="status"
      aria-live="polite"
      aria-busy="true"
    >
      Loading dictionary editor…
    </div>
  );
}

export const objectExpressionEditorId = "elsa.object-expression-editor";

export function createObjectExpressionEditorContribution(
  getPropertyEditors: () => StudioActivityPropertyEditorContribution[]
): StudioExpressionEditorContribution {
  return {
    id: objectExpressionEditorId,
    order: 90,
    supports: context => context.syntax === objectSyntax,
    surfaces: {
      inline: props => <ObjectInlineEditor {...props} propertyEditors={getPropertyEditors()} />,
      expanded: props => <ObjectExpandedEditor {...props} propertyEditors={getPropertyEditors()} />
    },
    createDefaultValue: context => describeCollectionForInput(context.descriptor) ? [] : {}
  };
}
