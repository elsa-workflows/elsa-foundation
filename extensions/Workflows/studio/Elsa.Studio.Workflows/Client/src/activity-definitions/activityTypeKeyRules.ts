import type { ActivityTypeKeyRules } from "./activityDefinitionTypes";

const defaultPattern = "^elsa\\.user(?:\\.[a-z0-9]+(?:-[a-z0-9]+)*)+$";

/** The key the server gives an activity with this display name (`DefaultActivityTypeKeyPolicy.Generate`). */
export function generateActivityTypeKey(displayName: string, rules: ActivityTypeKeyRules): string {
  if (!displayName.trim()) return "";
  const words = displayName.normalize("NFD").replace(/\p{Mn}/gu, "").match(/[a-z0-9]+/gi) ?? ["activity"];
  return `${activityTypeKeyPrefix(rules)}${words.join("-").toLowerCase()}`.slice(0, rules.maximumLength).replace(/-+$/, "");
}

export function validateActivityTypeKey(key: string, rules: ActivityTypeKeyRules): string | null {
  const normalizedKey = key.trim().normalize("NFC").toLowerCase();
  if (!normalizedKey) return null;
  if (normalizedKey.length > rules.maximumLength) return `Use at most ${rules.maximumLength} characters.`;

  const prefix = activityTypeKeyPrefix(rules);
  if (!normalizedKey.startsWith(prefix)) return `Must start with ${prefix}`;

  try {
    if (new RegExp(rules.pattern).test(normalizedKey)) return null;
  } catch {
    return null;
  }

  return rules.pattern === defaultPattern
    ? "Use lowercase letters, digits and single hyphens, with dots between segments."
    : `Must match ${rules.pattern}`;
}

export function activityTypeKeyPrefix(rules: ActivityTypeKeyRules): string {
  return rules.prefix.endsWith(".") ? rules.prefix : `${rules.prefix}.`;
}
