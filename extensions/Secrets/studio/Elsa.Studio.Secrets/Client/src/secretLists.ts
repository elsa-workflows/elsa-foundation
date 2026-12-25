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
  const change = (name: string, apply: (secret: SecretMetadata) => SecretMetadata[]) =>
    client.setQueriesData<InfiniteData<ListSecretsResponse>>({ queryKey }, data => {
      if (!data) return data;
      const items = data.pages.map(page => page.items.flatMap(item => item.name === name ? apply(item) : item));
      const removed = data.pages.flatMap(page => page.items).length - items.flat().length;
      return { ...data, pages: data.pages.map((page, index) => ({ ...page, items: items[index], totalCount: page.totalCount - removed })) };
    });
  return {
    replace: (secret: SecretMetadata) => change(secret.name, () => [secret]),
    remove: (name: string) => change(name, () => []),
    refresh: () => client.invalidateQueries({ queryKey })
  };
}
