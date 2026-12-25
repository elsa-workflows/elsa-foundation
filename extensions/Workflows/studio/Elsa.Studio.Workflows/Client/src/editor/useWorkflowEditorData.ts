import type { WorkflowEditorDocumentAdapter } from "./WorkflowEditorDocumentAdapter";
import { useCallback, useEffect, useRef, useState } from "react";
import type { StudioActivityDescriptor, StudioEndpointContext, StudioExpressionDescriptor } from "@elsa-workflows/studio-sdk";
import type { ActivityAvailabilityDiagnostics, ActivityCatalogItem, WorkflowDefinitionDetails, WorkflowDraft } from "../workflow-model/workflowTypes";
import { getDefinition, getWorkflowDefinitionVersion } from "../workflow-model/workflowDesignApi";
import { isPublishingActivation, listPublicationSlots } from "../publishing/publishingApi";
import { listActivities, listRecommendedActivityDefinitions } from "../activity-definitions/activityDesignApi";
import { ApiCapabilityUnavailableError } from "../shared/capabilities";
import type { RecommendedActivityDefinition } from "../activity-definitions/activityDefinitionTypes";
import { listExpressionDescriptors } from "../expressions/expressionsApi";
import { observeReusableActivity } from "../runs/activities/reusableActivityObservability";
import { isIntrinsicCatalogItem } from "../workflow-model/intrinsicActivities";
import type { WorkflowErrorInput } from "./editorTypes";
import { describeWorkflowError } from "./editorHelpers";

interface WorkflowEditorDataParams {
  context: StudioEndpointContext;
  definitionId: string;
  documentAdapter?: WorkflowEditorDocumentAdapter;
  // Re-seed undo history and load the draft into the document reducer for a freshly fetched definition.
  resetHistory(draft: WorkflowDraft | null): void;
  loadDraft(draft: WorkflowDraft | null): void;
  // Seed the persistence baseline so a just-loaded draft doesn't immediately autosave.
  markSaved(draft: WorkflowDraft | null): void;
  setError(value: WorkflowErrorInput): void;
}

export type WorkflowPublicationStatus =
  | { status: "loading" }
  | { status: "unavailable"; reason: string }
  | { status: "empty" }
  | { status: "active"; slots: { slotName: string; version: string | null }[] };

