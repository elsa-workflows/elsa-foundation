import { numberTextError } from "../workflow-model/workflowProperties";

// Defaults are kept as the text the author wrote: a number is never rewritten by parsing it.

// True when `value` is empty or already fits the specialized editor's expected format. A stored default
// that doesn't fit (e.g. an ISO datetime for a `date` input, or a non-boolean string for `checkbox`)
// must NOT be forced into the typed control — the browser would render it blank and silently clobber it
// on interaction — so we fall back to a plain text field that shows and round-trips the raw value.
export function fitsEditor(editor: string, value: string): boolean {
  if (value === "") return true;
  if (editor === "checkbox") return value === "true" || value === "false" || value === "True" || value === "False";
  if (editor === "number") return Number.isFinite(Number(value.trim())) && value.trim() !== "";
  if (editor === "date") {
    const date = new Date(value);
    return /^\d{4}-\d{2}-\d{2}$/.test(value) && date.getUTCFullYear() > 0 && date.toISOString().slice(0, 10) === value;
  }
  return true;
}

export function isJsonToken(token: string): boolean {
  try { JSON.parse(token); return true; } catch { return false; }
}

export function requiresDateTimeOffset(alias: string): boolean {
  const name = alias.split(".").at(-1)?.toLowerCase();
  return name === "datetime" || name === "datetimeoffset";
}

function isIsoTimestamp(value: string): boolean {
  const dateTimeWithOffset = /^\d{4}-\d{2}-\d{2}T(?:[01]\d|2[0-3]):[0-5]\d(?::[0-5]\d(?:\.\d{1,16})?)?(?:Z|[+-](?:(?:0\d|1[0-3]):[0-5]\d|14:00))$/;
  return dateTimeWithOffset.test(value) && fitsEditor("date", value.slice(0, 10));
}

export function collectionItemError(token: string, editor: string, alias: string): string | null {
  let value: unknown;
  try { value = JSON.parse(token); } catch { return "Enter one valid JSON value."; }
  if (editor === "checkbox" && typeof value !== "boolean") return "Enter a JSON boolean (true or false).";
  if (editor === "number") return typeof value === "number" ? numberTextError(alias, token) ?? null : "Enter a JSON number.";
  // Null handling and custom type conversion remain the publisher's responsibility.
  if ((alias === "String" || editor === "date") && value !== null && typeof value !== "string") return "Enter a JSON string.";
  if (editor === "date" && typeof value === "string") {
    if (requiresDateTimeOffset(alias)) {
      if (!isIsoTimestamp(value))
        return "Enter an ISO 8601 date and time with a UTC offset, for example 2024-02-29T12:00:00Z.";
    } else if ((value === "" || !fitsEditor(editor, value)) && !isIsoTimestamp(value)) {
      return "Enter a valid calendar date (YYYY-MM-DD).";
    }
  }
  return null;
}

export function collectionItemNeedsRaw(token: string, editor: string, error: string | null): boolean {
  if (error) return true;
  if (editor === "json" || editor === "number" || editor === "checkbox") return false;
  try { return typeof JSON.parse(token) !== "string"; } catch { return true; }
}

// Validate once, then retain each top-level token's source. JSON.parse is never used to save numbers.
export function collectionDefaultTokens(value: string): string[] | null {
  if (value === "") return [];
  const source = value.trim();
  try { if (!Array.isArray(JSON.parse(source))) return null; } catch { return null; }
  const items: string[] = [];
  let start = 1, depth = 0, quoted = false, escaped = false;
  for (let index = 1; index < source.length - 1; index += 1) {
    const character = source[index];
    if (quoted) {
      if (escaped) escaped = false;
      else if (character === "\\") escaped = true;
      else if (character === '"') quoted = false;
    } else if (character === '"') quoted = true;
    else if (character === "[" || character === "{") depth += 1;
    else if (character === "]" || character === "}") depth -= 1;
    else if (character === "," && depth === 0) { items.push(source.slice(start, index).trim()); start = index + 1; }
  }
  const last = source.slice(start, -1).trim();
  if (last) items.push(last);
  return items;
}

export function collectionItemText(token: string, editor: string): string {
  if (editor === "json") return token;
  try {
    const value: unknown = JSON.parse(token);
    return typeof value === "string" ? value : token;
  } catch { return token; }
}

export function collectionItemToken(text: string, editor: string): string {
  if (editor === "json" || editor === "checkbox") return text;
  if (editor === "number" && /^-?(?:0|[1-9]\d*)(?:\.\d+)?(?:[eE][+-]?\d+)?$/.test(text.trim())) return text.trim();
  return JSON.stringify(text);
}
