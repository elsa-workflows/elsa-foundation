import { useState } from "react";
import { StudioHttpError } from "@elsa-workflows/studio-sdk";

/**
 * Puts a failed list load in words. Once the server denies the list, `denied` stays true until a later load succeeds:
 * another failure must not bring back what the page loaded before.
 */
export function useListError({ error, errorUpdatedAt, dataUpdatedAt }: { error: Error | null; errorUpdatedAt: number; dataUpdatedAt: number }) {
  const [deniedAt, setDeniedAt] = useState(0);
  const refused = error instanceof StudioHttpError && (error.status === 401 || error.status === 403);
  if (refused && deniedAt !== errorUpdatedAt) setDeniedAt(errorUpdatedAt);
  return { denied: refused || deniedAt > dataUpdatedAt, message: refused ? "You don't have permission to view this list." : error?.message };
}