// Loads (and reloads, after a promote) everything the editor renders around the draft: the definition
// details, the normalized authoring catalog, and expression metadata. Activity descriptors and
// availability are projected from that one catalog response. The draft itself
// is handed to the document reducer via loadDraft; the rest is returned as local state.
export function useWorkflowEditorData({ context, definitionId, documentAdapter, resetHistory, loadDraft, markSaved, setError }: WorkflowEditorDataParams) {
  const [details, setDetails] = useState<WorkflowDefinitionDetails | null>(null);
  const [catalog, setCatalog] = useState<ActivityCatalogItem[]>([]);
  const [paletteCatalog, setPaletteCatalog] = useState<ActivityCatalogItem[]>([]);
  const [recommendedDefinitions, setRecommendedDefinitions] = useState<RecommendedActivityDefinition[]>([]);
  const [activityDescriptors, setActivityDescriptors] = useState<StudioActivityDescriptor[]>([]);
  const [availabilityDiagnostics, setAvailabilityDiagnostics] = useState<ActivityAvailabilityDiagnostics | null>(null);
  const [expressionDescriptorState, setExpressionDescriptorState] = useState<{
    context: StudioEndpointContext;
    definitionId: string;
    descriptors: StudioExpressionDescriptor[];
    status: "loading" | "ready" | "failed";
  }>({ context, definitionId, descriptors: [], status: "loading" });
  const expressionRequestGeneration = useRef(0);
  const [descriptorStatus, setDescriptorStatus] = useState<"loading" | "ready" | "failed">("loading");
  const [publicationState, setPublicationState] = useState<{
    context: StudioEndpointContext;
    definitionId: string;
    value: WorkflowPublicationStatus;
  }>({ context, definitionId, value: { status: "loading" } });
  const publicationRequestGeneration = useRef(0);
  const publicationAuthority = useRef({ context, definitionId });
  publicationAuthority.current = { context, definitionId };

  const reloadExpressionDescriptors = useCallback(async () => {
    const generation = ++expressionRequestGeneration.current;
    setExpressionDescriptorState(previous => {
      const sameAuthority = previous.context === context && previous.definitionId === definitionId;
      return {
        context,
        definitionId,
        descriptors: sameAuthority ? previous.descriptors : [],
        status: "loading"
      };
    });
    try {
      const descriptors = await listExpressionDescriptors(context);
      if (generation !== expressionRequestGeneration.current) return;
      setExpressionDescriptorState({ context, definitionId, descriptors, status: "ready" });
    } catch {
      if (generation !== expressionRequestGeneration.current) return;
      setExpressionDescriptorState(previous => ({
        context,
        definitionId,
        descriptors: previous.context === context && previous.definitionId === definitionId ? previous.descriptors : [],
        status: "failed"
      }));
    }
  }, [context, definitionId]);

  const applyCatalog = useCallback((nextActivities: ActivityCatalogItem[], nextRecommendedDefinitions: RecommendedActivityDefinition[] | null) => {
    const recommendedDefinitions = nextRecommendedDefinitions ?? [];
    const activities = decorateReusableCatalog(nextActivities, recommendedDefinitions);
    setCatalog(activities);
    setRecommendedDefinitions(recommendedDefinitions);
    const nextPaletteCatalog = nextRecommendedDefinitions == null
      ? activities
      : projectRecommendedPalette(activities, recommendedDefinitions);
    setPaletteCatalog(nextPaletteCatalog);
    observeReusableActivity({
      event: "picker-load",
      surface: "workflow-designer",
      outcome: nextPaletteCatalog.length > 0 ? "ready" : "empty"
    });
    setActivityDescriptors(activities.map(toActivityDescriptor));
    setAvailabilityDiagnostics(null);
    setDescriptorStatus("ready");
  }, []);

  const reloadPublicationStatus = useCallback(async () => {
    const ownsRequest = () => publicationAuthority.current.context === context
      && publicationAuthority.current.definitionId === definitionId;
    if (!ownsRequest()) return;
    const generation = ++publicationRequestGeneration.current;
    const update = (value: WorkflowPublicationStatus) => {
      if (ownsRequest() && generation === publicationRequestGeneration.current) {
        setPublicationState({ context, definitionId, value });
      }
    };
    update({ status: "loading" });

    try {
      const slotsView = await listPublicationSlots(context, definitionId);
      if (!slotsView.available) {
        update({ status: "unavailable", reason: slotsView.reason });
        return;
      }

      const activeSlots = slotsView.slots.filter(isPublishingActivation);
      if (!activeSlots.length) {
        update({ status: "empty" });
        return;
      }

      const versions = new Map<string, Promise<string | null>>();
      const slots = await Promise.all(activeSlots.map(async slot => {
        const publication = slot.publication;
        if (!publication || publication.publicationId !== slot.activeActivationId
            || publication.definitionId !== definitionId || publication.slotName !== slot.slotName) {
          throw new Error(`The active publication in ${slot.slotName} could not be verified.`);
        }
        let version = versions.get(publication.versionId);
        if (!version) {
          version = getWorkflowDefinitionVersion(context, publication.versionId)
            .then(details => details.version)
            .catch(() => null);
          versions.set(publication.versionId, version);
        }
        return { slotName: slot.slotName, version: await version };
      }));
      update({ status: "active", slots });
    } catch (error) {
      update({ status: "unavailable", reason: error instanceof Error ? error.message : String(error) });
    }
  }, [context, definitionId]);

  const reload = useCallback(async (options?: { shouldLoadDraft(): boolean }) => {
    setError("");
    if (!documentAdapter) void reloadPublicationStatus();
    const [nextDetails, nextCatalog, nextRecommendedDefinitions] = await Promise.all([
      (documentAdapter?.load ?? getDefinition)(context, definitionId),
      listActivities(context),
      listRecommendedActivityDefinitions(context).catch(error => {
        // A backend that doesn't advertise the relation has no recommendation concept at all
        // (null, versus a supported listing that returned nothing): the palette then degrades to
        // the full activity catalog instead of blocking the editor or rendering empty.
        if (error instanceof ApiCapabilityUnavailableError) return null;
        observeReusableActivity({
          event: "picker-load",
          surface: "workflow-designer",
          outcome: "failed"
        });
        throw error;
      }),
      reloadExpressionDescriptors()
    ]);
    const nextDraft = nextDetails.draft ?? null;
    setDetails(nextDetails);
    // Publication can finish while the author continues editing. Check after the requests settle,
    // immediately before replacing the live draft and its undo/persistence baselines.
    if (!options || options.shouldLoadDraft()) {
      markSaved(nextDraft);
      resetHistory(nextDraft);
      loadDraft(nextDraft);
    }
    applyCatalog(nextCatalog.activities ?? [], nextRecommendedDefinitions);
  }, [context, definitionId, documentAdapter, resetHistory, loadDraft, markSaved, reloadExpressionDescriptors, setError, applyCatalog, reloadPublicationStatus]);

  // Reloads only the activity catalog, e.g. after a reusable activity was published from this editor. The live
  // draft, its undo history and its save baseline are left as they are.
  const refreshCatalog = useCallback(async () => {
    const [nextCatalog, nextRecommendedDefinitions] = await Promise.all([
      listActivities(context),
      listRecommendedActivityDefinitions(context).catch(error => {
        if (error instanceof ApiCapabilityUnavailableError) return null;
        throw error;
      })
    ]);
    applyCatalog(nextCatalog.activities ?? [], nextRecommendedDefinitions);
  }, [context, applyCatalog]);

  // A background workspace tab tears its effects down and mounts them again when it returns. Load once
  // per reload identity (definition, backend, adapter): a re-mount for the same one keeps the live
  // draft, its undo history and any unsaved edits instead of replacing them with the server copy.
  const loadedReload = useRef<typeof reload | null>(null);
  useEffect(() => {
    if (loadedReload.current === reload) {
      // An operator may have changed an activation while this editor was in the background.
      if (!documentAdapter) void reloadPublicationStatus();
      return;
    }
    loadedReload.current = reload;
    void reload().catch(e => setError(describeWorkflowError(e, "Could not load the workflow editor.")));
  }, [documentAdapter, reload, reloadPublicationStatus, setError]);

  const expressionStateMatchesAuthority = expressionDescriptorState.context === context
    && expressionDescriptorState.definitionId === definitionId;
  const publicationStateMatchesAuthority = publicationState.context === context
    && publicationState.definitionId === definitionId;

  return {
    details,
    setDetails,
    refreshCatalog,
    publicationStatus: publicationStateMatchesAuthority ? publicationState.value : { status: "loading" as const },
    reloadPublicationStatus,
    catalog,
    paletteCatalog,
    recommendedDefinitions,
    activityDescriptors,
    availabilityDiagnostics,
    expressionDescriptors: expressionStateMatchesAuthority ? expressionDescriptorState.descriptors : [],
    expressionDescriptorStatus: expressionStateMatchesAuthority ? expressionDescriptorState.status : "loading",
    descriptorStatus,
    reload,
    reloadExpressionDescriptors
  };
}

