import type { ActivityTypeKeyRules } from "./activityDefinitionTypes";

const defaultPattern = "^elsa\\.user(?:\\.[a-z0-9]+(?:-[a-z0-9]+)*)+$";

/** The key the server gives an activity with this display name (`DefaultActivityTypeKeyPolicy.Generate`). */
export function generateActivityTypeKey(displayName: string, rules: ActivityTypeKeyRules): string {
  if (!displayName.trim()) return "";
  const words = keyWords(displayName) ?? ["activity"];
  return `${activityTypeKeyPrefix(rules)}${words.join("-").toLowerCase()}`.slice(0, rules.maximumLength).replace(/-+$/, "");
}

/** Whether the name has letters or digits a key can use. Every name without them gives the same key. */
export function namesActivityTypeKey(displayName: string): boolean {
  return keyWords(displayName) !== null;
}

function keyWords(displayName: string) {
  return displayName.normalize("NFD").replace(/\p{Mn}/gu, "").match(/[a-z0-9]+/gi);
}

export function validateActivityTypeKey(key: string, rules: ActivityTypeKeyRules): string | null {
  const normalizedKey = key.trim().normalize("NFC").toLowerCase();
  if (!normalizedKey) return null;
  if (normalizedKey.length > rules.maximumLength) return `Use at most ${rules.maximumLength} characters.`;

  const prefix = activityTypeKeyPrefix(rules);
  if (normalizedKey.startsWith(prefix) && matchesPattern(normalizedKey, rules.pattern)) return null;

  return rules.pattern === defaultPattern
    ? `Start with ${prefix} and use lowercase letters, digits and single hyphens, with dots between segments.`
    : `Start with ${prefix} and match ${rules.pattern}`;
}

/** The server checks again, so a pattern this browser cannot read refuses nothing here. */
function matchesPattern(key: string, pattern: string): boolean {
  try {
    return new RegExp(pattern).test(key);
  } catch {
    return true;
  }
}

export function activityTypeKeyPrefix(rules: ActivityTypeKeyRules): string {
  return rules.prefix.endsWith(".") ? rules.prefix : `${rules.prefix}.`;
}
