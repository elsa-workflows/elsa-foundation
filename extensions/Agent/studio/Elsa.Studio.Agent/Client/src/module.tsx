import { Bot } from "lucide-react";
import React from "react";
import { flushSync } from "react-dom";
import { type ElsaStudioModuleApi, type StudioActivityDefinitionImplementationEditorContribution } from "@elsa-workflows/studio-sdk";
import { AgentsPage } from "./AgentsPage";
import { AgentEditor } from "./AgentEditor";
import { agentProviderKey } from "./agentsApi";
import { continuitySchemaVersion, initialAgentManifest } from "./agentManifest";
import "./styles.css";

const AgentWorkspace = React.lazy(() => import("./AgentWorkspace").then(module => ({ default: module.AgentWorkspace })));

const activityDesign = [{ id: "elsa.api.activity-design", contractVersion: "1" }];
const agentAuthoring = [...activityDesign, { id: "elsa.api.agent", contractVersion: "1" }];

/** One form for both manifest schemas; schema "2" adds the explicit continuity choice. */
export const agentEditorContributions: StudioActivityDefinitionImplementationEditorContribution[] = ["1", continuitySchemaVersion].map(schemaVersion => ({
  id: `elsa.agent.schema-${schemaVersion}`,
  providerKey: agentProviderKey,
  providerSchemaVersion: schemaVersion,
  requiresBackend: agentAuthoring,
  createInitialImplementation: () => ({
    payload: { ...initialAgentManifest(), ...(schemaVersion === continuitySchemaVersion ? { allowContinuity: false } : {}) },
    layout: []
  }),
  focusDiagnosticLocation: ({ location, editorElement }) => {
    const fields: Record<string, string> = {
      "/instructions": "instructions", "/model": "model", "/model/providerKey": "model", "/model/connectionName": "model", "/model/modelId": "model",
      "/settings": "model-group", "/settings/temperature": "temperature", "/limits": "calls", "/limits/maximumModelCalls": "calls",
      "/limits/timeoutMilliseconds": "timeout", "/limits/maximumOutputTokens": "tokens"
    };
    const field = fields[location.jsonPointer ?? ""];
    let target = field ? editorElement.querySelector<HTMLElement>(`[data-agent-field="${field}"]`) : null;
    if (!target && location.jsonPointer === "/settings") target = editorElement.querySelector<HTMLElement>("[data-agent-field='model-group']");
    if (!target) return { kind: "unsupported", announcement: "Return to Designer and review the agent settings described by this issue." };
    const trigger = target.closest(".studio-disclosure-fold")?.querySelector<HTMLButtonElement>(":scope > button[aria-expanded='false']");
    if (trigger) flushSync(() => trigger.click());
    if (target.matches(":disabled")) {
      target = target.closest<HTMLElement>(".studio-field") ?? target.parentElement ?? target;
      target.tabIndex = -1;
    }
    target.focus();
    target.scrollIntoView?.({ block: "center" });
    return { kind: "focused", announcement: "Focused the agent setting that needs attention." };
  },
  component: AgentEditor
}));

/**
 * Agents are user-defined. This module lists them over the generic activity definitions API, and contributes
 * their implementation form to the generic activity editor.
 */
export function register(api: ElsaStudioModuleApi) {
  api.featureAreas.add({
    id: "agents", title: "Agents", navGroup: "Workspace", order: 25,
    description: "Define agents with a model, instructions and typed inputs and results, and use them in workflows.",
    ownedPaths: ["/agents"], required: false, defaultEnabled: true,
    nav: { icon: Bot, title: "Agents", path: "/agents", placement: "build", order: 25, requiresBackend: activityDesign },
    routes: [
      { id: "agents", path: "/agents", label: "Agents", requiresBackend: activityDesign,
        component: ({ navigate }) => <AgentsPage context={api.backend} navigate={navigate} /> }
    ]
  });
  for (const [view, path, label] of [
    ["current", "/agents/workspace/:definitionId", "Agent workspace"],
    ["draft", "/agents/workspace/:definitionId/drafts/:draftId", "Agent draft"],
    ["version", "/agents/workspace/:definitionId/versions/:versionId", "Agent version"]
  ] as const) api.routes.add({
    id: `agent-workspace-${view}`,
    requiresBackend: agentAuthoring,
    path,
    label,
    component: ({ navigate }) => <React.Suspense fallback={<div role="status">Loading Agent workspace…</div>}><AgentWorkspace
      context={api.backend}
      navigate={navigate}
      activityEditors={api.activityEditors.list()}
      identity={api.runtime.identity}
      recoverySettings={api.runtime.activityDefinitions?.localRecovery}
    /></React.Suspense>
  });
  for (const contribution of agentEditorContributions) api.activityEditors.add(contribution);
}