export function projectRecommendedPalette(
  catalog: ActivityCatalogItem[],
  recommendations: RecommendedActivityDefinition[]
): ActivityCatalogItem[] {
  const catalogByVersion = new Map(catalog.map(activity => [activity.activityVersionId, activity]));
  const projected = recommendations.reduce<ActivityCatalogItem[]>((result, recommendation) => {
    if (!recommendation.isAvailable) return result;
    const activity = catalogByVersion.get(recommendation.versionId);
    if (!activity || activity.activityTypeKey !== recommendation.activityTypeKey) return result;
    result.push({
      ...activity,
      activityDefinitionId: recommendation.definitionId,
      activityDefinitionVersionId: recommendation.versionId,
      activityDefinitionVersion: recommendation.version
    });
    return result;
  }, []);

  // Built-in engine intrinsics (Set Variable / Set Output, foundation #929) are code-owned and always
  // addable: they have no persisted catalog row, so the recommendation listing never references them and
  // the projection above would silently drop them from the palette. Re-append any intrinsic the projection
  // omitted, preserving catalog order, so the recommendation-advertising path shows them just like the
  // full-catalog fallback path does.
  const projectedVersions = new Set(projected.map(activity => activity.activityVersionId));
  for (const activity of catalog) {
    if (isIntrinsicCatalogItem(activity) && !projectedVersions.has(activity.activityVersionId)) {
      projected.push(activity);
    }
  }

  return projected;
}

