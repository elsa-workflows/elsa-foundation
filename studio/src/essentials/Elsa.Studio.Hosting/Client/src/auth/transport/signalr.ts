import type { AuthProviderManager } from "../types";

export interface SignalRAccessTokenOptions {
  anonymousToken?: string;
  fallbackAccessTokenFactory?: () => string | Promise<string>;
}

/**
 * Refreshes the session for each token. A connection can't report that the server refused its token, so it would
 * reconnect with the same refused one.
 */
export function createSignalRAccessTokenFactory(
  auth: Pick<AuthProviderManager, "getAccessToken" | "refresh">,
  options: SignalRAccessTokenOptions = {}
) {
  return async () => {
    await auth.refresh();
    return await auth.getAccessToken()
      ?? await options.fallbackAccessTokenFactory?.()
      ?? options.anonymousToken
      ?? "";
  };
}

export function withAuthenticatedSignalROptions<TOptions extends Record<string, unknown>>(
  options: TOptions,
  auth: Pick<AuthProviderManager, "getAccessToken" | "refresh">
): TOptions & { accessTokenFactory: () => Promise<string> } {
  const fallbackAccessTokenFactory = isAccessTokenFactory(options.accessTokenFactory)
    ? options.accessTokenFactory.bind(options)
    : undefined;

  return {
    ...options,
    accessTokenFactory: createSignalRAccessTokenFactory(auth, { fallbackAccessTokenFactory })
  };
}

function isAccessTokenFactory(value: unknown): value is () => string | Promise<string> {
  return typeof value === "function";
}
