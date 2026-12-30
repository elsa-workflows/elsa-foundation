import { useQuery, useQueryClient } from "@tanstack/react-query";
import { StudioHttpError, useMay, type StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import { getStudioRuntime } from "../shared/studioRuntime";

const readPreferences = "studio/preferences:read";
const route = "/_elsa/studio/preferences/workflow-starters/default";
const manageDefaults = "studio/preferences/defaults:manage";
const none: ReadonlySet<string> = new Set();

interface HiddenStartersDocument { revision: string; value: { hidden: string[] } }

const headers = () => ({ "X-Elsa-Studio-Host-Id": getStudioRuntime()?.hostId ?? "default" });
const signedIn = () => Boolean(getStudioRuntime()?.identity?.subject);

/** The stored choice, or null when nobody has made one yet, or when the server keeps no preferences (404). */
async function readDocument(context: StudioEndpointContext) {
  try {
    return await context.http.getJson<HiddenStartersDocument | null>(route, { headers: headers() });
  } catch (error) {
    if (error instanceof StudioHttpError && error.status === 404) return null;
    throw error;
  }
}

async function saveHidden(context: StudioEndpointContext, ids: readonly string[], hide: boolean) {
  // Changes the latest choice, so that another administrator's change to another starter stays.
  const current = await readDocument(context);
  const hidden = new Set(current?.value.hidden);
  for (const id of ids) if (hide) hidden.add(id); else hidden.delete(id);
  return context.http.putJson<HiddenStartersDocument>(route, { schemaVersion: 1, value: { hidden: [...hidden] } },
    { headers: { ...headers(), ...(current ? { "If-Match": `"${current.revision}"` } : { "If-None-Match": "*" }) } });
}

/**
 * The built-in starters that an administrator has hidden for everyone. `hidden` is null while that is unknown. When it can't
 * be read, all starters are offered. The server keeps the choice only for signed-in users that may read preferences.
 */
export function useHiddenStarters(context: StudioEndpointContext, enabled = true) {
  const may = useMay();
  const canRead = signedIn() && may(readPreferences);
  const queryClient = useQueryClient();
  const queryKey = ["workflow-hidden-starters", context.baseUrl];
  const query = useQuery({ queryKey, enabled: enabled && canRead, staleTime: 0, retry: false, queryFn: () => readDocument(context) });
  const hidden = query.data ? new Set(query.data.value.hidden) : canRead && query.isPending ? null : none;
  return {
    hidden: hidden as ReadonlySet<string> | null,
    canChange: may(manageDefaults) && query.isSuccess,
    error: query.error,
    async refresh() { if (canRead) await query.refetch(); },
    async setHidden(ids: readonly string[], hide: boolean) {
      queryClient.setQueryData(queryKey, await saveHidden(context, ids, hide));
    }
  };
}
