import { Suspense, useCallback, useEffect, useMemo, useRef, useState } from "react";
import { flushSync } from "react-dom";
import { useQuery, useQueryClient } from "@tanstack/react-query";
import { AlertTriangle, ArrowRightLeft, Copy, Files, History, Info, Pencil, Play, Workflow } from "lucide-react";
import {
  copyText, StatusChip, StudioAlert, StudioButton, StudioEditorPage, StudioResultState, StudioShellBreadcrumbs,
  type OverflowMenuItem, type StudioEditorIssue, type StudioEditorSaveState
} from "@elsa-workflows/studio-ui";
import {
  authSessionStartedEvent,
  authSessionEndedEvent,
  formatStudioDate,
  lazyComponent,
  preloadWhenIdle,
  StudioHttpError,
  useMay,
  useStudioTimeZone,
  useStudioUnsavedChanges,
  useStudioWorkspaceTitle,
  useStudioWorkspaceRetainedEffect,
  useStudioWorkspaceWhenActive,
  type StudioActivityDefinitionImplementationEditorContribution,
  type StudioActivityDefinitionImplementationState,
  type StudioActivityDefinitionRecoverySettings,
  type StudioActivityDiagnostic,
  type StudioActivityDiagnosticFocusResult,
  type StudioActivityPropertyEditorContribution,
  type StudioEndpointContext,
  type StudioExpressionEditorContribution,
  type StudioRuntimeIdentity,
  type StudioWorkflowDesignerPanelContribution,
  type StudioWorkflowRunInputEditorContribution
} from "@elsa-workflows/studio-sdk";
import { codeActivityProviderKey, type ActivityDefinitionDraftView, type ActivityDefinitionVersionView, type ActivityDefinitionWorkspaceContribution } from "./activityDefinitionTypes";
import { activityDesignKeys, createActivityDefinitionDraft, createActivityDefinitionConflictCopy, getActivityDefinition, getActivityDefinitionDraft, getActivityDefinitionVersion, replaceActivityDefinitionDraft, useActivityAuthoringCapabilities, useActivityContractExpressionDescriptors, useActivityDefinition, useFullActivityDefinitionDraft, useFullActivityDefinitionVersion, useWorkflowActivities, validateActivityDefinitionDraft } from "./activityDesignApi";
import { validateActivityDefinitionCandidate, validateActivityDefinitionVersionCandidate } from "./activityDesignApi";
import { activityDiagnosticSeverity } from "./activityDiagnosticSeverity";
import {
  contractDiagnosticView, focusBoundaryMappingDiagnostic, focusContractDiagnostic, focusSettingControl, isBoundaryMappingPointer,
  hasDiagnosticPlace, isContractDiagnostic, unsupportedDiagnosticFocus, waitForNextFrame, waitForSettingTarget, type ContractView
} from "./activityDiagnosticFocus";
import { InputDrafts, InputDraftsProvider, useUnsavedInputErrors } from "../activity-properties/inputDrafts";
import { createValidationActivityLabels } from "../validation/validationActivityLabels";
import { UNSAVED_INPUT_TYPE } from "../validation/validationDiagnostics";
import { toEditorIssues } from "../validation/validationIssues";
import { ActivityImplementationHostContext, type ActivityImplementationView } from "./activityImplementationHost";
import { ActivityDraftNameDialog } from "./ActivityDraftNameDialog";
import { keepSettingFocus } from "./settingFocus";
import { getActivityGraphOutputSetters } from "./graph/activityGraphOutputSources";
import { activityGraphDocumentAdapter } from "./graph/activityGraphDocumentAdapter";
import { followContract } from "./graph/activityGraphBoundaryMappings";
import { createActivityDefinitionRecoveryStore } from "./activityDefinitionRecovery";
import { observeActivityDefinitions } from "./activityDefinitionObservability";
import type { ChangedReferenceKey } from "./contract/activityContractComparison";
import { ActivityDefinitionContractEditor, type ActivityDefinitionContractEditorHandle } from "./contract/ActivityDefinitionContractEditor";
import { ClrActivityDefinitionOverview, type ClrOverviewPort } from "./ClrActivityDefinitionOverview";
import { ActivityDefinitionPublicationReview, laterVersionEffect, type ActivityPublicationHandle } from "./ActivityDefinitionPublicationReview";
import { ActivityDefinitionContractProposalReview } from "./contract/ActivityDefinitionContractProposalReview";
import { draftMigrationChoices } from "./activityDefinitionDraftManagementShared";
import { ActivityDefinitionProviderMigrationDialog } from "./ActivityDefinitionDraftManagementDialogs";
import { ActivityDefinitionDraftCodeView, type ActivityDefinitionDraftCodeBufferState } from "./ActivityDefinitionDraftCodeView";
import type { PreparedActivityTestRunRevision } from "./ActivityDefinitionTestRunDialog";
import "../editor/editorFrame.css";
import "./activityDefinitionAuthoring.css";
import { NativeBlockAuthorityProvider, type NativeBlockAuthority } from "../blocks/nativeBlockAuthority";
import { capabilityIds, hasCapabilityLink } from "../shared/capabilities";
import { getDialogs } from "../shared/dialogs";
import { getNotifications, useNotificationGuard } from "../shared/notifications";
import { useUndoShortcuts } from "../editor/useUndoShortcuts";
import { useMayEditActivities } from "../shared/useMayManageActivities";
import { WorkflowLazyBoundary } from "../shared/WorkflowLazyBoundary";
import { workflowPermissions } from "../shared/workflowPermissions";
import { StudioLink, type StudioLinkTarget } from "../shared/StudioLink";
import type { ActivityPublicationOutcome } from "../publishing/publishingApi";
import { useSnapshotHistory } from "../editor/useSnapshotHistory";
import { describeWorkflowError } from "../editor/editorHelpers";
import type { WorkflowEditorError } from "../editor/editorTypes";

type SaveStatus = "saved" | "pending" | "saving" | "offline" | "conflict" | "failed";
type ActivityDefinitionAuthoringView = "designer" | "inputs" | "outputs" | "outcomes" | "variables" | "code";

const ActivityDefinitionTestRunDialog = lazyComponent(() => import("./ActivityDefinitionTestRunDialog").then(module => ({ default: module.ActivityDefinitionTestRunDialog })));
const ActivityGraphOutputValueEditor = lazyComponent(() => import("./graph/ActivityGraphOutputValueEditor").then(module => ({ default: module.ActivityGraphOutputValueEditor })));
const ActivityGraphVariablesEditor = lazyComponent(() => import("./graph/ActivityGraphImplementationEditor").then(module => ({ default: module.ActivityGraphVariablesEditor })));

type ManagementSection = "drafts" | "versions" | "overview" | "relationships";
const contractViewNames: Record<ContractView, string> = { inputs: "Inputs", outputs: "Outputs", outcomes: "Outcomes" };
type DraftSourceVersion = { definitionId: string; versionId: string; providerKey: string; schemaVersion: string };

