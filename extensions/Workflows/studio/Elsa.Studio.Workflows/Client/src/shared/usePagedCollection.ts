import { useState } from "react";
import { keepPreviousData, useInfiniteQuery } from "@tanstack/react-query";
import { StudioHttpError } from "@elsa-workflows/studio-sdk";

/** Reads a list that the server returns in parts, in the shape that `StudioCollectionPage` takes. */
export function usePagedCollection<Part extends { items: { id: string }[]; next?: string | null }>(
  key: readonly string[],
  load: (cursor: string | undefined, signal: AbortSignal) => Promise<Part>
) {
  type Item = Part["items"][number];
  // Another visit, perhaps by another user, must not see what this one loaded.
  const [visit] = useState(() => crypto.randomUUID());
  const query = useInfiniteQuery({
    queryKey: [...key, visit],
    initialPageParam: undefined as string | undefined,
    queryFn: ({ pageParam, signal }) => load(pageParam, signal),
    getNextPageParam: page => page.next || undefined,
    placeholderData: keepPreviousData,
    retry: false
  });
  const { error } = query;
  const denied = error instanceof StudioHttpError && (error.status === 401 || error.status === 403);
  const pages = denied ? [] : query.data?.pages ?? [];
  return {
    pages,
    // An item created or deleted meanwhile shifts the parts, which can return an item twice.
    items: [...new Map(pages.flatMap<Item>(page => page.items).map(item => [item.id, item])).values()],
    loading: query.isFetching && !query.isFetchingNextPage,
    error: denied ? "You don't have permission to view this list." : error?.message,
    onRefresh: async () => { await query.refetch(); },
    paging: { loadingMore: query.isFetchingNextPage, onLoadMore: query.hasNextPage ? () => void query.fetchNextPage() : undefined }
  };
}
