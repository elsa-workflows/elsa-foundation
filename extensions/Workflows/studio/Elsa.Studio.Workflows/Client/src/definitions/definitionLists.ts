import { useQueryClient, type InfiniteData } from "@tanstack/react-query";
import type { StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import type { WorkflowDefinitionSummary } from "../workflow-model/workflowTypes";

export type DefinitionListView = "all" | "favorites" | "deleted";

export interface DefinitionListPage {
  items: WorkflowDefinitionSummary[];
  next?: string | null;
  totalCount?: number;
}

/** The start of the query key of every list of workflow definitions. The view comes next. */
export const definitionListKey = (context: StudioEndpointContext) => ["workflow-definitions", context.baseUrl];

/** Brings a change into every list of workflow definitions that Studio keeps, also those of other views and folders. */
export function useDefinitionLists(context: StudioEndpointContext) {
  const client = useQueryClient();
  const queryKey = definitionListKey(context);
  return {
    /** Takes workflows out of the Recycle bin or out of the other lists. The refresh after an action can be slow or fail, and must not leave them on screen. */
    remove: (ids: readonly string[], from: "recycle-bin" | "active") => client.setQueriesData<InfiniteData<DefinitionListPage>>(
      { queryKey, predicate: query => (query.queryKey[queryKey.length] === "deleted") === (from === "recycle-bin") },
      data => {
        if (!data) return data;
        const left = new Set(data.pages.flatMap(page => page.items).map(item => item.id).filter(id => ids.includes(id)));
        return { ...data, pages: data.pages.map(page => ({
          ...page, items: page.items.filter(item => !left.has(item.id)), totalCount: page.totalCount === undefined ? undefined : page.totalCount - left.size
        })) };
      }),
    refresh: async () => {
      // A first load that is still running may have read the state from before the change, and would not start again.
      await client.cancelQueries({ queryKey });
      await client.invalidateQueries({ queryKey });
    }
  };
}
