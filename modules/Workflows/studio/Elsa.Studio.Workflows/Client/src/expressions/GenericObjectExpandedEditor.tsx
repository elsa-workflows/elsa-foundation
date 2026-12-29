import { useEffect, useRef, useState } from "react";
import {
  StudioCodeEditor,
  type StudioCodeDiagnostic,
  type StudioCodeDocument,
  type StudioCodeLanguageAdapter
} from "@elsa-workflows/studio-code-editor";
import type { StudioExpressionEditorProps } from "@elsa-workflows/studio-sdk";
import { useInputDrafts } from "../activity-properties/inputDrafts";
import { normalizeWireValue, parseJson } from "./jsonValue";

const jsonLanguageAdapter: StudioCodeLanguageAdapter = { language: "json", displayName: "JSON" };

type GenericObjectExpandedEditorProps = StudioExpressionEditorProps & { rawJson?: boolean; wireJson?: boolean };

/** Starts again when a read-only view, such as a tested version, takes the place of the draft: each shows its own text. */
export function GenericObjectExpandedEditor(props: GenericObjectExpandedEditorProps) {
  return <JsonField key={props.disabled ? "read-only" : "editable"} {...props} />;
}

function JsonField({ descriptor, value, disabled = false, initialFocus, context, onChange, rawJson = false, wireJson = false }: GenericObjectExpandedEditorProps) {
  const uri = `elsa://expressions/object/${encodeURIComponent(descriptor.name || "value")}.json`;
  const parse = rawJson ? parseJson : parseStructuredJson;
  const externalKey = rawJson ? wireJson && typeof value === "string" ? value : JSON.stringify(value) : serializeValue(value);
  const inputDrafts = useInputDrafts();
  const [draft, setDraft] = useState(() => (disabled ? null : inputDrafts.read<string>(context.activity, descriptor)) ?? formatJsonEditorValue(value, rawJson, wireJson));
  const [diagnostic, setDiagnostic] = useState<StudioCodeDiagnostic | null>(() => diagnoseJson(draft, uri, rawJson));
  const emittedKey = useRef<string | null>(null);
  const previousKey = useRef(externalKey);
  const document: StudioCodeDocument = { uri, language: "json", value: draft };

  useEffect(() => {
    // An edit to another input of the activity leaves this text alone.
    if (previousKey.current === externalKey) return;
    previousKey.current = externalKey;
    if (emittedKey.current === externalKey) {
      emittedKey.current = null;
      return;
    }
    const nextDraft = (disabled ? null : inputDrafts.read<string>(context.activity, descriptor)) ?? formatJsonEditorValue(value, rawJson, wireJson);
    setDraft(nextDraft);
    setDiagnostic(diagnoseJson(nextDraft, uri, rawJson));
  }, [context.activity, descriptor, disabled, externalKey, inputDrafts, rawJson, uri, value, wireJson]);

  const handleChange = (nextDocument: StudioCodeDocument) => {
    setDraft(nextDocument.value);
    const parsed = parse(nextDocument.value);
    if (parsed.ok) {
      emittedKey.current = rawJson ? nextDocument.value : serializeValue(parsed.value);
      inputDrafts.clear(context.activity, descriptor);
      setDiagnostic(null);
      onChange(rawJson ? nextDocument.value : parsed.value);
    } else {
      inputDrafts.write(context.activity, descriptor, nextDocument.value);
      setDiagnostic(toDiagnostic(parsed.error, uri));
    }
  };

  return (
    <div className="wf-object-json-editor">
      <StudioCodeEditor
        ariaLabel={`${descriptor.displayName || descriptor.name} JSON value`}
        document={document}
        diagnostics={diagnostic ? [diagnostic] : []}
        languageAdapter={jsonLanguageAdapter}
        minHeight="max(260px, 40vh)"
        readOnly={disabled}
        focusOnMount={initialFocus}
        theme="studio"
        onChange={handleChange}
      />
    </div>
  );
}

function formatJsonEditorValue(value: unknown, rawJson: boolean, wireJson: boolean) {
  if (!rawJson) return formatValue(value);
  if (wireJson && typeof value === "string") return value;
  return JSON.stringify(value === undefined ? {} : value, null, 2) ?? "{}";
}

function formatValue(value: unknown): string {
  let normalized = value;
  if (typeof value === "string") {
    const parsedWireValue = parseJson(value);
    if (!parsedWireValue.ok) return value;
    normalized = parsedWireValue.value;
  }
  try {
    return JSON.stringify(normalized ?? {}, null, 2) ?? "{}";
  } catch {
    return typeof value === "string" ? value : "{}";
  }
}

function serializeValue(value: unknown) {
  const normalized = normalizeWireValue(value);
  try {
    return JSON.stringify(normalized) ?? "undefined";
  } catch {
    return "unserializable";
  }
}

function diagnoseJson(value: string, uri: string, rawJson = false) {
  const parsed = rawJson ? parseJson(value) : parseStructuredJson(value);
  return parsed.ok ? null : toDiagnostic(parsed.error, uri);
}

function toDiagnostic(error: unknown, uri: string): StudioCodeDiagnostic {
  return {
    uri,
    severity: "error",
    code: "INVALID_JSON",
    message: `Invalid JSON: ${error instanceof Error ? error.message : "Unable to parse the document."}`
  };
}

function parseStructuredJson(value: string): { ok: true; value: object } | { ok: false; error: unknown } {
  const parsed = parseJson(value);
  if (!parsed.ok) return parsed;
  if (parsed.value == null || typeof parsed.value !== "object") {
    return { ok: false, error: new Error("Top-level JSON must be an object or array.") };
  }
  return { ok: true, value: parsed.value };
}