export function ActivityDefinitionDraftEditor({ agentWorkspace = false, context, definitionId, draftId, versionId, allowStartEditing = false, readOnly: openedReadOnly = false, openPublicationReviewOnMount = false, onManage, onDraftStarted, activityEditors, propertyEditors = [], expressionEditors = [], graphAuthoringPanels = [], inputEditors = [], recoverySettings, identity, workspaceContribution, onNavigationGuardChange, backTo, onBack, onOpenDraft, onOpenVersion, onOpenStudioPath }: {
  agentWorkspace?: boolean;
  context: StudioEndpointContext;
  definitionId: string;
  draftId?: string;
  versionId?: string;
  allowStartEditing?: boolean;
  readOnly?: boolean;
  openPublicationReviewOnMount?: boolean;
  onManage?(section: ManagementSection): void;
  onDraftStarted?(draft: ActivityDefinitionDraftView): void;
  activityEditors: StudioActivityDefinitionImplementationEditorContribution[];
  propertyEditors?: StudioActivityPropertyEditorContribution[];
  expressionEditors?: StudioExpressionEditorContribution[];
  graphAuthoringPanels?: StudioWorkflowDesignerPanelContribution[];
  inputEditors?: StudioWorkflowRunInputEditorContribution[];
  recoverySettings?: StudioActivityDefinitionRecoverySettings;
  identity?: StudioRuntimeIdentity;
  workspaceContribution?: ActivityDefinitionWorkspaceContribution;
  onNavigationGuardChange(blocked: boolean): void;
  /** Where `onBack` leads, when that is not the list of definitions. */
  backTo?: StudioLinkTarget;
  onBack(force?: boolean): void;
  onOpenDraft(definitionId: string, draftId: string): void;
  onOpenVersion(definitionId: string, versionId: string): void;
  onOpenStudioPath(path: string): void;
}) {
  const mayEdit = useMayEditActivities();
  const readOnly = openedReadOnly || !mayEdit;
  const queryClient = useQueryClient();
  const [authorityRevision, setAuthorityRevision] = useState(0);
  useEffect(() => preloadWhenIdle(ActivityDefinitionTestRunDialog, ActivityGraphOutputValueEditor, ActivityGraphVariablesEditor), []);
  useEffect(() => {
    const changed = () => setAuthorityRevision(revision => revision + 1);
    window.addEventListener(authSessionStartedEvent, changed);
    window.addEventListener(authSessionEndedEvent, changed);
    return () => {
      window.removeEventListener(authSessionStartedEvent, changed);
      window.removeEventListener(authSessionEndedEvent, changed);
    };
  }, []);
  const scope = JSON.stringify([context.baseUrl, identity?.subject, identity?.tenantId, authorityRevision]);
  const [started, setStarted] = useState<{
    draft: ActivityDefinitionDraftView;
    version?: ActivityDefinitionVersionView;
    sourceVersionId?: string;
    pendingFromDraftId?: string;
    mountKey: string;
    scope: string;
  } | null>(null);
  const query = useFullActivityDefinitionDraft(context, draftId ?? null);
  const versionQuery = useQuery({
    queryKey: [...activityDesignKeys.fullDefinitionVersion(versionId ?? ""), scope],
    queryFn: ({ signal }) => getActivityDefinitionVersion(context, versionId!, signal),
    enabled: !draftId && Boolean(versionId),
    refetchOnMount: "always",
    refetchOnWindowFocus: false,
    refetchOnReconnect: false,
    retry: false
  });
  const definitionQuery = useActivityDefinition(context, definitionId);
  const ownClone = started?.scope === scope
    && started.draft.definitionId === definitionId
    && (
      draftId === started.draft.draftId
      || (Boolean(started.pendingFromDraftId) && draftId === started.pendingFromDraftId)
      || (!draftId && Boolean(started.sourceVersionId) && versionId === started.sourceVersionId)
    )
    ? started
    : null;
  if (started && !ownClone) setStarted(null);
  useEffect(() => {
    if (started?.pendingFromDraftId && draftId === started.draft.draftId) {
      setStarted(current => current && current.draft.draftId === draftId ? { ...current, pendingFromDraftId: undefined } : current);
    }
  }, [draftId, started]);
  // An editor that opened stays open: it can hold unsaved edits. Without this, returning to its workspace tab would close
  // it when the new read fails, or when the query cache dropped the document in the meantime.
  const documentKey = JSON.stringify([scope, definitionId, draftId, versionId]);
  const [opened, setOpened] = useState<{ documentKey: string; draft: ActivityDefinitionDraftView; version?: ActivityDefinitionVersionView } | null>(null);
  const shown = ownClone ?? (opened?.documentKey === documentKey ? opened : null);
  if (opened && shown !== opened) setOpened(null);
  const version = shown?.version ?? (!draftId ? versionQuery.data : undefined);
  const initialDraft = shown?.draft ?? (draftId ? query.data : version ? publishedEditorDocument(version) : undefined);
  // A draft can't be edited once it is published. The activity's latest version can: editing that starts a new draft.
  const openedPublishedDraft = !shown && Boolean(draftId) && query.data?.status.toLowerCase() === "published";
  // Read apart from the cached definition, which can date from before the publication.
  const publishedAs = useQuery({
    queryKey: [...activityDesignKeys.fullDefinitionDraft(draftId ?? ""), "published-as", scope],
    queryFn: async ({ signal }) => (await getActivityDefinition(context, definitionId, signal)).definition.headVersionId ?? null,
    enabled: openedPublishedDraft,
    gcTime: 0,
    refetchOnWindowFocus: false,
    refetchOnReconnect: false,
    retry: false
  });
  useEffect(() => {
    if (openedPublishedDraft && publishedAs.data) onOpenVersion(definitionId, publishedAs.data);
  }, [definitionId, openedPublishedDraft, publishedAs.data]);
  const loading = !shown && (openedPublishedDraft && (publishedAs.isPending || publishedAs.isFetching || Boolean(publishedAs.data)) || (draftId ? query.isPending || query.isFetching && !query.isFetchedAfterMount : versionQuery.isPending || versionQuery.isFetching && !versionQuery.isFetchedAfterMount));
  const failed = !shown && (draftId ? query.isError || openedPublishedDraft && publishedAs.isError : versionQuery.isError);

  if (loading || failed || !initialDraft || initialDraft.definitionId !== definitionId || version && version.versionId !== (shown?.version?.versionId ?? versionId)) return <StudioEditorPage
    title={definitionQuery.data?.definition.displayName?.trim() || "Activity"}
    subject="activity"
    breadcrumbs={<StudioShellBreadcrumbs items={[editorHome(backTo, workspaceContribution, agentWorkspace)]}
      renderLink={item => <StudioLink href={item.href} navigateToStudioPath={() => onBack()}>{item.label}</StudioLink>} />}
    loading={loading}
    error={loading ? null : `The server did not return this ${openedPublishedDraft ? "activity" : draftId ? "draft" : "version"}. It may have been removed, or you may not have access to it.`}
    onRetry={() => { void (openedPublishedDraft ? publishedAs.refetch() : draftId ? query.refetch() : versionQuery.refetch()); }}
  />;

  if (!shown) setOpened({ documentKey, draft: initialDraft, version });

  const designAuthoringAllowed = !definitionQuery.isError && definitionQuery.data?.definition.contentAuthority.kind.toLowerCase() === "design" && definitionQuery.data?.actions.some(action => action.action === "create-draft" && action.allowed) === true;
  const mountKey = ownClone?.mountKey ?? (!draftId ? `version:${version?.versionId}` : `draft:${draftId}`);
  return <LoadedActivityDefinitionDraftEditor agentWorkspace={agentWorkspace} key={`${scope}:${definitionId}:${mountKey}`} context={context} initialDraft={initialDraft} initialVersion={version} readOnly={readOnly} allowStartEditing={allowStartEditing && designAuthoringAllowed && !readOnly} openPublicationReviewOnMount={openPublicationReviewOnMount} onManage={onManage} onDraftStarted={(draft, sourceVersionId) => {
    queryClient.setQueryData(activityDesignKeys.fullDefinitionDraft(draft.draftId), draft);
    void queryClient.invalidateQueries({ queryKey: activityDesignKeys.definitionResources, refetchType: "inactive" });
    setStarted({
      draft,
      version: version && version.versionId === sourceVersionId ? version : undefined,
      sourceVersionId,
      pendingFromDraftId: draftId && draftId !== draft.draftId ? draftId : undefined,
      mountKey,
      scope
    });
    onDraftStarted?.(draft);
    onOpenDraft(definitionId, draft.draftId);
  }} blockAuthoringAllowed={designAuthoringAllowed} headVersion={definitionQuery.data?.lifecycle.head?.version} definitionDisplayName={definitionQuery.data?.definition.displayName?.trim() || version?.definition.displayName?.trim() || undefined} definitionLabel={definitionQuery.data?.definition.displayName?.trim() || version?.definition.displayName?.trim() || initialDraft.presentationLabel?.trim() || generatedDraftLabel(initialDraft)} activityEditors={activityEditors} propertyEditors={propertyEditors} expressionEditors={expressionEditors} graphAuthoringPanels={graphAuthoringPanels} inputEditors={inputEditors} recoverySettings={recoverySettings} identity={identity} workspaceContribution={workspaceContribution} onNavigationGuardChange={onNavigationGuardChange} backTo={backTo} onBack={onBack} onOpenDraft={onOpenDraft} onOpenStudioPath={onOpenStudioPath} />;
}

