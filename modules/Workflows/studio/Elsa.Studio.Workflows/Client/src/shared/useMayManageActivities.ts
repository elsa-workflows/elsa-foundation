import { hasEffectivePermission, useOptionalAuthContext } from "@elsa-workflows/studio-sdk";

/** Whether to offer changes to activities. The server decides; a server without sign-in tells no permissions and takes changes from everyone. */
export function useMayManageActivities() {
  const session = useOptionalAuthContext()?.session;
  return session?.status !== "authenticated" || hasEffectivePermission(session.permissions, "activities/design:manage");
}
