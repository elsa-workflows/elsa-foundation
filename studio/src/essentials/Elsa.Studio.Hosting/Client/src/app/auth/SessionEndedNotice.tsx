import React, { useState, useSyncExternalStore } from "react";
import { StudioAlert, StudioButton } from "@elsa-workflows/studio-ui";
import { useAuthContext, type AuthProviderManager } from "@elsa-workflows/studio-sdk";

/**
 * Offers to sign in again when the server ended the session while Studio is open. The screens stay, because one of them
 * can hold unsaved work.
 * @param backendName The backend that has a sign-in of its own; left out for the sign-in of Studio itself.
 */
export function SessionEndedNotice({ manager, backendName }: { manager: AuthProviderManager; backendName?: string }) {
  const { session } = useAuthContext();
  const current = useSyncExternalStore(manager.subscribe, () => manager.getSession());
  const [failed, setFailed] = useState(false);
  if (session.status !== "authenticated" || current.status !== "anonymous") return null;

  // Not the login of the auth context: that one replaces the screens before the browser can ask about unsaved changes.
  const signIn = async () => {
    setFailed(false);
    try {
      await manager.login();
    } catch (error) {
      console.error("Signing in again failed.", error);
      setFailed(true);
    }
  };
  return (
    <StudioAlert tone={failed ? "danger" : "warning"}>
      {failed
        ? "Unable to sign in. The authentication service may be unavailable. Check the backend, then try again."
        : `Your session${backendName ? ` on ${backendName}` : ""} has ended. Copy any unsaved changes, then sign in again.`}{" "}
      <StudioButton variant="primary" onClick={() => void signIn()}>Sign in</StudioButton>
    </StudioAlert>
  );
}
