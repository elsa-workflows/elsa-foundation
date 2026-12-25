import { StudioHttpError } from "@elsa-workflows/studio-sdk";

/** Puts a failed list load in words. After a denied one, the page must not keep showing what it loaded before. */
export function describeListError(error: Error | null) {
  const denied = error instanceof StudioHttpError && (error.status === 401 || error.status === 403);
  return { denied, message: denied ? "You don't have permission to view this list." : error?.message };
}