function LoadedActivityDefinitionDraftEditor({ agentWorkspace, context, initialDraft, initialVersion, allowStartEditing, readOnly, openPublicationReviewOnMount, onManage, onDraftStarted, blockAuthoringAllowed, headVersion, definitionDisplayName, definitionLabel, activityEditors, propertyEditors, expressionEditors, graphAuthoringPanels, inputEditors, recoverySettings, identity, workspaceContribution, onNavigationGuardChange, backTo, onBack, onOpenDraft, onOpenStudioPath }: {
  agentWorkspace: boolean;
  context: StudioEndpointContext;
  initialDraft: ActivityDefinitionDraftView;
  initialVersion?: ActivityDefinitionVersionView;
  allowStartEditing: boolean;
  readOnly: boolean;
  openPublicationReviewOnMount: boolean;
  onManage?(section: ManagementSection): void;
  onDraftStarted(draft: ActivityDefinitionDraftView, sourceVersionId: string): void;
  blockAuthoringAllowed: boolean;
  /** The latest published version of the activity. */
  headVersion?: string;
  definitionDisplayName?: string;
  definitionLabel: string;
  activityEditors: StudioActivityDefinitionImplementationEditorContribution[];
  propertyEditors: StudioActivityPropertyEditorContribution[];
  expressionEditors: StudioExpressionEditorContribution[];
  graphAuthoringPanels: StudioWorkflowDesignerPanelContribution[];
  inputEditors: StudioWorkflowRunInputEditorContribution[];
  recoverySettings?: StudioActivityDefinitionRecoverySettings;
  identity?: StudioRuntimeIdentity;
  workspaceContribution?: ActivityDefinitionWorkspaceContribution;
  onNavigationGuardChange(blocked: boolean): void;
  /** Where `onBack` leads, when that is not the list of definitions. */
  backTo?: StudioLinkTarget;
  onBack(force?: boolean): void;
  onOpenDraft(definitionId: string, draftId: string): void;
  onOpenStudioPath(path: string): void;
}) {
  useStudioTimeZone();
  // Publishing and test runs are separate from editing on the server too.
  const may = useMay();
  const mayPublish = may(workflowPermissions.publish);
  const queryClient = useQueryClient();
  const initialDraftIsActive = isActiveDraft(initialDraft.status);
  const [draft, setDraft] = useState(initialDraft);
  const [publishedVersion, setPublishedVersion] = useState(initialVersion && !initialDraftIsActive ? initialVersion.version : null);
  const [publishedRunSource, setPublishedRunSource] = useState<Pick<ActivityDefinitionVersionView, "versionId" | "version" | "publishedAt"> | null>(null);
  const [publishedBaselineContract, setPublishedBaselineContract] = useState<ActivityDefinitionDraftView["contract"] | null>(null);
  const sourceVersionRef = useRef<DraftSourceVersion | null>(
    initialDraft.draftId || !initialVersion
      ? null
      : {
          definitionId: initialVersion.definition.definitionId,
          versionId: initialVersion.versionId,
          providerKey: initialVersion.provider.providerKey,
          schemaVersion: initialVersion.provider.schemaVersion
        }
  );
  const effectiveAllowStartEditing = allowStartEditing || (Boolean(publishedRunSource) && blockAuthoringAllowed && !readOnly);
  const startAllowedRef = useRef(effectiveAllowStartEditing);
  startAllowedRef.current = effectiveAllowStartEditing;
  const readOnlyRef = useRef(readOnly);
  readOnlyRef.current = readOnly;
  const startingRef = useRef(false);
  const [starting, setStarting] = useState(false);
  const [startFailure, setStartFailure] = useState(false);
  const layoutEditedRef = useRef(false);
  const mountedRef = useRef(true);
  const whenActive = useStudioWorkspaceWhenActive();
  const captureNotificationGuard = useNotificationGuard(context);
  const historyIdentity = useRef(initialVersion ? `version:${initialVersion.versionId}` : initialDraft.draftId).current;
  useEffect(() => { mountedRef.current = true; return () => { mountedRef.current = false; }; }, []);
  useStudioWorkspaceTitle(definitionLabel, draftStatusLabel(draft.status));
  const [status, setStatus] = useState<SaveStatus>("saved");
  const [saveFailure, setSaveFailure] = useState<WorkflowEditorError | null>(null);
  const [conflictRevision, setConflictRevision] = useState<number | null>(null);
  const [copying, setCopying] = useState(false);
  const [copyError, setCopyError] = useState(false);
  /** The findings of the last check stay on screen while the next one runs. */
  const [validation, setValidation] = useState(initialDraft.validation ?? null);
  const [validationFailed, setValidationFailed] = useState(false);
  const [providerEditorFailed, setProviderEditorFailed] = useState(false);
  const [invalidContractViews, setInvalidContractViews] = useState<readonly ContractView[]>([]);
  const contractLocallyValid = invalidContractViews.length === 0;
  const [proposalApplying, setProposalApplying] = useState(false);
  const [publicationPending, setPublicationPending] = useState(false);
  const [migrationOpen, setMigrationOpen] = useState(false);
  const [testRunOpen, setTestRunOpen] = useState(false);
  const [publishedTestRunAvailability, setPublishedTestRunAvailability] = useState<"unavailable" | "unverified" | null>(null);
  const [checkingPublishedTestRunAvailability, setCheckingPublishedTestRunAvailability] = useState(false);
  const [boundaryMappingsRequested, setBoundaryMappingsRequested] = useState(false);
  const [activeView, setActiveView] = useState<ActivityDefinitionAuthoringView>("designer");
  const [suggestionsOpen, setSuggestionsOpen] = useState(false);
  const [draftNameOpen, setDraftNameOpen] = useState(false);
  const [codeBufferState, setCodeBufferState] = useState<ActivityDefinitionDraftCodeBufferState>({
    dirty: false,
    valid: true
  });
  const capabilitiesQuery = useActivityAuthoringCapabilities(context);
  const expressionsQuery = useActivityContractExpressionDescriptors(context);
  const baselineQuery = useFullActivityDefinitionVersion(context, initialVersion ? null : initialDraft.sourceVersionId ?? null);
  const recoveryStore = useMemo(() => createActivityDefinitionRecoveryStore(recoverySettings, identity), [identity, recoverySettings]);
  const [recovery, setRecovery] = useState(() => initialDraftIsActive ? recoveryStore?.read(initialDraft) ?? null : null);
  const currentRef = useRef(draft);
  const publicationPendingRef = useRef(false);
  const revisionRef = useRef(draft.revision);
  const savedSignatureRef = useRef(editableSignature(draft));
  const autosavePausedRef = useRef(!initialDraftIsActive);
  const queueRef = useRef(Promise.resolve());
  const timerRef = useRef<number | null>(null);
  const implementationViewRef = useRef<ActivityImplementationView>(null);
  const history = useSnapshotHistory(
    () => ({ draft: currentRef.current, view: implementationViewRef.current?.capture() }),
    ({ draft: snapshot, view }) => {
      scheduleSave(snapshot, { undoable: false });
      if (activeView === "designer" && view) implementationViewRef.current?.restore(view, implementationValue(snapshot));
    }
  );
  const publicationRef = useRef<ActivityPublicationHandle>(null);
  const [publicationBusy, setPublicationBusy] = useState(false);
  const contractElements = useRef<Partial<Record<ContractView, HTMLDivElement | null>>>({});
  const contractHandles = useRef<Partial<Record<ContractView, ActivityDefinitionContractEditorHandle | null>>>({});
  const boundaryElements = useRef<Partial<Record<ContractView, HTMLElement | null>>>({});
  const providerEditorRef = useRef<HTMLElement | null>(null);
  const variablesEditorRef = useRef<HTMLElement | null>(null);
  const [revealedVariable, setRevealedVariable] = useState<{ index: number }>();
  const publicationNotificationGuardRef = useRef<(() => boolean) | null>(null);
  const diagnosticFocusRequestRef = useRef(0);
  const setPublicationPendingLock = useCallback((pending: boolean) => {
    publicationPendingRef.current = pending;
    setPublicationPending(pending);
    publicationNotificationGuardRef.current = pending ? captureNotificationGuard() : null;
  }, [captureNotificationGuard]);
  const contribution = useMemo(() => activityEditors.find(item => item.providerKey === draft.provider.providerKey && item.providerSchemaVersion === draft.provider.schemaVersion), [activityEditors, draft.provider.providerKey, draft.provider.schemaVersion]);
  const isActivityGraph = draft.provider.providerKey === "elsa.activity-graph";
  const hasPayload = Object.prototype.hasOwnProperty.call(draft.provider, "payload");

  useEffect(() => {
    observeActivityDefinitions({ event: "autosave", surface: "editor", outcome: status, providerKey: draft.provider.providerKey, providerSchemaVersion: draft.provider.schemaVersion });
  }, [draft.provider.providerKey, draft.provider.schemaVersion, status]);

  useEffect(() => {
    observeActivityDefinitions({ event: "provider-editor", surface: "editor", outcome: hasPayload && contribution && !providerEditorFailed ? "ready" : "unavailable", providerKey: draft.provider.providerKey, providerSchemaVersion: draft.provider.schemaVersion });
  }, [contribution, draft.provider.providerKey, draft.provider.schemaVersion, hasPayload, providerEditorFailed]);

  useEffect(() => {
    if (isActiveDraft(draft.status)) return;
    if (timerRef.current !== null) window.clearTimeout(timerRef.current);
    timerRef.current = null;
    autosavePausedRef.current = true;
    if (draft.draftId) recoveryStore?.clear(draft);
    setRecovery(null);
  }, [draft, recoveryStore]);

  const blocked = publicationPending || status !== "saved" || !contractLocallyValid || proposalApplying || codeBufferState.dirty;
  /** The edits that a save can't take over yet: the user has to finish them first. */
  const hasUnfinishedEdits = !contractLocallyValid || proposalApplying || codeBufferState.dirty;
  const canSaveBeforeLeaving = isActiveDraft(draft.status) && !hasUnfinishedEdits && status !== "conflict" && !publicationPending;
  const [inputDrafts] = useState(() => new InputDrafts());
  const catalog = useWorkflowActivities(context, { enabled: isActivityGraph }).data?.activities;
  const graphRoot = useMemo(() => isActivityGraph
    ? activityGraphDocumentAdapter.readRoot({ payload: draft.provider.payload, layout: draft.layout }) : null, [draft.layout, draft.provider.payload, isActivityGraph]);
  const unsavedInputErrors = useUnsavedInputErrors(inputDrafts, graphRoot, catalog);
  const hasUnsavedInputs = unsavedInputErrors.length > 0;
  const activityLabels = useMemo(() => createValidationActivityLabels({
    root: graphRoot, presentation: draft.activityPresentation, catalogByVersion: new Map(catalog?.map(item => [item.activityVersionId, item]))
  }), [catalog, draft.activityPresentation, graphRoot]);
  useEffect(() => {
    onNavigationGuardChange(blocked);
    return () => onNavigationGuardChange(false);
  }, [blocked, onNavigationGuardChange]);
  const releaseUnsavedChanges = useStudioUnsavedChanges({
    dirty: blocked || hasUnsavedInputs,
    saving: publicationPending,
    save: canSaveBeforeLeaving ? async () => Boolean(await flushExactSavedRevision()) && !hasUnsavedInputs : undefined,
    dialogs: getDialogs(),
    subject: "activity"
  });
  /** Leaves for another page of this activity or of Studio, which the guard above doesn't hear about. */
  const leave = async (go: () => void) => {
    if (publicationPending) return;
    const saved = (!blocked || canSaveBeforeLeaving && Boolean(await flushExactSavedRevision())) && !hasUnsavedInputs;
    if (!saved) {
      if (!await getDialogs().confirm({
        title: "Discard unsaved changes?", message: "Your changes to this activity will be lost.",
        confirmLabel: "Discard changes", cancelLabel: "Keep editing", tone: "danger"
      })) return;
      recoveryStore?.clear(currentRef.current);
    }
    onNavigationGuardChange(false);
    releaseUnsavedChanges();
    go();
  };

  useEffect(() => () => { diagnosticFocusRequestRef.current += 1; }, []);
  // An edit is also saved after its workspace tab went to the background.
  useStudioWorkspaceRetainedEffect(() => () => {
    if (timerRef.current !== null) window.clearTimeout(timerRef.current);
  }, []);

  const startDraft = async () => {
    const source = sourceVersionRef.current;
    if (readOnlyRef.current || !source || !startAllowedRef.current || startingRef.current || currentRef.current.draftId) return;
    startingRef.current = true;
    setStarting(true);
    setStartFailure(false);
    setStatus("saving");
    try {
      const created = await createActivityDefinitionDraft(context, source.definitionId, { sourceVersionId: source.versionId, presentationLabel: null });
      await new Promise<void>(resolve => whenActive(resolve));
      if (!mountedRef.current) return;
      if (!created.draftId || created.definitionId !== source.definitionId || created.sourceVersionId !== source.versionId || !isActiveDraft(created.status) || created.provider.providerKey !== source.providerKey || created.provider.schemaVersion !== source.schemaVersion) throw new Error("The exact source clone could not be confirmed.");
      const local = currentRef.current;
      const next = {
        ...created,
        contract: local.contract,
        provider: { ...created.provider, payload: local.provider.payload },
        layout: layoutEditedRef.current ? mergeActivityDefinitionLayout(created.layout, local.layout) : created.layout,
        activityPresentation: local.activityPresentation ?? created.activityPresentation ?? [],
        presentationLabel: local.presentationLabel ?? null
      };
      // A published version has no layout of its own, so the steps before the draft existed don't know it.
      if (!layoutEditedRef.current) history.rewrite(step => ({ ...step, draft: { ...step.draft, layout: created.layout } }));
      sourceVersionRef.current = null;
      revisionRef.current = created.revision;
      savedSignatureRef.current = editableSignature(created);
      autosavePausedRef.current = false;
      currentRef.current = next;
      setPublishedVersion(null);
      setPublishedRunSource(null);
      setDraft(next);
      setStatus("pending");
      recoveryStore?.write(next);
      enqueueSave(next);
      onDraftStarted(created, source.versionId);
    } catch {
      await new Promise<void>(resolve => whenActive(resolve));
      if (!mountedRef.current) return;
      setStartFailure(true);
      setStatus("failed");
    } finally {
      startingRef.current = false;
      if (mountedRef.current) setStarting(false);
    }
  };

  const scheduleSave = (
    next: ActivityDefinitionDraftView,
    { undoable = true }: { undoable?: boolean } = {}
  ) => {
    if (readOnlyRef.current || publicationPendingRef.current) return;
    const current = currentRef.current;
    const unstarted = !current.draftId && Boolean(sourceVersionRef.current);
    if (unstarted ? !startAllowedRef.current : autosavePausedRef.current || !isActiveDraft(current.status)) return;
    next = { ...current, contract: next.contract, provider: { ...current.provider, payload: next.provider.payload }, layout: next.layout, activityPresentation: next.activityPresentation, presentationLabel: next.presentationLabel };
    if (editableSignature(next) === editableSignature(current)) return;
    if (unstarted && JSON.stringify(next.layout) !== JSON.stringify(current.layout)) layoutEditedRef.current = true;
    if (undoable) history.record();
    const unvalidated = { ...next, validation: null };
    currentRef.current = unvalidated;
    setDraft(unvalidated);
    setValidationFailed(false);
    diagnosticFocusRequestRef.current += 1;
    setStatus("pending");
    setConflictRevision(null);
    setCopyError(false);
    if (unstarted) {
      void startDraft();
      return;
    }
    recoveryStore?.write(unvalidated);
    if (timerRef.current !== null) window.clearTimeout(timerRef.current);
    timerRef.current = window.setTimeout(() => {
      timerRef.current = null;
      enqueueSave(unvalidated);
    }, 800);
  };

  const enqueueSave = (snapshot: ActivityDefinitionDraftView) => {
    const signature = editableSignature(snapshot);
    queueRef.current = queueRef.current.then(async () => {
      if (readOnlyRef.current || publicationPendingRef.current || autosavePausedRef.current || !snapshot.draftId || !isActiveDraft(currentRef.current.status)) return;
      if (signature === savedSignatureRef.current) {
        if (editableSignature(currentRef.current) === signature) setStatus("saved");
        return;
      }
      setStatus("saving");
      try {
        const saved = await replaceActivityDefinitionDraft(context, snapshot.draftId, {
          expectedRevision: revisionRef.current,
          contract: snapshot.contract,
          provider: {
            providerKey: snapshot.provider.providerKey,
            schemaVersion: snapshot.provider.schemaVersion,
            payload: snapshot.provider.payload
          },
          layout: snapshot.layout,
          activityPresentation: snapshot.activityPresentation ?? [],
          presentationLabel: snapshot.presentationLabel ?? null
        });
        revisionRef.current = saved.revision;
        savedSignatureRef.current = signature;
        setValidationFailed(false);
        const latest = currentRef.current;
        if (editableSignature(latest) === signature) {
          currentRef.current = saved;
          // The server can answer with normalized content, which is not a new edit.
          savedSignatureRef.current = editableSignature(saved);
          setDraft(saved);
          setStatus("saved");
          recoveryStore?.clear(saved);
          setRecovery(null);
        } else {
          const rebased = { ...latest, revision: saved.revision, updatedAt: saved.updatedAt };
          currentRef.current = rebased;
          setDraft(rebased);
          setStatus("pending");
          enqueueSave(rebased);
        }
      } catch (error) {
        if (isStaleRevision(error)) {
          autosavePausedRef.current = true;
          setConflictRevision(readCurrentRevision(error) ?? revisionRef.current);
          setStatus("conflict");
        } else if (isOfflineFailure(error)) {
          setStatus("offline");
        } else {
          setSaveFailure(isRefusal(error) ? describeWorkflowError(error, "The server did not accept them.") : null);
          setStatus("failed");
        }
      }
    });
    return queueRef.current;
  };

  const updateImplementation = (value: StudioActivityDefinitionImplementationState) => {
    if (readOnlyRef.current || publicationPendingRef.current || proposalApplying) return;
    scheduleSave({
      ...currentRef.current,
      provider: { ...currentRef.current.provider, payload: value.payload },
      layout: value.layout,
      activityPresentation: value.activityPresentation ?? currentRef.current.activityPresentation ?? []
    });
  };
  const updateContract = (contract: ActivityDefinitionDraftView["contract"], changedKey?: ChangedReferenceKey) => {
    if (readOnlyRef.current || publicationPendingRef.current || proposalApplying) return;
    const { provider } = currentRef.current;
    scheduleSave({
      ...currentRef.current,
      contract,
      provider: isActivityGraph ? { ...provider, payload: followContract(provider.payload, contract, changedKey) } : provider
    });
  };
  const contractValidityHandlers = useMemo(() => {
    const handler = (view: ContractView) => (valid: boolean) => setInvalidContractViews(current =>
      valid === !current.includes(view) ? current : valid ? current.filter(item => item !== view) : [...current, view]);
    return { inputs: handler("inputs"), outputs: handler("outputs"), outcomes: handler("outcomes") };
  }, []);
  const acceptAppliedProposal = useCallback((saved: ActivityDefinitionDraftView) => {
    if (readOnlyRef.current || publicationPendingRef.current || !isActiveDraft(currentRef.current.status)) return;
    history.record();
    revisionRef.current = saved.revision;
    savedSignatureRef.current = editableSignature(saved);
    currentRef.current = saved;
    autosavePausedRef.current = false;
    setDraft(saved);
    setStatus("saved");
    setValidationFailed(false);
    recoveryStore?.clear(saved);
    setRecovery(null);
  }, [recoveryStore]);

  const saveNow = () => {
    if (!currentRef.current.draftId) { void startDraft(); return; }
    if (readOnlyRef.current || publicationPendingRef.current || !isActiveDraft(currentRef.current.status)) return;
    if (timerRef.current !== null) window.clearTimeout(timerRef.current);
    timerRef.current = null;
    enqueueSave(currentRef.current);
  };

  /** Opens a new draft with this content, for edits that this draft can't take anymore. */
  const keepInNewDraft = async (content: ActivityDefinitionDraftView, expectedSourceRevision: number) => {
    setCopying(true);
    setCopyError(false);
    const edits = {
      contract: content.contract,
      provider: { providerKey: content.provider.providerKey, schemaVersion: content.provider.schemaVersion, payload: content.provider.payload },
      layout: content.layout,
      activityPresentation: content.activityPresentation ?? [],
      presentationLabel: content.presentationLabel ?? null
    };
    try {
      let copy: ActivityDefinitionDraftView;
      if (isActiveDraft((await getActivityDefinitionDraft(context, content.draftId)).status)) {
        copy = await createActivityDefinitionConflictCopy(context, content.draftId, { expectedSourceRevision, ...edits });
      } else {
        // The server copies active drafts only. A published draft lives on in the latest version, and a draft that starts
        // from a version takes no other content until it exists.
        const sourceVersionId = (await getActivityDefinition(context, content.definitionId)).definition.headVersionId;
        if (sourceVersionId) {
          const created = await createActivityDefinitionDraft(context, content.definitionId, { sourceVersionId });
          copy = await replaceActivityDefinitionDraft(context, created.draftId, { expectedRevision: created.revision, ...edits });
        } else {
          copy = await createActivityDefinitionDraft(context, content.definitionId, { sourceVersionId: null, ...edits });
        }
      }
      void queryClient.invalidateQueries({ queryKey: activityDesignKeys.definitionResources });
      recoveryStore?.clear(currentRef.current);
      setRecovery(null);
      onOpenDraft(copy.definitionId, copy.draftId);
    } catch {
      setCopyError(true);
    } finally {
      setCopying(false);
    }
  };

  const createConflictCopy = async () => {
    if (readOnlyRef.current || status !== "conflict" || conflictRevision === null || copying) return;
    await keepInNewDraft(currentRef.current, conflictRevision);
  };

  const applyRecovery = async () => {
    if (readOnlyRef.current || !recovery || copying) return;
    const restored = {
      ...currentRef.current,
      contract: recovery.contract,
      provider: { ...currentRef.current.provider, payload: recovery.payload },
      layout: recovery.layout,
      activityPresentation: recovery.activityPresentation ?? [],
      presentationLabel: recovery.presentationLabel ?? null
    };
    if (recovery.baseRevision === currentRef.current.revision) {
      setCopyError(false);
      setRecovery(null);
      scheduleSave(restored);
      return;
    }
    await keepInNewDraft({ ...restored, provider: { ...restored.provider, providerKey: recovery.providerKey, schemaVersion: recovery.providerSchemaVersion } }, currentRef.current.revision);
  };

  const flushExactSavedRevision = async () => {
    if (readOnlyRef.current || publicationPendingRef.current || !isActiveDraft(currentRef.current.status)) return null;
    if (timerRef.current !== null) window.clearTimeout(timerRef.current);
    timerRef.current = null;
    enqueueSave(currentRef.current);
    while (true) {
      const active = queueRef.current;
      await active;
      if (active !== queueRef.current) continue;
      return !autosavePausedRef.current && savedSignatureRef.current === editableSignature(currentRef.current)
        ? { revision: revisionRef.current, signature: savedSignatureRef.current }
        : null;
    }
  };

  const requestExactDraftValidation = async (
    onSaved?: (revision: number) => void
  ) => {
    if (readOnlyRef.current || publicationPendingRef.current) return null;
    let validationRevision: number | null = null;
    let validationSignature: string | null = null;
    try {
      const saved = await flushExactSavedRevision();
      if (!saved) return null;
      validationRevision = saved.revision;
      validationSignature = editableSignature(currentRef.current);
      onSaved?.(validationRevision);
      const validation = await validateActivityDefinitionDraft(
        context,
        currentRef.current.draftId,
        validationRevision);
      if (
        revisionRef.current !== validationRevision ||
        editableSignature(currentRef.current) !== validationSignature
      ) return null;
      setValidation(validation);
      currentRef.current = { ...currentRef.current, validation };
      setDraft(currentRef.current);
      return validation;
    } catch (error) {
      if (validationRevision !== null && (
        revisionRef.current !== validationRevision ||
        editableSignature(currentRef.current) !== validationSignature
      )) return null;
      if (isStaleRevision(error)) {
        autosavePausedRef.current = true;
        setConflictRevision(readCurrentRevision(error) ?? revisionRef.current);
        setStatus("conflict");
        return null;
      }
      setValidation(null);
      setValidationFailed(true);
      return null;
    }
  };

  // Every saved revision is checked, so that the list of issues is always about what is on screen.
  const needsCheck = !readOnly && isActiveDraft(draft.status) && Boolean(draft.draftId) && status === "saved" && !draft.validation && !validationFailed;
  const checkRef = useRef(requestExactDraftValidation);
  checkRef.current = requestExactDraftValidation;
  useEffect(() => {
    if (needsCheck) void checkRef.current();
  }, [draft.revision, needsCheck]);

  const prepareExactTestRunRevision = async (
    onPhase: (phase: "saving" | "validating") => void
  ): Promise<PreparedActivityTestRunRevision | null> => {
    if (readOnlyRef.current || publicationPendingRef.current || !isActiveDraft(currentRef.current.status) || status === "conflict" || hasUnfinishedEdits) return null;
    diagnosticFocusRequestRef.current += 1;
    onPhase("saving");
    const validation = await requestExactDraftValidation(() => onPhase("validating"));
    return validation ? { revision: validation.revision, validation } : null;
  };

  const [outputNavigationFailure, setOutputNavigationFailure] = useState<string | null>(null);
  /** The view mounts when it is opened for the first time, and its editor after the types have loaded. */
  const showContractView = async (view: ContractView) => {
    setActiveView(view);
    await waitForNextFrame();
    await waitForSettingTarget(() => contractElements.current[view] ?? null, () => true);
  };
  const revealOutputStep = async (nodeId: string): Promise<StudioActivityDiagnosticFocusResult> => {
    setOutputNavigationFailure(null);
    setActiveView("designer");
    await waitForNextFrame();
    let result = unsupportedDiagnosticFocus();
    try {
      if (providerEditorRef.current && contribution?.focusDiagnosticLocation) result = await contribution.focusDiagnosticLocation({
        location: { providerKey: draft.provider.providerKey, jsonPointer: "/rootActivity/inputs", referenceKey: nodeId },
        subject: { kind: "ActivityDraft", id: draft.draftId }, editorElement: providerEditorRef.current
      });
    } catch { /* The message below covers a step that is gone as well as an editor that can't open it. */ }
    if (result.kind !== "focused") {
      setActiveView("outputs");
      setOutputNavigationFailure("This step could not be opened. It may have been removed. Look for it in the designer.");
    }
    return result;
  };

  const focusDiagnostic = async (diagnostic: StudioActivityDiagnostic): Promise<StudioActivityDiagnosticFocusResult> => {
    const request = ++diagnosticFocusRequestRef.current;
    const focusAtRequest = document.activeElement;
    const location = diagnostic.location;
    let result: StudioActivityDiagnosticFocusResult;
    if (!location) {
      result = unsupportedDiagnosticFocus();
    } else if (isContractDiagnostic(location.providerKey, location.jsonPointer, location.referenceKey, draft)) {
      const view = contractDiagnosticView(location.jsonPointer, location.referenceKey, draft.contract);
      await showContractView(view);
      if (request !== diagnosticFocusRequestRef.current) return unsupportedDiagnosticFocus();
      result = focusContractDiagnostic(contractElements.current[view] ?? null, location.jsonPointer, location.referenceKey, contractHandles.current[view] ?? null);
    } else if (location.providerKey === draft.provider.providerKey && location.jsonPointer?.startsWith("/variables")) {
      const index = /^\/variables\/(0|[1-9][0-9]{0,3})(?:\/|$)/.exec(location.jsonPointer)?.[1];
      setActiveView("variables");
      if (index !== undefined) setRevealedVariable({ index: Number(index) });
      await waitForNextFrame();
      if (request !== diagnosticFocusRequestRef.current) return unsupportedDiagnosticFocus();
      const findCell = () => index === undefined ? variablesEditorRef.current
        : variablesEditorRef.current?.querySelector<HTMLElement>("[data-declaration-default]") ?? null;
      // The field stays disabled until the data types are loaded.
      const target = await waitForSettingTarget(() => {
        const cell = findCell();
        return index === undefined || cell?.querySelector(":is(input, textarea, button):not(:disabled)") ? cell : null;
      }, () => request === diagnosticFocusRequestRef.current) ?? findCell();
      if (request !== diagnosticFocusRequestRef.current) return unsupportedDiagnosticFocus();
      result = focusSettingControl(target, "variable initial value");
    } else if (
      location.providerKey === draft.provider.providerKey &&
      isBoundaryMappingPointer(location.jsonPointer)
    ) {
      setBoundaryMappingsRequested(true);
      const view = location.jsonPointer?.startsWith("/outputMappings") ? "outputs" : "outcomes";
      await showContractView(view);
      if (request !== diagnosticFocusRequestRef.current) return unsupportedDiagnosticFocus();
      if (draft.provider.providerKey === "elsa.activity-graph" && location.jsonPointer?.startsWith("/outputMappings")) {
        const index = Number(location.jsonPointer.split("/")[2]);
        const mappings = (draft.provider.payload as { outputMappings?: { outputReferenceKey: string }[] }).outputMappings;
        let key = location.referenceKey || (Number.isInteger(index) ? mappings?.[index]?.outputReferenceKey : null);
        if (!key && diagnostic.code === "activity.graph.set-output-mapping-conflict") {
          const root = activityGraphDocumentAdapter.readRoot({ payload: draft.provider.payload, layout: draft.layout });
          const setters = getActivityGraphOutputSetters(root, new Map());
          const conflicts = draft.contract.outputs.filter(output => mappings?.some(mapping => mapping.outputReferenceKey === output.referenceKey) && setters.some(setter => setter.outputName === output.name));
          if (conflicts.length === 1) key = conflicts[0].referenceKey;
        }
        if (key) flushSync(() => contractHandles.current.outputs?.revealMember(key));
        await waitForNextFrame();
        const isCurrent = () => request === diagnosticFocusRequestRef.current;
        const findTarget = () => {
          const candidate = key
            ? [...(contractElements.current.outputs?.querySelectorAll<HTMLElement>(".ad-output-value-source") ?? [])]
              .find(element => element.dataset.outputReferenceKey === key)
            : contractElements.current.outputs;
          return candidate?.isConnected && !candidate.closest("[hidden], [inert]") ? candidate : null;
        };
        // The output's value editor loads lazily. Move the focus unless the user has moved it. On a phone the list of
        // issues closes, and the page takes over the focus of its button.
        const target = await waitForSettingTarget(() => {
          const candidate = findTarget();
          if (!candidate) return null;
          candidate.tabIndex = -1;
          candidate.focus();
          return candidate.ownerDocument.activeElement === candidate ? candidate : null;
        }, () => isCurrent() && (!key || document.activeElement === focusAtRequest || !focusAtRequest?.isConnected));
        if (!isCurrent()) return unsupportedDiagnosticFocus();
        if (target) {
          target.scrollIntoView?.({ block: "center" });
          const kept = !key || await keepSettingFocus(target, findTarget, focusAtRequest, isCurrent);
          if (!isCurrent()) return unsupportedDiagnosticFocus();
          result = kept ? {
            kind: "focused",
            announcement: key ? "Focused the output value source." : "Focused Outputs. Select an output to review its value source; this diagnostic does not identify a single output."
          } : unsupportedDiagnosticFocus();
        } else {
          result = unsupportedDiagnosticFocus();
        }
      } else {
        await waitForSettingTarget(() => boundaryElements.current[view]?.querySelector<HTMLElement>("[data-output-source], .ad-graph-outcome-mappings") ?? null, () => request === diagnosticFocusRequestRef.current);
        if (request !== diagnosticFocusRequestRef.current) return unsupportedDiagnosticFocus();
        result = focusBoundaryMappingDiagnostic(boundaryElements.current[view] ?? null, location.jsonPointer, draft.provider.payload);
      }
    } else if (
      location.providerKey === draft.provider.providerKey &&
      contribution?.focusDiagnosticLocation
    ) {
      setActiveView("designer");
      await waitForNextFrame();
      if (request !== diagnosticFocusRequestRef.current) return unsupportedDiagnosticFocus();
      try {
        result = providerEditorRef.current
          ? await contribution.focusDiagnosticLocation({
              location,
              subject: diagnostic.subject,
              editorElement: providerEditorRef.current
            })
          : unsupportedDiagnosticFocus();
      } catch {
        result = unsupportedDiagnosticFocus();
      }
    } else {
      result = unsupportedDiagnosticFocus();
    }
    if (request !== diagnosticFocusRequestRef.current) return result;
    if (result.kind === "unsupported") getNotifications().notify({ level: "warning", title: result.announcement });
    return result;
  };

  const Editor = contribution?.component;
  const PublicInterfaceEditor = contribution?.publicInterfaceComponent;
  const draftIsActive = isActiveDraft(draft.status);
  const testRunSourceVersion = draftIsActive ? null : publishedRunSource ?? (!draft.draftId ? initialVersion ?? null : null);
  const canStartEditing = !draft.draftId && Boolean(sourceVersionRef.current) && effectiveAllowStartEditing && hasPayload && Boolean(contribution && Editor) && !providerEditorFailed;
  const documentEditable = !readOnly && (draftIsActive || canStartEditing);
  const mayPublishDraft = Boolean(draft.draftId) && draftIsActive && !readOnly && mayPublish;
  // A test run of a draft saves it first; one of a published version changes nothing.
  const mayTestRun = !workspaceContribution && mayPublish && !(readOnly && draftIsActive);
  const providerReadOnly = !documentEditable || publicationPending || status === "conflict" || proposalApplying;
  const canEditProvider = !readOnly && draftIsActive && !publicationPending && hasPayload && Boolean(contribution && Editor) && !providerEditorFailed;
  const openTestRun = async () => {
    if (!testRunSourceVersion) {
      setTestRunOpen(true);
      return;
    }
    setCheckingPublishedTestRunAvailability(true);
    try {
      const links = await Promise.all([
        hasCapabilityLink(context, capabilityIds.publishing, "activity-version-test-run-dispatch"),
        hasCapabilityLink(context, capabilityIds.publishing, "activity-version-test-run-idempotency-status")
      ]);
      setPublishedTestRunAvailability(links.every(Boolean) ? null : "unavailable");
    } catch {
      setPublishedTestRunAvailability("unverified");
    } finally {
      setCheckingPublishedTestRunAvailability(false);
      setTestRunOpen(true);
    }
  };
  const showClrOverview = Boolean(initialVersion) && !draftIsActive && draft.provider.providerKey === codeActivityProviderKey;
  const canMigrate = draftMigrationChoices(capabilitiesQuery.data, activityEditors, draft.provider).length > 0;
  const hasGraphVariables = hasPayload && Boolean(contribution) && isActivityGraph && ["1", "2"].includes(draft.provider.schemaVersion);
  const openOverviewPort = async ({ kind, referenceKey }: ClrOverviewPort) => {
    const view = `${kind}s` as const;
    await showContractView(view);
    contractHandles.current[view]?.revealMember(referenceKey, true);
  };
  const canStepBack = !providerReadOnly && !codeBufferState.dirty;
  useUndoShortcuts(canStepBack && activeView !== "code", history.undo, history.redo);
  const updateCodeBufferState = useCallback((next: ActivityDefinitionDraftCodeBufferState) => {
    setCodeBufferState(current => current.dirty === next.dirty && current.valid === next.valid ? current : next);
  }, []);
  const markDraftPublished = (outcome: ActivityPublicationOutcome) => {
    const current = currentRef.current;
    if (!isActiveDraft(current.status)) return;
    autosavePausedRef.current = true;
    const published: ActivityDefinitionDraftView = {
      ...current,
      draftId: "",
      revision: 0,
      sourceVersionId: outcome.definitionVersionId,
      status: "Published",
      presentationLabel: null,
      validation: null
    };
    sourceVersionRef.current = {
      definitionId: current.definitionId,
      versionId: outcome.definitionVersionId,
      providerKey: current.provider.providerKey,
      schemaVersion: current.provider.schemaVersion
    };
    layoutEditedRef.current = false;
    currentRef.current = published;
    setDraft(published);
    setPublishedVersion(outcome.version);
    setPublishedRunSource({ versionId: outcome.definitionVersionId, version: outcome.version, publishedAt: outcome.publishedAt });
    setPublishedBaselineContract(current.contract);
    setStatus("saved");
    setMigrationOpen(false);
    setTestRunOpen(false);
    recoveryStore?.clear(current);
    setRecovery(null);
    onNavigationGuardChange(false);
    const canNotify = publicationNotificationGuardRef.current;
    publicationNotificationGuardRef.current = null;
    if (canNotify?.()) getNotifications().notify({
      level: "success",
      title: `Published ${definitionLabel} ${outcome.version}`,
      message: headVersion ? laterVersionEffect : undefined,
      link: {
        label: "View version",
        path: `/workflows/activity-definitions?definition=${encodeURIComponent(current.definitionId)}&section=versions&version=${encodeURIComponent(outcome.definitionVersionId)}`
      }
    });
  };

  const blockAuthority: NativeBlockAuthority = {
    sourceKey: JSON.stringify([draft, blockAuthoringAllowed, providerReadOnly, proposalApplying, publicationPending]),
    canEdit: Boolean(draft.draftId) || canStartEditing ? blockAuthoringAllowed && !providerReadOnly : false,
    canApply: () => {
      const current = currentRef.current;
      const editable = current.draftId ? isActiveDraft(current.status) : Boolean(sourceVersionRef.current && startAllowedRef.current);
      return editable && blockAuthoringAllowed && !providerReadOnly && !publicationPendingRef.current && JSON.stringify(current) === JSON.stringify(draft);
    },
    async validate(candidate) {
      const source = currentRef.current;
      const signature = JSON.stringify(source);
      const sourceVersion = sourceVersionRef.current;
      const unstartedVersion = !source.draftId && Boolean(sourceVersion && startAllowedRef.current);
      if (!blockAuthoringAllowed || providerReadOnly || proposalApplying || publicationPendingRef.current || (!isActiveDraft(source.status) && !unstartedVersion)) return { state: "denied", messages: [] };
      const candidateRequest = {
        contract: source.contract,
        provider: { providerKey: source.provider.providerKey, schemaVersion: source.provider.schemaVersion, payload: candidate.payload },
        layout: candidate.layout, activityPresentation: candidate.activityPresentation ?? []
      };
      const result = source.draftId
        ? await validateActivityDefinitionCandidate(context, source.draftId, { ...candidateRequest, expectedRevision: revisionRef.current })
        : sourceVersion
          ? await validateActivityDefinitionVersionCandidate(context, sourceVersion.versionId, candidateRequest)
          : { state: "denied", validation: null };
      if (signature !== JSON.stringify(currentRef.current) || (unstartedVersion && sourceVersionRef.current?.versionId !== sourceVersion?.versionId)) return { state: "stale", messages: [] };
      return { state: result.state, messages: result.validation?.diagnostics.map(item => `${item.code}: ${item.message}`) ?? [] };
    }
  };
  const implementationHost = useMemo(() => ({ active: activeView === "designer", viewRef: implementationViewRef }), [activeView]);
  const implementationProps = {
    context,
    definitionId: draft.definitionId,
    draftId: draft.draftId,
    revision: draft.revision,
    providerKey: draft.provider.providerKey,
    providerSchemaVersion: draft.provider.schemaVersion,
    manifestFingerprint: draft.provider.manifestFingerprint,
    contract: draft.contract,
    expressionEditors,
    value: implementationValue(draft),
    readOnly: providerReadOnly,
    onChange: updateImplementation
  };
  /** The outputs of an activity graph have their value beside their other settings. */
  const showsBoundaryMappings = (view: ContractView) => (view === "outcomes" || view === "outputs" && !isActivityGraph)
    && (boundaryMappingsRequested || hasBoundaryMappings(draft.provider.payload) || draft.contract.outputs.length > 0 || draft.contract.outcomes.some(outcome => outcome.isEmitted));
  const finishFirst = codeBufferState.dirty ? "Apply or reset your changes in Code first." : !contractLocallyValid ? `Finish the field with the error in ${contractViewNames[invalidContractViews[0]]} first.`
    : proposalApplying ? "Wait until the suggestion is applied." : recovery ? "Restore or discard the changes from your last visit first." : status === "conflict" ? "Someone else changed this draft." : undefined;

  const unavailableEditor = showClrOverview ? null : !hasPayload
    ? { title: "The content of this activity is not available", description: may("activities/design/provider-payload:read") ? "The server did not send it. Your activity is unchanged." : "You don't have permission to see it." }
    : !contribution || !Editor
      ? { title: "This activity can't be edited here", description: <>No installed Studio module edits <code>{draft.provider.providerKey}</code> version {draft.provider.schemaVersion}. Your activity is unchanged.</> }
      : null;
  const designer = showClrOverview && initialVersion ? <ClrActivityDefinitionOverview
    context={context}
    version={initialVersion}
    contract={draft.contract}
    capabilities={capabilitiesQuery.data}
    onOpenPort={port => { void openOverviewPort(port); }}
  /> : unavailableEditor || !Editor ? <StudioResultState tone="danger" icon={<AlertTriangle size={22} aria-hidden="true" />} title={unavailableEditor?.title} description={unavailableEditor?.description} />
    : <section ref={providerEditorRef} className="ad-implementation-shell" aria-label="Designer">
      <NativeBlockAuthorityProvider value={blockAuthority}>
        <ActivityImplementationHostContext.Provider value={implementationHost}>
          <WorkflowLazyBoundary key={`${historyIdentity}:${draft.provider.providerKey}:${draft.provider.schemaVersion}`} label="the designer" onFailure={() => setProviderEditorFailed(true)}>
            <Editor {...implementationProps} propertyEditors={propertyEditors} graphAuthoringPanels={graphAuthoringPanels} />
          </WorkflowLazyBoundary>
        </ActivityImplementationHostContext.Provider>
      </NativeBlockAuthorityProvider>
    </section>;

  const contractView = (view: ContractView, memberKind: "input" | "output" | "outcome") => <div className="wf-properties-view ad-public-interface-view">
    {view === "outputs" && outputNavigationFailure ? <p role="alert">{outputNavigationFailure}</p> : null}
    {capabilitiesQuery.isPending ? <p role="status">Loading data types…</p> : <div ref={element => { contractElements.current[view] = element; }}><ActivityDefinitionContractEditor
      ref={handle => { contractHandles.current[view] = handle; }}
      memberKind={memberKind}
      contract={draft.contract}
      baselineContract={publishedBaselineContract ?? initialVersion?.contract ?? (baselineQuery.data?.definition.definitionId === draft.definitionId ? baselineQuery.data.contract : undefined)}
      capabilities={capabilitiesQuery.data}
      expressions={expressionsQuery.data ?? []}
      propertyEditors={propertyEditors}
      providerRequiredOutcomes={capabilitiesQuery.data?.providers.find(provider => provider.providerKey === draft.provider.providerKey)?.requiredOutcomes ?? []}
      sourceVersionId={draft.sourceVersionId}
      baselineUnavailable={baselineQuery.isError}
      readOnly={providerReadOnly}
      capabilitiesUnavailable={capabilitiesQuery.isError || !capabilitiesQuery.data}
      renderOutputValue={isActivityGraph ? output => <WorkflowLazyBoundary label="the output value" onFailure={() => setProviderEditorFailed(true)}>
        <ActivityGraphOutputValueEditor output={output} onRevealStep={revealOutputStep} {...implementationProps} />
      </WorkflowLazyBoundary> : undefined}
      onChange={updateContract}
      onLocalValidityChange={contractValidityHandlers[view]}
    /></div>}
    {PublicInterfaceEditor && showsBoundaryMappings(view) ? <section ref={element => { boundaryElements.current[view] = element; }} className="ad-provider-public-interface" aria-label="Designer connections">
      <WorkflowLazyBoundary label="the designer connections" onFailure={() => setProviderEditorFailed(true)}>
        <PublicInterfaceEditor contractSection={view === "outputs" ? "outputs" : "outcomes"} {...implementationProps} propertyEditors={propertyEditors} graphAuthoringPanels={graphAuthoringPanels} />
      </WorkflowLazyBoundary>
    </section> : null}
    {draft.draftId && !readOnly ? <details className="ad-interface-suggestions" open={suggestionsOpen} onToggle={event => setSuggestionsOpen(event.currentTarget.open)}>
      <summary>Suggestions from the designer</summary>
      {suggestionsOpen && activeView === view ? <ActivityDefinitionContractProposalReview
        context={context}
        draft={draft}
        enabled={draftIsActive && !blocked}
        onApplyingChange={setProposalApplying}
        onApplied={acceptAppliedProposal}
        onFocusDiagnostic={focusDiagnostic}
      /> : null}
    </details> : null}
  </div>;

  const save: StudioEditorSaveState | undefined = !documentEditable ? undefined
    : startFailure ? { state: "failed", message: "A draft could not be created.", onRetry: () => { void startDraft(); } }
    : status === "conflict" ? { state: "failed", message: "Someone else changed this draft since you opened it.", detail: <div className="studio-page-alert">
        <StudioButton onClick={() => { void createConflictCopy(); }} disabled={readOnly || copying}>Keep my changes in a new draft</StudioButton>
        <StudioButton onClick={() => { void leave(() => window.location.reload()); }}>Reload</StudioButton>
        {copyError ? <span>The new draft could not be created. Your changes are still here.</span> : null}
      </div> }
    : status === "offline" ? { state: "failed", message: "Studio can't reach the server. Your changes are still here.", onRetry: saveNow }
    : status === "failed" ? { state: "failed", message: saveFailure?.message ?? "They are still here.", detail: saveFailure?.detail, onRetry: saveNow }
    : hasUnfinishedEdits ? { state: "unsaved" }
    : status === "saved" ? { state: "saved", at: draft.updatedAt }
    : { state: "saving" };
  const issues: StudioEditorIssue[] = [
    ...(validation?.diagnostics ?? []).flatMap((diagnostic, index): StudioEditorIssue[] => {
      const severity = activityDiagnosticSeverity(diagnostic.severity);
      return severity === "Info" ? [] : [{
        id: `${index}:${diagnostic.code}`,
        message: diagnostic.message,
        tone: severity === "Warning" ? "warning" : undefined,
        detail: diagnostic.remediation ?? undefined,
        onSelect: hasDiagnosticPlace(diagnostic) ? () => { void focusDiagnostic(diagnostic); } : undefined
      }];
    }),
    ...toEditorIssues(unsavedInputErrors, {
      activityLabels,
      onSelectNode: nodeId => { void focusDiagnostic({
        code: UNSAVED_INPUT_TYPE, severity: "Error", message: "", metadata: {}, subject: { kind: "ActivityDraft", id: draft.draftId },
        location: { providerKey: draft.provider.providerKey, referenceKey: nodeId, jsonPointer: "/rootActivity/inputs" }
      }); }
    }),
    ...(validationFailed ? [{
      id: "unavailable", tone: "warning" as const, message: "The server can't check this activity now. Some problems may only show when you publish.",
      fix: { label: "Check again", onFix: () => setValidationFailed(false) }
    }] : [])
  ];
  const openSection = (section: ManagementSection) => { void leave(() => onManage?.(section)); };
  const copyId = (id: string, name: string) => {
    copyText(id).then(() => getNotifications().notify({ level: "success", title: `${name} copied.` }),
      () => getNotifications().notify({ level: "error", title: `${name} could not be copied.` }));
  };
  const menu: OverflowMenuItem[] = [
    ...(onManage ? [
      { id: "versions", label: "Versions", icon: <History size={15} />, onSelect: () => openSection("versions") },
      ...(workspaceContribution ? [] : [
        { id: "drafts", label: "Drafts", icon: <Files size={15} />, onSelect: () => openSection("drafts") },
        { id: "relationships", label: "Used by", icon: <Workflow size={15} />, onSelect: () => openSection("relationships") },
        { id: "overview", label: "Details", icon: <Info size={15} />, onSelect: () => openSection("overview") }
      ])
    ] : []),
    ...(draftIsActive && !readOnly ? [
      { id: "draft-name", group: "Draft", label: "Name this draft…", icon: <Pencil size={15} />, disabled: publicationPending || status === "conflict", onSelect: () => setDraftNameOpen(true) },
      ...(canMigrate ? [{ id: "migrate", group: "Draft", label: "Change implementation type…", icon: <ArrowRightLeft size={15} />, disabled: blocked, onSelect: () => setMigrationOpen(true) }] : [])
    ] : []),
    { id: "copy-definition", group: "Copy", label: "Copy activity ID", icon: <Copy size={15} />, onSelect: () => copyId(draft.definitionId, "Activity ID") },
    draft.draftId ? { id: "copy-draft", group: "Copy", label: "Copy draft ID", icon: <Copy size={15} />, onSelect: () => copyId(draft.draftId, "Draft ID") }
      : { id: "copy-version", group: "Copy", label: "Copy version ID", icon: <Copy size={15} />, onSelect: () => copyId(publishedRunSource?.versionId ?? initialVersion!.versionId, "Version ID") }
  ];
  const home = editorHome(backTo, workspaceContribution, agentWorkspace);

  return <InputDraftsProvider value={inputDrafts}><div className="wf-editor ad-draft-editor" data-studio-workspace-backdrop="none">
    <StudioEditorPage
      title={draftHeaderTitle(definitionDisplayName, draft)}
      subject="activity"
      breadcrumbs={<StudioShellBreadcrumbs items={[home]}
        renderLink={item => <StudioLink href={item.href} navigateToStudioPath={() => { void leave(() => onBack(true)); }}>{item.label}</StudioLink>} />}
      status={<><StatusChip tone="neutral">{draftStatusLabel(draft.status)}</StatusChip>{readOnly ? <StatusChip tone="neutral">Read-only</StatusChip> : null}</>}
      live={draftIsActive ? headVersion ? `Version ${headVersion} is published` : undefined : publishedVersion ? `Version ${publishedVersion}` : undefined}
      save={save}
      history={documentEditable ? { canUndo: canStepBack && history.canUndo, canRedo: canStepBack && history.canRedo, onUndo: history.undo, onRedo: history.redo } : undefined}
      secondaryAction={mayTestRun ? {
        label: "Test run",
        icon: <Play size={14} aria-hidden="true" />,
        busyLabel: "Opening…",
        busy: checkingPublishedTestRunAvailability,
        disabledReason: finishFirst ?? (!draftIsActive && !testRunSourceVersion ? "There is no version to test." : undefined),
        onAction: () => { void openTestRun(); }
      } : undefined}
      primaryAction={mayPublishDraft ? {
        label: "Publish",
        busyLabel: "Publishing…",
        busy: publicationBusy,
        disabledReason: finishFirst,
        onAction: () => publicationRef.current?.publish(),
        options: [{ id: "review", label: "Review & publish", disabled: Boolean(finishFirst) || publicationBusy, onSelect: () => publicationRef.current?.review() }]
      } : undefined}
      menu={menu}
      notice={recovery ? <StudioAlert tone="warning"><div className="studio-page-alert">
        <span>Studio kept changes from {formatRecoveryTime(recovery.capturedAt)} that were not saved.{!canEditProvider ? " They can't be restored here."
          : recovery.baseRevision === draft.revision ? "" : " This draft was saved again after that, so they go into a new draft."}{copyError ? " They could not be restored. Try again." : ""}</span>
        {canEditProvider ? <StudioButton onClick={() => { void applyRecovery(); }} disabled={copying}>Restore</StudioButton> : null}
        <StudioButton onClick={() => { recoveryStore?.clear(initialDraft); setRecovery(null); }} disabled={copying}>Discard</StudioButton>
      </div></StudioAlert> : null}
      issues={draftIsActive && !readOnly ? issues : undefined}
      checking={status === "failed" || status === "offline" || status === "conflict" ? "Not checked, because your last changes are not saved." : status === "pending" || status === "saving" || needsCheck}
      activeView={activeView}
      onSelectView={view => setActiveView(view as ActivityDefinitionAuthoringView)}
      views={[
        { id: "designer", label: showClrOverview ? "Overview" : "Designer", content: designer },
        { id: "inputs", label: "Inputs", count: draft.contract.inputs.length, content: contractView("inputs", "input") },
        { id: "outputs", label: "Outputs", count: draft.contract.outputs.length, content: contractView("outputs", "output") },
        { id: "outcomes", label: "Outcomes", count: draft.contract.outcomes.length, content: contractView("outcomes", "outcome") },
        ...(hasGraphVariables ? [{ id: "variables", label: "Variables", count: graphVariableCount(draft.provider.payload), content: <section ref={variablesEditorRef} className="wf-data-view">
          <WorkflowLazyBoundary label="the variables" onFailure={() => setProviderEditorFailed(true)}>
            <ActivityGraphVariablesEditor context={context} contract={implementationProps.contract} value={implementationProps.value} readOnly={providerReadOnly} reveal={revealedVariable} onChange={updateImplementation} />
          </WorkflowLazyBoundary>
        </section> }] : []),
        { id: "code", label: "Code", content: <ActivityDefinitionDraftCodeView draft={draft} readOnly={providerReadOnly} onApply={scheduleSave} onBufferStateChange={updateCodeBufferState} /> }
      ]}
    />
    {mayPublishDraft ? <ActivityDefinitionPublicationReview
      ref={publicationRef}
      context={context}
      definitionId={draft.definitionId}
      draftId={draft.draftId}
      openOnMount={openPublicationReviewOnMount}
      currentRevision={draft.revision}
      currentSignature={editableSignature(draft)}
      disabled={Boolean(finishFirst)}
      flushExactSavedRevision={flushExactSavedRevision}
      onPublicationPending={setPublicationPendingLock}
      onBusyChange={setPublicationBusy}
      onPublished={markDraftPublished}
      onFocusDiagnostic={focusDiagnostic}
      onOpenDraft={nextDraftId => { void leave(() => onOpenDraft(draft.definitionId, nextDraftId)); }}
      mode="dialog"
    /> : null}
    {testRunOpen && mayTestRun ? <Suspense fallback={null}><ActivityDefinitionTestRunDialog
      context={context}
      draft={draft}
      sourceVersion={testRunSourceVersion}
      publishedRunAvailability={publishedTestRunAvailability}
      definitionLabel={definitionLabel}
      inputEditors={inputEditors}
      expressionEditors={expressionEditors}
      prepareExactRevision={prepareExactTestRunRevision}
      onFocusDiagnostic={focusDiagnostic}
      onClose={() => { setTestRunOpen(false); setPublishedTestRunAvailability(null); }}
      onOpenRun={onOpenStudioPath}
    /></Suspense> : null}
    {draftNameOpen ? <ActivityDraftNameDialog name={draft.presentationLabel ?? ""} onClose={() => setDraftNameOpen(false)}
      onSave={name => { scheduleSave({ ...currentRef.current, presentationLabel: name || null }); setDraftNameOpen(false); }} /> : null}
    {migrationOpen && !readOnly ? <ActivityDefinitionProviderMigrationDialog context={context} draft={draft} activityEditors={activityEditors} onClose={() => setMigrationOpen(false)} onCreated={created => { setMigrationOpen(false); onOpenDraft(created.definitionId, created.draftId); }} /> : null}
  </div></InputDraftsProvider>;
}

