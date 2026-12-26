import { hasEffectivePermission, useAuthSession } from "@elsa-workflows/studio-sdk";

/** Whether to offer creating a workflow. The server decides; a server without sign-in tells no permissions and takes changes from everyone. */
export function useMayCreateWorkflows() {
  const session = useAuthSession();
  return session.status !== "authenticated" || hasEffectivePermission(session.permissions, "workflows/design:manage");
}
