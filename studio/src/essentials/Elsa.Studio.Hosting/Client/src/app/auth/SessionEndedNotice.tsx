import React, { useSyncExternalStore } from "react";
import { StudioAlert, StudioButton } from "@elsa-workflows/studio-ui";
import { useAuthContext, type AuthProviderManager } from "@elsa-workflows/studio-sdk";

/**
 * Offers to sign in again when the server ended the session while Studio is open. The screens stay, because one of them
 * can hold unsaved work.
 */
export function SessionEndedNotice({ manager }: { manager: AuthProviderManager }) {
  const { session } = useAuthContext();
  const current = useSyncExternalStore(manager.subscribe, () => manager.getSession());
  if (session.status !== "authenticated" || current.status !== "anonymous") return null;

  return (
    <StudioAlert tone="warning">
      Your session has ended. Sign in again to continue. Changes that you didn't save will be lost.{" "}
      {/* Not the login of the auth context: that one replaces the screens before the browser can ask about unsaved changes. */}
      <StudioButton size="sm" variant="primary" onClick={() => void manager.login()}>Sign in</StudioButton>
    </StudioAlert>
  );
}