function editorHome(backTo: StudioLinkTarget | undefined, contribution: ActivityDefinitionWorkspaceContribution | undefined, agentWorkspace: boolean): StudioLinkTarget {
  if (backTo) return backTo;
  if (contribution) return { href: contribution.homePath, label: contribution.homeLabel };
  return agentWorkspace ? { href: "/agents", label: "Agents" } : { href: "/workflows/activity-definitions", label: "Activity definitions" };
}

function publishedEditorDocument(version: ActivityDefinitionVersionView): ActivityDefinitionDraftView {
  return {
    draftId: "",
    definitionId: version.definition.definitionId,
    tenantId: version.definition.tenantId,
    revision: 0,
    sourceVersionId: version.versionId,
    status: "Published",
    contract: version.contract,
    provider: version.provider,
    layout: [],
    activityPresentation: version.activityPresentation ?? [],
    createdAt: version.publishedAt,
    updatedAt: version.publishedAt
  };
}

function implementationValue(draft: ActivityDefinitionDraftView): StudioActivityDefinitionImplementationState {
  return { payload: draft.provider.payload, layout: draft.layout, activityPresentation: draft.activityPresentation ?? [] };
}

function mergeActivityDefinitionLayout(
  source: ActivityDefinitionDraftView["layout"],
  edited: ActivityDefinitionDraftView["layout"]
): ActivityDefinitionDraftView["layout"] {
  const records = new Map(source.map(record => [record.nodeId, record]));
  for (const record of edited) records.set(record.nodeId, record);
  return [...records.values()];
}

