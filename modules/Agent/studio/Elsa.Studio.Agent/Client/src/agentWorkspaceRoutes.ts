import { agentProviderKey, type AgentRow } from "./agentsApi";

/** The collection always opens the Agent workspace, which resolves its authorized current draft first. */
export function agentRowPath(row: AgentRow) {
  return agentWorkspacePublishedPath(row.definition.definitionId, publishedVersion(row)?.versionId);
}

export function publishedVersion(row: AgentRow) {
  // Only a version attached to this Agent provider can serve as its published fallback.
  const { head, recommendation } = row.lifecycle;
  return [recommendation, head].find(version => version?.providerKey === agentProviderKey) ?? null;
}

export function activityDefinitionVersionPath(definitionId: string, versionId: string) {
  return `/agents/workspace/${encodeURIComponent(definitionId)}/versions/${encodeURIComponent(versionId)}`;
}

/** Where the Agent-owned workspace opens one definition, or one of its exact drafts. */
export function activityDefinitionPath(definitionId: string, draftId?: string) {
  return draftId ? agentWorkspaceDraftPath(definitionId, draftId) : `/agents/workspace/${encodeURIComponent(definitionId)}`;
}

/** Opens the current draft, or the published version, ready to edit, when there is none. */
export function agentWorkspacePublishedPath(definitionId: string, versionId?: string) {
  const path = `/agents/workspace/${encodeURIComponent(definitionId)}`;
  return versionId ? `${path}?${new URLSearchParams({ fallbackVersion: versionId })}` : path;
}

export function agentWorkspaceDraftPath(definitionId: string, draftId: string) {
  return `/agents/workspace/${encodeURIComponent(definitionId)}/drafts/${encodeURIComponent(draftId)}`;
}