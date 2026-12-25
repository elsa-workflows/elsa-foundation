import type { StudioActivityInputDescriptor } from "@elsa-workflows/studio-sdk";
import type { ActivityCatalogItem, ActivityNode } from "../workflow-model/workflowTypes";
import { getInputPropertyName, readPortableExpressionDefinition, readWrappedInputValue } from "../activity-properties/activityProperties";
import { isTechnicalActivityLabel } from "./technicalActivityLabel";
import { isMaskedInput, readSecretReference } from "../activity-properties/maskedInput";
import { describeInferredSource } from "../activity-properties/conversionSource";
import { isHttpEndpointType } from "../test-runs/http/httpTestRequest";

/**
 * A per-instance one-liner for a canvas node: a preview of the activity's most meaningful authored
 * input (the text for Write Line, the condition for If, the URL for HTTP Request). It is what
 * distinguishes two nodes of the same type, so it replaces the static `category · kind` subtitle.
 *
 * Returns `undefined` when nothing meaningful is authored yet — the node then falls back to its bare
 * kind (Action/Trigger/…). The result is intentionally NOT truncated: the caller truncates for the
 * visible line while keeping the full string for the tooltip.
 */
export function formatActivitySummary(activity: ActivityNode, catalogItem: ActivityCatalogItem): string | undefined {
  const headline = pickHeadlineInput(catalogItem);
  if (!headline) return undefined;

  const expression = readHeadlineExpression(activity, headline);
  if (!expression) return undefined;
  const summary = formatExpression(expression.type, expression.value);
  if (!summary) return undefined;
  if (isMaskedInput(headline)) {
    // The summary is also the node's tooltip and is reused by the run and executable views, so a masked input (a
    // password hint, or declared sensitive or secret-only) shows nothing of what it stores there but the name of a
    // Secret Reference, which names a secret without holding its value.
    return readSecretReference(expression.type, expression.value)?.name ?? "Protected value";
  }
  return isTechnicalActivityLabel(summary) ? undefined : summary;
}

/**
 * HTTP endpoints summarize their route rather than the start-workflow setting. Other activities
 * use the primary input, mirroring the property panel's ordering (`groupInputs`): browsable
 * inputs sorted by an explicit `order`, falling back to catalog delivery order, ties keeping the
 * original index (never alphabetical) so the author-intended first field stays first.
 */
function pickHeadlineInput(catalogItem: ActivityCatalogItem): StudioActivityInputDescriptor | undefined {
  const inputs = (catalogItem.inputs ?? []) as StudioActivityInputDescriptor[];
  if (isHttpEndpointType(catalogItem.activityTypeKey)) {
    return inputs.find(input => input.isBrowsable !== false && getInputPropertyName(input).toLowerCase() === "path");
  }
  if (isEventActivityType(catalogItem.activityTypeKey)) {
    return inputs.find(input => input.isBrowsable !== false && getInputPropertyName(input).toLowerCase() === "eventname");
  }
  return inputs
    .map((input, index) => ({ input, index }))
    .filter(entry => entry.input.isBrowsable !== false)
    .sort((left, right) => (left.input.order ?? left.index) - (right.input.order ?? right.index) || left.index - right.index)
    .map(entry => entry.input)[0];
}

/**
 * Reads the authored expression for `descriptor` from either node shape: the editor keeps values as a
 * top-level property keyed by `referenceKey` (expanded form), while a wire-shaped node carries them in
 * `inputs[]` as `{ referenceKey, value: { value, expressionType } }`. Returns `undefined` when the
 * input was never authored (so the summary falls back to the kind rather than showing a default).
 */
function readHeadlineExpression(activity: ActivityNode, descriptor: StudioActivityInputDescriptor): { type: string; value: unknown } | undefined {
  const propertyName = getInputPropertyName(descriptor);
  const expanded = activity[propertyName];
  if (expanded !== undefined) return readWrappedInputValue(expanded, descriptor).expression;

  const wire = Array.isArray(activity.inputs)
    ? activity.inputs.find(entry => isRecord(entry) && entry.referenceKey === descriptor.referenceKey)
    : undefined;
  if (isRecord(wire) && isRecord(wire.value)) {
    return { type: typeof wire.value.expressionType === "string" ? wire.value.expressionType : "Literal", value: wire.value.value };
  }

  return undefined;
}

/**
 * Renders an authored `{ type, value }` as a compact display string:
 * - literals: strings quoted, numbers/booleans verbatim; empty/null/structured values yield `undefined`
 *   (nothing useful to show → fall back to kind, never "[object Object]").
 * - text expressions (JavaScript/Liquid/C#/…): the raw expression source, e.g. `total > 100`.
 * - reference expressions (Variable/Input): a source caption, since the value is a structured reference.
 */
function formatExpression(expressionType: string, value: unknown): string | undefined {
  const type = expressionType.trim().toLowerCase();

  if (type === "" || type === "literal" || type === "object") {
    if (typeof value === "string") {
      const trimmed = value.trim();
      // A structured literal on a scalar input is presented as Object JSON text (#6088, #5373); it stays structured.
      if (type === "object" && isStructuredJsonText(trimmed)) return undefined;
      return trimmed ? `"${trimmed}"` : undefined;
    }
    if (typeof value === "number" || typeof value === "boolean") return String(value);
    return undefined;
  }

  if (type === "variable" || type === "input") return describeInferredSource(type, value, "auto");

  const source = typeof value === "string" ? value : readPortableExpressionDefinition(value, type)?.source;
  return source?.trim() || undefined;
}

function isStructuredJsonText(text: string): boolean {
  if (!text.startsWith("{") && !text.startsWith("[")) return false;
  try {
    return isRecord(JSON.parse(text));
  } catch {
    return false;
  }
}

function isRecord(value: unknown): value is Record<string, unknown> {
  return typeof value === "object" && value !== null;
}

function isEventActivityType(activityType: string | null | undefined) {
  const normalized = activityType?.trim().toLowerCase();
  return normalized === "elsa.event" || normalized?.endsWith(".event") === true;
}
