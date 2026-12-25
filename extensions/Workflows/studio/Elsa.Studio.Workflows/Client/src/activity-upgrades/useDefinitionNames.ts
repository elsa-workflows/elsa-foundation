import { useQueries } from "@tanstack/react-query";
import type { StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import { activityDesignKeys, getActivityDefinition } from "../activity-definitions/activityDesignApi";
import { isActivityDefinitionEnumValue } from "../activity-definitions/activityDefinitionTypes";
import { compareVersions } from "../shared/semver";
import { getDefinition } from "../workflow-model/workflowDesignApi";

interface DefinitionReference {
  /** Such as `ActivityDraft` or `WorkflowVersion`. */
  kind: string;
  definitionId: string;
}

export interface DefinitionName {
  name: string;
  /** Set for an activity that comes from an installed package, which Studio can't change. */
  readOnly: boolean;
  /** Set for a workflow that someone is working on. */
  hasDraft: boolean;
  newestVersionId?: string;
}

/** The plans and usages of the server only have ids. This looks up the names of what they refer to. */
export function useDefinitionNames(context: StudioEndpointContext, references: DefinitionReference[]): Map<string, DefinitionName> {
  const distinct = [...new Map(references.map(reference => [reference.definitionId, reference])).values()];
  return useQueries({
    queries: distinct.map(({ kind, definitionId }) => ({
      queryKey: [...activityDesignKeys.definition(definitionId), "upgrade-name", kind.startsWith("Workflow")],
      queryFn: async ({ signal }: { signal: AbortSignal }): Promise<DefinitionName> => {
        if (kind.startsWith("Workflow")) {
          const workflow = await getDefinition(context, definitionId, signal);
          const [newest] = [...workflow.versions].sort((left, right) => compareVersions(right.version, left.version));
          return { name: workflow.definition.name, readOnly: false, hasDraft: Boolean(workflow.draft), newestVersionId: newest?.id };
        }
        const { definition } = await getActivityDefinition(context, definitionId, signal);
        return { name: definition.displayName, readOnly: !isActivityDefinitionEnumValue(definition.contentAuthority.kind, "Design"), hasDraft: false };
      },
      // Whether there is a draft decides what the user can choose.
      refetchOnMount: "always" as const
    })),
    combine: results => new Map(results.flatMap((result, index) => result.data ? [[distinct[index].definitionId, result.data] as const] : []))
  });
}