function editableSignature(draft: ActivityDefinitionDraftView) {
  return JSON.stringify({ contract: draft.contract, provider: { providerKey: draft.provider.providerKey, schemaVersion: draft.provider.schemaVersion, payload: draft.provider.payload }, layout: draft.layout, activityPresentation: draft.activityPresentation ?? [], presentationLabel: draft.presentationLabel ?? null });
}

function isActiveDraft(status: string) {
  return status.toLowerCase() === "active";
}

function draftStatusLabel(status: string) {
  return isActiveDraft(status) ? "Draft" : status.toLowerCase() === "discarded" ? "Discarded draft" : "Published";
}

function generatedDraftLabel(draft: Pick<ActivityDefinitionDraftView, "draftId">) {
  return `Draft ${draft.draftId}`;
}

function draftHeaderTitle(definitionDisplayName: string | undefined, draft: ActivityDefinitionDraftView) {
  const draftLabel = draft.presentationLabel?.trim();
  const name = definitionDisplayName?.trim();
  if (name && draftLabel && name !== draftLabel) return `${name} — ${draftLabel}`;
  return name || draftLabel || "Activity Definition draft";
}

function isStaleRevision(error: unknown) {
  return error instanceof StudioHttpError && error.status === 409 && (error.payload as { errorCode?: string } | null)?.errorCode === "activity.draft.stale-revision";
}

