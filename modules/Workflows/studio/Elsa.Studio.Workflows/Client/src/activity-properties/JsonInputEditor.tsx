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
  const stored = jsonText(wrapped);
  const authored = hasAuthoredInput(activity, input);
  const text = (disabled ? null : drafts.read<string>(activity, input)) ?? (authored ? stored : "");
  const invalid = text.trim() !== "" && !parseJson(text).ok;

  useEffect(() => {
    if (initialFocus) fieldRef.current?.focus();
  }, [initialFocus]);

  const change = (next: string) => {
    if (next.trim() && !parseJson(next).ok) {
      drafts.write(activity, input, next);
      showDraft();
      return;
    }
    drafts.clear(activity, input);
    showDraft();
    if (next.trim()) onChange(writeInputValue(activity, input, withExpression(wrapped, "Object", next)));
    // A mark or a conversion belongs to an authored value, so an emptied input that has one stays authored.
    else if (wrapped.argumentExtras || wrapped.conversion != null) onChange(writeInputValue(activity, input, withExpression(wrapped, "Literal", "")));
    else if (authored) onChange(unsetInput(activity, input));
  };

  return (
    <StudioField label={`${input.displayName || input.name} JSON value`} error={invalid ? "Enter a valid JSON value." : undefined} errorRole="alert" disabled={disabled}>
      <textarea
        ref={fieldRef}
        className={expanded ? undefined : "studio-growing-text studio-growing-text--multiline"}
        rows={expanded ? 16 : undefined}
        value={text}
        placeholder={stored || "Enter JSON"}
        spellCheck={false}
        onChange={event => change(event.target.value)}
      />
    </StudioField>
  );
}

/** An Object value is JSON text already; a Literal is the value itself, and an empty one is no value. */
function jsonText({ expression: { type, value } }: WrappedActivityInputValue): string {
  if (value == null || value === "") return "";
  return type === "Object" && typeof value === "string" ? value : JSON.stringify(value, null, 2);
}
