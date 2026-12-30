import { useEffect, useReducer, useRef } from "react";
import { StudioField } from "@elsa-workflows/studio-ui";
import type { StudioActivityInputDescriptor } from "@elsa-workflows/studio-sdk";
import { parseJson } from "../expressions/jsonValue";
import type { ActivityNode } from "../workflow-model/workflowTypes";
import { hasAuthoredInput, readWrappedInput, unsetInput, withExpression, writeInputValue, type WrappedActivityInputValue } from "./activityProperties";
import { useInputDrafts } from "./inputDrafts";

/**
 * The JSON text of an input that takes any JSON value. The input keeps the text as the author typed it, because parsing
 * it would round a large number. Text that isn't JSON yet waits in the input drafts of the page.
 */
export function JsonInputEditor({ activity, input, disabled, initialFocus, expanded = false, onChange }: {
  activity: ActivityNode;
  input: StudioActivityInputDescriptor;
  disabled: boolean;
  initialFocus?: boolean;
  /** In the dialog the field is tall from the start; in the panel it grows with its text. */
  expanded?: boolean;
  onChange(activity: ActivityNode): void;
}) {
  const fieldRef = useRef<HTMLTextAreaElement>(null);
  const drafts = useInputDrafts();
  const [, showDraft] = useReducer((edits: number) => edits + 1, 0);
  const wrapped = readWrappedInput(activity, input);
  const authored = hasAuthoredInput(activity, input);
  const stored = jsonText(wrapped);
  const text = (disabled ? null : drafts.read<string>(activity, input)) ?? (authored ? stored : "");
  // Emptying the field unsets the input. That would also drop its sensitivity mark or conversion, so one that has any
  // asks for a value instead.
  const canUnset = !wrapped.argumentExtras && wrapped.conversion == null;
  const findError = (next: string) => {
    if (!next.trim()) return canUnset ? null : "Enter a JSON value, or null for none.";
    const parsed = parseJson(next);
    return parsed.ok ? null : `Enter a valid JSON value. ${(parsed.error as SyntaxError).message}`;
  };

  useEffect(() => {
    if (initialFocus) fieldRef.current?.focus();
  }, [initialFocus]);

  const change = (next: string) => {
    if (findError(next)) drafts.write(activity, input, next);
    else {
      drafts.clear(activity, input);
      if (next.trim()) onChange(writeInputValue(activity, input, withExpression(wrapped, "Object", next)));
      else if (authored) onChange(unsetInput(activity, input));
    }
    showDraft();
  };

  return (
    <StudioField label={`${input.displayName || input.name} JSON value`} error={findError(text)} errorRole="alert" disabled={disabled}>
      <textarea
        ref={fieldRef}
        className={expanded ? undefined : "studio-growing-text studio-growing-text--multiline"}
        rows={expanded ? 16 : undefined}
        value={text}
        placeholder={stored || "Enter JSON"}
        spellCheck={false}
        autoCapitalize="off"
        autoCorrect="off"
        onChange={event => change(event.target.value)}
      />
    </StudioField>
  );
}

/** An Object value is JSON text already; a Literal is the value itself, which is empty after a switch from an expression. */
function jsonText({ expression: { type, value } }: WrappedActivityInputValue): string {
  if (value == null || value === "") return "";
  return type === "Object" && typeof value === "string" ? value : JSON.stringify(value, null, 2);
}
