import { qualifyStudioBackendPath } from "@elsa-workflows/studio-sdk";

export const secretBrowseKeys = ["search", "type", "store", "scope", "status"] as const;
/** The search and filters of the list. They travel in the URL, so the list is unchanged after editing a secret. */
export type SecretBrowse = Record<typeof secretBrowseKeys[number], string>;

export function readSecretBrowse(search: string): SecretBrowse {
  const query = new URLSearchParams(search);
  const read = (key: keyof SecretBrowse) => query.get(key) ?? "";
  return { search: read("search"), type: read("type"), store: read("store"), scope: read("scope"), status: read("status") };
}

export function secretPath(browse: SecretBrowse, { edit, focus, focusCreate, locationHref }: {
  /** The secret to edit, or an empty name for a new one. Omit it for the list. */
  edit?: string; focus?: string; focusCreate?: boolean; locationHref?: string;
} = {}) {
  const query = new URLSearchParams();
  for (const key of secretBrowseKeys) if (browse[key]) query.set(key, browse[key]);
  if (focus) query.set("focusSecret", focus);
  if (focusCreate) query.set("focusCreate", "1");
  const path = edit === undefined ? "/security/secrets" : edit === "" ? "/security/secrets/new" : `/security/secrets/${encodeURIComponent(edit)}/edit`;
  return qualifyStudioBackendPath(path + (query.size ? `?${query}` : ""), locationHref);
}
