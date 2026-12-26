import { useContext, useMemo } from "react";
import { sessionMay, useOptionalAuthContext } from "@elsa-workflows/studio-sdk";
import { hostControlPermissions } from "./hostControlPermissions";
import { HostAuthContext } from "./auth/HostAuthContext";

// Whether the signed-in user may perform each host-control action, from their session permissions. Used to PROACTIVELY
// hide/disable affordances the user can't use; the server-side bridge gate remains the authority (#249, ADR 0037).
//
// The AuthContext is read optionally so host-control pages render outside an <AuthProvider> (e.g. isolated tests) with full access.
export interface HostControlAccess {
  canReadModuleManagement: boolean;
  canManageModuleManagement: boolean;
}

export function useHostControlAccess(): HostControlAccess {
  const currentAuth = useOptionalAuthContext();
  const hostAuth = useContext(HostAuthContext);
  const auth = hostAuth ?? currentAuth;

  return useMemo(() => {
    const may = (permission: string) => sessionMay(auth?.session, permission);

    return {
      canReadModuleManagement: may(hostControlPermissions.moduleManagementRead),
      canManageModuleManagement: may(hostControlPermissions.moduleManagementManage)
    };
  }, [auth]);
}
