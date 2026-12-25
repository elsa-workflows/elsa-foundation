import { useQueryClient, type InfiniteData } from "@tanstack/react-query";
import type { StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import type { ListSecretsResponse, SecretMetadata } from "./secretTypes";

/** The start of the query key of every list of secrets, whatever its search and filters. */
export const secretListKey = (context: StudioEndpointContext) => ["secrets", context.baseUrl];

/**
 * Brings a change into every list of secrets that Studio keeps, also those on other tabs.
 * The refresh after a change can be slow or fail, and must not leave the old state on screen.
 */
export function useSecretLists(context: StudioEndpointContext) {
  const client = useQueryClient();
  const queryKey = secretListKey(context);
  const change = (apply: (page: ListSecretsResponse, list: SecretMetadata[]) => ListSecretsResponse) =>
    client.setQueriesData<InfiniteData<ListSecretsResponse>>({ queryKey }, data => {
      const list = data?.pages.flatMap(page => page.items) ?? [];
      return data && { ...data, pages: data.pages.map(page => apply(page, list)) };
    });
  return {
    replace: (secret: SecretMetadata) => change(page => ({ ...page, items: page.items.map(item => item.name === secret.name ? secret : item) })),
    remove: (name: string) => change((page, list) => ({
      ...page,
      items: page.items.filter(item => item.name !== name),
      // Two pages can hold the same secret after another change shifted their boundaries; it still counts once.
      totalCount: page.totalCount - (list.some(item => item.name === name) ? 1 : 0)
    })),
    refresh: async () => {
      // A first load that is still running may have read the state from before the change, and would not start again.
      await client.cancelQueries({ queryKey });
      await client.invalidateQueries({ queryKey });
    }
  };
}
