import { useEffect } from "react";
import { useInfiniteQuery, useQueryClient, type QueryKey } from "@tanstack/react-query";
import { StudioHttpError } from "./index";

/**
 * Puts a failed list query in words. Once the server denies the list, everything it returned before is forgotten,
 * also what other views and pages keep: another failure or a return to the page must not bring it back.
 */
export function useStudioListError(queryKey: QueryKey, error: Error | null) {
  const client = useQueryClient();
  const denied = error instanceof StudioHttpError && (error.status === 401 || error.status === 403);
  useEffect(() => {
    if (!denied) return;
    // Reset as well as removed: a mounted list can still hold the query of the view before, to show it while the next one loads.
    for (const query of client.getQueryCache().findAll({ type: "inactive" })) query.reset();
    client.removeQueries({ type: "inactive" });
    client.getQueryCache().find({ queryKey })?.setState({ data: undefined, dataUpdatedAt: 0 });
  }, [error]);
  return { denied, message: denied ? "You don't have permission to view this list." : error?.message };
}

/**
 * Reads a list that the server returns in parts, and returns the props that `StudioCollectionPage` takes for it.
 * Put everything that selects items in the key, the search and filters together as its last part. While a new last
 * part loads, the items stay. A change before it, such as another folder or view, is another list and starts empty.
 * A refresh reloads every part already loaded.
 * `pages` are the server's answers, for what they tell beside the items.
 */
export function useStudioPagedCollection<Page extends { items: { id: string }[]; next?: string | null }>(
  key: readonly string[],
  load: (cursor: string | undefined, signal: AbortSignal) => Promise<Page>
) {
  type Item = Page["items"][number];
  const query = useInfiniteQuery({
    queryKey: key,
    initialPageParam: undefined as string | undefined,
    queryFn: ({ pageParam, signal }) => load(pageParam, signal),
    getNextPageParam: page => page.next || undefined,
    placeholderData: (previous, query) => query && isSameList(query.queryKey, key) ? previous : undefined,
    // Coming back to the page or to a view shows every part that was loaded before while it reloads.
    staleTime: 0,
    retry: false
  });
  const { denied, message } = useStudioListError(key, query.error);
  const pages = denied ? [] : query.data?.pages ?? [];
  return {
    pages,
    // An item created or deleted meanwhile shifts the parts, which can return an item twice.
    items: [...new Map(pages.flatMap<Item>(page => page.items).map(item => [item.id, item])).values()],
    loading: query.isFetching && !query.isFetchingNextPage,
    error: message,
    onRefresh: async () => { await query.refetch(); },
    paging: { loadingMore: query.isFetchingNextPage, onLoadMore: pages.at(-1)?.next ? () => void query.fetchNextPage() : undefined }
  };
}

function isSameList(previous: readonly string[], key: readonly string[]) {
  return previous.slice(0, -1).join("\n") === key.slice(0, -1).join("\n");
}
