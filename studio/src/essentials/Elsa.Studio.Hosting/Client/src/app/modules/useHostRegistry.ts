import { useQuery } from "@tanstack/react-query";
import type { ElsaStudioModuleApi, StudioHostId } from "@elsa-workflows/studio-sdk";
import { readRegistry, RegistryError } from "./moduleManagementApi";

export const registryKey = (hostId: StudioHostId) => ["module-management", hostId];

/** What a host has installed. After a failed refresh the last answer stays, unless the user may no longer see it. */
export function useHostRegistry(api: ElsaStudioModuleApi, hostId: StudioHostId) {
  const query = useQuery({
    queryKey: registryKey(hostId),
    queryFn: () => readRegistry(api, hostId),
    // Studio installs an uploaded package only after it has answered.
    staleTime: 0,
    retry: false
  });
  const error = query.error as RegistryError | null;
  return {
    registry: error?.hidesModules ? undefined : query.data,
    /** The server was never connected to Studio, which is a setup to make and not a failure. */
    notConnected: error?.problem === "unconfigured",
    error: error && error.problem !== "unconfigured" ? error.message : null,
    loading: query.isFetching,
    refresh: async () => { await query.refetch(); }
  };
}
