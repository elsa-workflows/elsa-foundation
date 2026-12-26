import { useOptionalAuthContext } from "./AuthContext";
import { hasEffectivePermission } from "./hasEffectivePermission";
import type { AuthSession } from "./types";

/** Whether to offer an action to this session. The server decides; a server without sign-in tells no permissions and takes every action. */
export function sessionMay(session: AuthSession | undefined, permission: string) {
  return session?.status !== "authenticated" || hasEffectivePermission(session.permissions, permission);
}

/** Tells which actions to offer to the user: `const may = useMay(); may("orders:manage")`. */
export function useMay() {
  const session = useOptionalAuthContext()?.session;
  return (permission: string) => sessionMay(session, permission);
}