export function decorateReusableCatalog(
  catalog: ActivityCatalogItem[],
  recommendations: RecommendedActivityDefinition[]
): ActivityCatalogItem[] {
  const recommendationByType = new Map(recommendations.map(recommendation => [recommendation.activityTypeKey, recommendation]));
  return catalog.map(activity => {
    const recommendation = recommendationByType.get(activity.activityTypeKey);
    return recommendation ? {
      ...activity,
      activityDefinitionId: recommendation.definitionId,
      activityDefinitionVersionId: activity.activityVersionId,
      activityDefinitionVersion: activity.version
    } : activity;
  });
}

export function toActivityDescriptor(activity: ActivityCatalogItem): StudioActivityDescriptor {
  const name = activity.activityTypeKey.split(".").at(-1) ?? activity.activityTypeKey;
  const numericVersion = Number(activity.version);
  return {
    typeName: activity.activityTypeKey,
    name,
    version: Number.isFinite(numericVersion) ? numericVersion : undefined,
    category: activity.category,
    displayName: activity.displayName,
    description: activity.description,
    kind: activity.executionType as StudioActivityDescriptor["kind"],
    inputs: activity.inputs as StudioActivityDescriptor["inputs"],
    outputs: activity.outputs as StudioActivityDescriptor["outputs"],
    ports: (activity.ports ?? []) as StudioActivityDescriptor["ports"],
    isContainer: Boolean(activity.containerStructure),
    isBrowsable: activity.available !== false,
    ...readWorkflowStateCapability(activity),
    ...(readAccessesUndeclaredVariables(activity) ? { accessesUndeclaredVariables: true } : {}),
    ...(readDeclaresAccessesUndeclaredVariables(activity) ? { declaresAccessesUndeclaredVariables: true } : {})
  };
}

// The descriptor flag, or the `elsa.variable-access` design facet that carries the same marker (spec 1231 FR-026).
function readAccessesUndeclaredVariables(activity: ActivityCatalogItem) {
  if (activity.accessesUndeclaredVariables === true) return true;
  return (activity.designFacets ?? []).some(facet => {
    if (!facet || typeof facet !== "object") return false;
    const { kind, payload } = facet as { kind?: unknown; payload?: unknown };
    return kind === "elsa.variable-access" && !!payload && typeof payload === "object" &&
      (payload as { accessesUndeclaredVariables?: unknown }).accessesUndeclaredVariables === true;
  });
}

function readDeclaresAccessesUndeclaredVariables(activity: ActivityCatalogItem) {
  return (activity.designFacets ?? []).some(facet => {
    if (!facet || typeof facet !== "object") return false;
    const { kind, payload } = facet as { kind?: unknown; payload?: unknown };
    if (kind !== "elsa.variable-access" || !payload || typeof payload !== "object") return false;
    const access = payload as { accessesUndeclaredVariables?: unknown; declared?: unknown };
    return access.accessesUndeclaredVariables === true && access.declared === true;
  });
}

function readWorkflowStateCapability(activity: ActivityCatalogItem) {
  for (const value of activity.designFacets ?? []) {
    if (!value || typeof value !== "object") continue;
    const facet = value as { kind?: unknown; payload?: { declared?: unknown } };
    if (facet.kind === "elsa.workflow-state") return {
      accessesWorkflowState: true,
      declaresAccessesWorkflowState: facet.payload?.declared === true
    };
  }
  return {};
}
