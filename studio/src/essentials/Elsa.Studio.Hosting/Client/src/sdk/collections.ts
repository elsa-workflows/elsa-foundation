import { useState } from "react";
import { keepPreviousData, useInfiniteQuery } from "@tanstack/react-query";
import { StudioHttpError } from "./index";

/**
 * Puts a failed list query in words. Once the server denies the list, `denied` stays true until a later load succeeds:
 * another failure must not bring back what the page loaded before.
 */
export function useStudioListError({ error, errorUpdatedAt, dataUpdatedAt }: { error: Error | null; errorUpdatedAt: number; dataUpdatedAt: number }) {
  const [deniedAt, setDeniedAt] = useState(0);
  const refused = error instanceof StudioHttpError && (error.status === 401 || error.status === 403);
  if (refused && deniedAt !== errorUpdatedAt) setDeniedAt(errorUpdatedAt);
  return { denied: refused || deniedAt > dataUpdatedAt, message: refused ? "You don't have permission to view this list." : error?.message };
}

/**
 * Reads a list that the server returns in parts, and returns the props that `StudioCollectionPage` takes for it.
 * Put everything that selects items, such as the search, in the key. A refresh reloads every part already loaded.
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
    placeholderData: keepPreviousData,
    // Coming back to the page or to a view shows every part that was loaded before while it reloads.
    staleTime: 0,
    retry: false
  });
  const { denied, message } = useStudioListError(query);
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