function readCurrentRevision(error: unknown) {
  if (!(error instanceof StudioHttpError)) return null;
  const value = (error.payload as { recovery?: { currentRevision?: unknown } } | null)?.recovery?.currentRevision;
  return typeof value === "number" && Number.isFinite(value) ? value : null;
}

/** The server says what is wrong with the content, which the user can correct. */
function isRefusal(error: unknown) {
  return error instanceof StudioHttpError && error.status >= 400 && error.status < 500;
}

function isOfflineFailure(error: unknown) {
  return (typeof navigator !== "undefined" && navigator.onLine === false) || error instanceof TypeError;
}

function formatRecoveryTime(value: string) {
  const date = new Date(value);
  return Number.isNaN(date.getTime()) ? "at an unknown time" : formatStudioDate(date);
}

function graphVariableCount(payload: unknown): number {
  const variables = (payload as { variables?: unknown } | null | undefined)?.variables;
  return Array.isArray(variables) ? variables.length : 0;
}

function hasBoundaryMappings(payload: unknown): boolean {
  if (!payload || typeof payload !== "object") return false;
  const mappings = payload as { outputMappings?: unknown; outcomeMappings?: unknown };
  return [mappings.outputMappings, mappings.outcomeMappings].some(value => Array.isArray(value) && value.length > 0);
}
