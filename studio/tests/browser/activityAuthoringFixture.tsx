import { agentEditorContributions, register as registerAgents } from "../../../extensions/Agent/studio/Elsa.Studio.Agent/Client/src/module";
import { register as registerSecrets } from "../../../extensions/Secrets/studio/Elsa.Studio.Secrets/Client/src/module";
import { register as registerConnections } from "../../../extensions/Connections/studio/Elsa.Studio.Connections/Client/src/module";
import { createStudioRegistry } from "../../src/essentials/Elsa.Studio.Hosting/Client/src/app/registry";
import { AnonymousAuthProvider, createEndpointContext, StudioHttpError, type StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import { initialAgentManifest } from "../../../extensions/Agent/studio/Elsa.Studio.Agent/Client/src/agentManifest";
import { AgentWorkspace } from "../../../extensions/Agent/studio/Elsa.Studio.Agent/Client/src/AgentWorkspace";
import { AgentsPage } from "../../../extensions/Agent/studio/Elsa.Studio.Agent/Client/src/AgentsPage";
import { useCallback, useMemo, useRef, useState } from "react";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { ActivityDefinitionDraftEditor } from "../../../extensions/Workflows/studio/Elsa.Studio.Workflows/Client/src/activity-definitions/ActivityDefinitionDraftEditor";
import { activityGraphSchema2ImplementationEditorContribution } from "../../../extensions/Workflows/studio/Elsa.Studio.Workflows/Client/src/activity-definitions/graph/activityGraphContribution";
import { inputReferenceContribution } from "../../../extensions/Workflows/studio/Elsa.Studio.Workflows/Client/src/expressions/inputReferenceContribution";
import type { ActivityDefinitionDraftView, ReplaceActivityDefinitionDraftRequest } from "../../../extensions/Workflows/studio/Elsa.Studio.Workflows/Client/src/activity-definitions/activityDefinitionTypes";
import { ThemeProvider } from "../../src/essentials/Elsa.Studio.Hosting/Client/src/app/components/ThemeProvider";
import { writeAppearancePreferences } from "../../src/essentials/Elsa.Studio.Hosting/Client/src/app/themes/appearance";
import { ShellFrame, getStudioNavigation } from "../../src/essentials/Elsa.Studio.Hosting/Client/src/app/App";
import "../../src/essentials/Elsa.Studio.Hosting/Client/src/app/styles.css";

const scenario = new URLSearchParams(location.search);
const agent = scenario.get("provider") === "agent";
const agentWorkspace = scenario.has("agent-workspace");
const agentCollection = scenario.has("agents-collection");
const agentShell = agentWorkspace || agentCollection;
const outcomeOnly = agent || scenario.get("contract") === "outcome-only";
const storageKey = `activity-authoring-2994-fixture${scenario.has("contract-diagnostics") ? ":contract-diagnostics" : ""}${agent ? ":agent" : ""}${agentWorkspace ? ":agent-workspace" : ""}${agentCollection ? ":agents-collection" : ""}${scenario.has("invalid") ? ":invalid" : ""}${scenario.has("invalid-limits") ? ":invalid-limits" : ""}${outcomeOnly ? ":outcome-only" : ""}${scenario.has("read-only") ? ":read-only" : ""}${scenario.has("unavailable-connection") ? ":unavailable-connection" : ""}`;
const timestamp = "2026-10-19T09:00:00Z";
const contractType = { alias: "Decimal", collectionKind: "Single", supportsDurability: true };
const input = (name: string, referenceKey: string, description: string) => ({
  name, referenceKey, displayName: name, description, category: null, order: 0, uiHint: null, uiSpecifications: null,
  type: contractType, isRequired: true, isNullable: false, durability: "Required", storageDriverKey: "elsa.json", default: null
});
function initialDraft(): ActivityDefinitionDraftView {
  const subtotal = input("Subtotal", "subtotal", "The order amount before shipping.");
  return {
    draftId: "quote-draft", definitionId: "quote-activity", tenantId: "browser-fixture", revision: 1,
    status: scenario.has("read-only") ? "published" : "active", sourceVersionId: null, presentationLabel: null, createdAt: timestamp, updatedAt: timestamp, validation: scenario.has("contract-diagnostics") ? {
      draftId: "quote-draft", revision: 1, isValid: false, validatedAt: timestamp,
      diagnostics: (["inputs", "outputs", "outcomes"] as const).map(section => ({
        code: `contract.${section}`, severity: "Error" as const, message: `Review ${section}.`,
        subject: { kind: "ActivityDefinitionDraft", id: "quote-draft", revision: 1 },
        location: { jsonPointer: `/contract/${section}/0/name`, referenceKey: section === "inputs" ? "subtotal" : section === "outputs" ? "amount" : "quoted" }, metadata: {}
      }))
    } : agent && scenario.has("invalid") ? { draftId: "quote-draft", revision: 1, isValid: false, validatedAt: timestamp, diagnostics: [{ code: "agent.manifest.invalid", severity: "Info", message: "Choose a model connection and add instructions.", subject: { kind: "ActivityDefinitionDraft", id: "quote-draft", revision: 1 }, location: { providerKey: "elsa.agent", jsonPointer: "/instructions" }, metadata: {} }] } : null,
    contract: { contractSchemaVersion: "1", inputs: agentWorkspace || agentCollection ? [{ ...input("Text", "text", "The text to proofread."), type: { alias: "String", collectionKind: "Single", supportsDurability: true } }] : outcomeOnly ? [] : [subtotal, { ...input("Shipping", "shipping", "The shipping charge to include."), isRequired: false, default: { syntax: "Literal", value: 0 } }],
      outputs: outcomeOnly ? [] : [{ ...subtotal, referenceKey: "amount", name: "Amount", displayName: "Amount", description: "The amount returned to the calling workflow." }],
      outcomes: [{ referenceKey: outcomeOnly ? "done" : "quoted", name: outcomeOnly ? "Done" : "Quoted", isEmitted: true, description: "The quote is ready." }] },
    provider: agent ? { providerKey: "elsa.agent", schemaVersion: "2", manifestFingerprint: "sha256:agent-fixture", payload: { ...initialAgentManifest(), ...(scenario.has("invalid") || scenario.has("publication-blocked") ? {} : { instructions: "Proofread the supplied text. Return clear, concise suggestions.", model: { providerKey: "azure-openai", connectionName: "proofreader", modelId: "editor-model" } }), ...(scenario.has("unavailable-connection") ? { model: { providerKey: "azure-openai", connectionName: "openai", modelId: "gpt-4o" } } : {}), ...(scenario.has("invalid-limits") ? { limits: { maximumModelCalls: 0, timeoutMilliseconds: 30000 } } : {}) } } : { providerKey: "elsa.activity-graph", schemaVersion: "2", manifestFingerprint: "sha256:quote-fixture-1",
      payload: { rootActivity: { nodeId: "root", activityVersionId: "sequence-v1", inputs: [], outputs: [], structure: { kind: "Sequence", schemaVersion: "1", payload: { activities: [] } } }, variables: [], outputMappings: outcomeOnly ? [] : [{ outputReferenceKey: "amount", source: { syntax: "Input", value: { referenceKey: "subtotal" } } }], outcomeMappings: [{ sourceOutcomeReferenceKey: "done", boundaryOutcomeReferenceKey: outcomeOnly ? "done" : "quoted" }] } }, layout: []
  };
}

export function ActivityAuthoringFixture() {
  const parameters = useMemo(() => new URLSearchParams(window.location.search), []);
  writeAppearancePreferences({ themeId: "classic", mode: parameters.get("theme") === "light" ? "light" : "dark", navigation: "left" });
  const [workspacePath, setWorkspacePath] = useState(() => {
    if (!agentShell) return "";
    const path = agentCollection
      ? location.pathname.startsWith("/agents") ? location.pathname : "/agents"
      : location.pathname.startsWith("/agents/workspace/") ? location.pathname : "/agents/workspace/quote-activity";
    if (path !== location.pathname) history.replaceState({}, "", `${path}${location.search}`);
    return path;
  });
  const navigate = useCallback((path: string) => {
    history.pushState({}, "", `${path}${location.search}`);
    setWorkspacePath(path);
  }, []);
  const draft = useRef<ActivityDefinitionDraftView>(readDraft());
  const client = useMemo(() => new QueryClient({ defaultOptions: { queries: { retry: false } } }), []);
  const context = useMemo(() => ({
    baseUrl: "activity-authoring-2994",
    http: {
      getJson: async (url: string) => {
        if (url === "/design/activities/authoring-capabilities") return {
          contractSchemaVersions: ["1"], providers: [{ providerKey: "elsa.agent", manifestSchemas: [{ schemaVersion: "2", isAuthorable: true }], requiredOutcomes: [{ referenceKey: "done", name: "Done", isEmitted: true }] }]
        };
        if (url.startsWith("/design/activities/definitions?")) return {
          items: [{ definition: { definitionId: "quote-activity", activityTypeKey: "Agents.Proofreader", category: "Agents", displayName: "Proofreader", description: "Proofread supplied text.", contentAuthority: { kind: "Design", authorityKey: "elsa.activity-design" } },
            lifecycle: { draftCount: 1, versionCount: 1, head: { versionId: "proofreader-v1", version: "1.0.0", lifecycle: "Active", providerKey: "elsa.agent", providerSchemaVersion: "2" }, recommendation: { versionId: "proofreader-v1", version: "1.0.0", lifecycle: "Active", providerKey: "elsa.agent", providerSchemaVersion: "2" } },
            actions: [{ action: "edit-definition", allowed: true }], updatedAt: timestamp }], count: 1, totalCount: 1, hasMore: false, continuation: null
        };
        if (url === "/agent/model-providers") return { items: [{ providerKey: "azure-openai", displayName: "Azure OpenAI", connectionTypeName: "azure-openai" }] };
        if (url.startsWith("/design/activities/definitions/quote-activity/drafts?")) return { items: [{ draft: { draftId: draft.current.draftId, revision: draft.current.revision, presentationLabel: "Proofreader", updatedAt: draft.current.updatedAt } }] };
        if (url === "/design/activities/drafts/quote-draft") return structuredClone(draft.current);
        if (url === "/agent/test-runs/run-fixture/evidence") return {
          testRunId: "run-fixture", draftId: draft.current.draftId, draftRevision: draft.current.revision, workflowExecutionId: "workflow-fixture", status: "Completed", valuesPermitted: true,
          invocation: {
            workflowExecutionId: "workflow-fixture", activityExecutionId: "activity-fixture",
            agent: { definitionId: draft.current.definitionId, definitionVersionId: "candidate-fixture", version: "0.1.0", templateHash: "sha256:template", artifactId: "artifact-fixture", artifactHash: "sha256:artifact", allowContinuity: false },
            model: { providerKey: "azure-openai", connectionName: "proofreader", modelId: "editor-model" },
            limits: { maximumModelCalls: 5, timeoutMilliseconds: 30000 }, activityStatus: "Completed",
            output: { captureMode: "Json", value: { suggestions: ["Tighten the opening paragraph."] } },
            turn: { status: "Accepted", application: "Applied", deadline: timestamp, maximumModelCalls: 5, modelRequests: [], usage: { observedAt: timestamp, usageAvailable: true, inputTokens: 20, outputTokens: 8, totalTokens: 28 }, conversation: null }
          }
        };
        if (url === "/capabilities") return { capabilities: [
          { id: "elsa.api.activity-design", contractVersion: "1", links: [
            ["activity-definition", "definitions/{definitionId}"], ["activity-definition-draft", "drafts/{draftId}"],
            ["activity-authoring-capabilities", "authoring-capabilities"], ["activity-catalog", "catalog"],
            ["activity-draft-validation", "drafts/{draftId}/validate"], ["activity-draft-contract-proposals", "drafts/{draftId}/proposals"]
          ].map(([rel, path]) => ({ rel, href: `fixture/${path}`, templated: path.includes("{") })) },
          { id: "elsa.api.publishing", contractVersion: "1", links: [
            { rel: "activity-publication-preflight", href: "fixture/drafts/{draftId}/publication-preflight", templated: true },
            { rel: "activity-publication", href: "fixture/drafts/{draftId}/publication", templated: true },
            { rel: "activity-publication-receipt", href: "fixture/publications/{idempotencyKey}", templated: true }
          ] },
          ...(agent ? [{ id: "elsa.api.agent", contractVersion: "1", links: [] }] : []),
          { id: "elsa.api.expressions", contractVersion: "1", links: [{ rel: "expression-descriptors", href: "fixture/expressions" }] }
        ] };
        if (url === "/fixture/drafts/quote-draft") return structuredClone(draft.current);
        if (url === "/fixture/definitions/quote-activity") return {
          definition: { definitionId: "quote-activity", activityTypeKey: "elsa.user.quote", tenantId: "browser-fixture", displayName: parameters.get("name") ?? (agent ? "Proofreader" : "Prepare order quote"), category: "Commerce", description: "A reusable quote activity.", contentAuthority: { kind: "Design", authorityKey: "elsa.activity-design" }, headVersionId: null, recommendedVersionId: null },
          lifecycle: { draftCount: 1, versionCount: 0, head: null, recommendation: null }, actions: [], updatedAt: timestamp
        };
        if (url === "/fixture/authoring-capabilities" && parameters.get("capabilities") === "unavailable") {
          performance.mark("activity-capabilities-unavailable");
          throw new Error("Authoring capabilities unavailable in this fixture scenario");
        }
        if (url === "/fixture/authoring-capabilities") return {
          contractSchemaVersions: ["1"], providers: agent ? [{ providerKey: "elsa.agent", displayName: "Agent", manifestSchemas: [{ schemaVersion: "2", isAuthorable: true }], requiredOutcomes: [{ referenceKey: "done", name: "Done", isEmitted: true }] }] : [{ providerKey: "elsa.activity-graph", displayName: "Designer", manifestSchemas: [{ schemaVersion: "2", isAuthorable: true, migratableFromSchemaVersions: ["1"] }], requiredOutcomes: [] }],
          types: [
            { alias: "Decimal", displayName: "Number", category: "Numbers", defaultEditor: "number", supportsDurability: true, supportedCollectionKinds: ["Single", "List"], compatibleStorageDriverKeys: ["elsa.json"] },
            { alias: "String", displayName: "Text", category: "Text", defaultEditor: "text", supportsDurability: true, supportedCollectionKinds: ["Single", "List"], compatibleStorageDriverKeys: ["elsa.json"] },
            { alias: "Boolean", displayName: "Yes / No", category: "Common", defaultEditor: "checkbox", supportsDurability: true, supportedCollectionKinds: ["Single"], compatibleStorageDriverKeys: ["elsa.json"] }
          ], storageDriverKeys: ["elsa.json"], snapshotFingerprint: "sha256:fixture"
        };
        if (url === "/fixture/expressions") return { items: [{ type: "Input", displayName: "Activity input", editingMode: "reference" }, { type: "Literal", displayName: "Value", editingMode: "literal" }] };
        if (url === "/fixture/catalog") return { activities: [{ activityVersionId: "sequence-v1", activityTypeKey: "Elsa.Sequence", version: "1.0.0", displayName: "Sequence", category: "Composition", executionType: "sync", inputs: [], outputs: [], ports: [{ type: "outcome", referenceKey: "done", displayName: "Done" }], available: true, designFacets: [], authoringTemplate: { nodeId: "template", activityVersionId: "sequence-v1", inputs: [], outputs: [], structure: { kind: "Sequence", schemaVersion: "1", payload: { activities: [] } } } }] };
        throw new Error(`Unexpected fixture request: ${url}`);
      },
      putJson: async (_url: string, request: ReplaceActivityDefinitionDraftRequest) => {
        if (request.expectedRevision !== draft.current.revision) throw new Error("Fixture revision conflict");
        draft.current = { ...draft.current, ...request, revision: draft.current.revision + 1, updatedAt: timestamp, validation: null };
        localStorage.setItem(storageKey, JSON.stringify(draft.current));
        return structuredClone(draft.current);
      },
      postJson: async (url: string, body?: unknown) => {
        const current = draft.current;
        if (url === "/publishing/activity-drafts/quote-draft/test-runs") {
          localStorage.setItem(`${storageKey}:test-run-request`, JSON.stringify(body));
          return { testRunId: "run-fixture", status: "Started" };
        }
        if (url === "/connections/picker") return { items: parameters.has("unavailable-connection") ? [] : [{ name: "proofreader", displayName: "Proofreader model", status: "Ready", settings: { modelId: "editor-model" } }] };
        if (url === "/agent/model-capabilities") {
          if (parameters.has("unavailable-connection")) throw new StudioHttpError(422, "Unprocessable");
          return { supportsJsonSchema: true, maximumOutputTokens: 4096, settingsSchema: { type: "object", properties: { temperature: { type: "number", minimum: 0, maximum: 1 } } } };
        }
        if (url.endsWith("/publication")) {
          const request = body as { idempotencyKey: string; expectedDraftRevision: number; reviewToken: string; version: string };
          return { idempotencyKey: request.idempotencyKey, status: "Rejected", draftId: current.draftId,
            expectedDraftRevision: request.expectedDraftRevision, expectedDefinitionHeadVersionId: null,
            reviewToken: request.reviewToken, requestedVersion: request.version, outcome: null, updatedAt: timestamp,
            diagnostics: [{ code: "agent.model.unavailable", severity: "Info", message: "The selected model connection cannot be used right now.",
              remediation: "Choose another authorized model connection, or check its endpoint, credentials and access policy in Connections, then check again.",
              subject: { kind: "ActivityDefinition", id: "elsa.agent" }, location: { providerKey: "elsa.agent", jsonPointer: "/model" }, metadata: { actionLabel: "Review model connection" } }] };
        }
        if (url.endsWith("/publication-preflight")) {
          const payload = current.provider.payload as { instructions?: string; model?: { connectionName?: string } };
          const diagnostics = [];
          if (!payload.instructions?.trim()) diagnostics.push({ code: "agent.manifest.instructions", severity: "Error", message: "Agent instructions are required.", remediation: "Enter instructions of 1 to 32,768 characters in Designer.", subject: { kind: "ActivityDefinition", id: "elsa.agent" }, location: { providerKey: "elsa.agent", jsonPointer: "/instructions" }, metadata: { actionLabel: "Edit instructions" } });
          if (!payload.model?.connectionName) diagnostics.push({ code: "agent.manifest.model", severity: "Error", message: "A complete model connection has not been selected.", remediation: "In Designer, choose a model connection with a configured model or deployment. Create or update it in Connections if none is available.", subject: { kind: "ActivityDefinition", id: "elsa.agent" }, location: { providerKey: "elsa.agent", jsonPointer: "/model" }, metadata: { actionLabel: "Choose model connection" } });
          return { draftId: current.draftId, draftRevision: current.revision, definitionId: current.definitionId, definitionHeadVersionId: null,
            hasBaseline: false, reviewToken: `fixture-review-${current.revision}`, isPublishable: diagnostics.length === 0,
            minimumVersion: "1.0.0", validVersions: ["1.0.0"], impactFirstChanges: [], dependencies: [],
            provider: { kind: "Provider", key: "elsa.agent", schemaVersion: "2", status: diagnostics.length ? "Unavailable" : "Ready", supportedSchemaVersions: ["2"] }, storage: [], runtime: [], diagnostics: [...diagnostics, ...diagnostics] };
        }
        if (url.endsWith("/proposals")) return { draftId: current.draftId, revision: current.revision, providerKey: current.provider.providerKey, providerSchemaVersion: current.provider.schemaVersion, manifestFingerprint: current.provider.manifestFingerprint, proposalFingerprint: "sha256:fixture-proposal", changes: [], diagnostics: [] };
        if (url.endsWith("/validate")) return { draftId: current.draftId, revision: current.revision, isValid: true, validatedAt: timestamp, diagnostics: [] };
        throw new Error(`Unexpected fixture mutation: ${url}`);
      }
    }
  }) as unknown as StudioEndpointContext, [parameters]);
  const registry = useMemo(() => {
    const api = createStudioRegistry({ hostVersion: "1.0.0", sdkVersion: "1.0.0", ...createEndpointContext(location.origin) });
    registerAgents(api); registerSecrets(api); registerConnections(api);
    return api;
  }, []);
  const navigation = getStudioNavigation([{ id: "home", label: "Home", path: "/dashboard", placement: "main" }, { id: "workflows", label: "Workflows", path: "/workflows/definitions", placement: "main" }, { id: "activities", label: "Activity definitions", path: "/workflows/activity-definitions", placement: "main" }, ...registry.navigation.list()]);
  const isWorkspacePath = agentShell && workspacePath.startsWith("/agents/workspace/");
  const shellPath = agentShell ? workspacePath || "/agents/workspace/quote-activity" : "/workflows/activity-definitions";
  return <ThemeProvider><AnonymousAuthProvider><ShellFrame navigation={navigation} panels={[]} path={shellPath} title={agentShell ? "Agents" : "Activity definitions"} backendBaseUrl="https://backend.example" enabledFeatures={["Elsa.Studio.Workflows"]} onNavigate={navigate}>
    <QueryClientProvider client={client}>{isWorkspacePath ? <AgentWorkspace context={context} navigate={navigate} activityEditors={agentEditorContributions} identity={{ tenantId: "browser-fixture", subject: "browser-author" }} testRunAvailable={!parameters.has("no-test-run")} /> : agentCollection ? <AgentsPage context={context} navigate={navigate} /> : <ActivityDefinitionDraftEditor context={context} definitionId="quote-activity" draftId="quote-draft" activityEditors={agent ? agentEditorContributions : [activityGraphSchema2ImplementationEditorContribution]} expressionEditors={[inputReferenceContribution]} identity={{ tenantId: "browser-fixture", subject: "browser-author" }} onNavigationGuardChange={() => undefined} onBack={() => undefined} onOpenDraft={() => undefined} onOpenVersion={() => undefined} onOpenStudioPath={() => undefined} />}</QueryClientProvider>
  </ShellFrame></AnonymousAuthProvider></ThemeProvider>;
}

function readDraft() {
  try { const stored = localStorage.getItem(storageKey); return stored ? JSON.parse(stored) as ActivityDefinitionDraftView : initialDraft(); } catch { return initialDraft(); }
}
