import { useOptionalAuthContext } from "@elsa-workflows/studio-sdk";

/** Whether to offer changes to activities. The server decides; a server without sign-in tells no permissions and takes changes from everyone. */
export function useMayManageActivities() {
  const session = useOptionalAuthContext()?.session;
  return session?.status !== "authenticated" || ["*", "activities/design:manage"].some(permission => session.permissions.includes(permission));
}
