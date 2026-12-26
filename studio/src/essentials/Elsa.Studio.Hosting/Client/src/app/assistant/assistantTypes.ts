import type {
  StudioAssistantCapabilityContribution,
  StudioAssistantContextAttachment,
  StudioAssistantContributionDiagnostic,
  StudioAssistantMode,
  StudioAssistantRisk,
  StudioAssistantSurface,
  StudioAssistantClientAcknowledgement,
  StudioAssistantPreparedInvocation,
  StudioAssistantResourceTarget,
  StudioAssistantToolResult,
  StudioAssistantPromptRequest,
  StudioAssistantToolInvocationMode
} from "@elsa-workflows/studio-sdk";

export type AssistantProviderStatus = "available" | "unavailable" | "disabled" | "degraded";
export type AssistantAutonomyMode = "manual" | "auto-read-only" | "full-auto";
export type AssistantProviderKind = "provider-sdk-binding" | "assistant-harness-provider" | string;
export type AssistantProviderOperation = "chat" | "streaming" | "tool-approval" | "run-status" | "artifacts" | "skills" | "memory" | "file-upload" | string;
export type AssistantProviderRiskProfile = "read-only" | "review-required" | "sandboxed-execution" | "privileged-execution" | string;
export type AssistantSessionStatus = "active" | "completed" | "cancelled" | "failed" | "expired";
export type AssistantMessageRole = "user" | "assistant" | "system" | "tool" | "progress" | "error";
export type AssistantMessageStatus = "pending" | "streaming" | "completed" | "failed" | "cancelled";
export type AssistantProposalStatus = "draft" | "awaiting-approval" | "approved" | "denied" | "edited" | "expired" | "executed" | "failed" | "cancelled" | "awaiting-client" | "uncertain" | "executing";
export type AssistantStreamEventType = "provider-notice" | "turn-started" | "message-started" | "message-delta" | "context-used" | "context-admitted" | "clarification-requested" | "proposal-created" | "review-requested" | "progress" | "step-started" | "step-completed" | "tool-call-requested" | "tool-call-started" | "tool-call-completed" | "plan-updated" | "message-completed" | "turn-cancelled" | "error";

export interface AssistantPlanStep {
  id: string;
  title: string;
  status: string;
}

/**
 * Preview (#3441): what a server restart does to this backend's sessions. `durable`: they are recovered;
 * `processLifetime`: they survive reloads while the server runs, and a restart ends them; `unsupported`: this
 * composition cannot recover them.
 */
export type AssistantRecoveryMode = "durable" | "processLifetime" | "unsupported";

export interface AssistantBootstrapResponse {
  enabled: boolean;
  /** Preview (#3441): absent from a server that does not report it. */
  recovery?: AssistantRecoveryMode;
  providerStatus: AssistantProviderStatus;
  modes: StudioAssistantMode[];
  capabilities: StudioAssistantCapabilityContribution[];
  provider?: AssistantProviderDiagnostics;
  policy: {
    contextVisibility: boolean;
    /** The autonomy mode the deployment defaults a new session to. */
    defaultAutonomyMode: AssistantAutonomyMode;
    /** The autonomy ceiling: a session may request any mode up to (and including) this one. */
    maxAutonomyMode: AssistantAutonomyMode;
    /** The modes the client may offer, derived from the ceiling (most restrictive first). */
    allowedAutonomyModes: AssistantAutonomyMode[];
    retentionLabel?: string;
    actorId?: string;
    permissions?: string[];
    allowedToolIds?: string[];
    deniedToolIds?: string[];
    allowDirectToolInvocations?: boolean;
    allowPrivilegedToolInvocations?: boolean;
  };
}

export interface AssistantProviderDiagnostics {
  providerId: string;
  isAvailable: boolean;
  status: string;
  providerKind: AssistantProviderKind;
  supportedOperations: AssistantProviderOperation[];
  riskProfile: AssistantProviderRiskProfile;
  metadata: Record<string, string>;
}

export interface AssistantCreateSessionRequest {
  mode: StudioAssistantMode;
  /** Preview (#3441): the Studio backend workspace; it only narrows the owner's session list. */
  workspace?: string;
  /** Preview (#3441): the session this one continues after a limit. Only the link is carried over. */
  continuedFrom?: string;
  /** The autonomy mode to request; the server clamps it to the deployment ceiling. Omit to take the default. */
  autonomyMode?: AssistantAutonomyMode;
  activeSurface: StudioAssistantSurface;
  clientContext: {
    studioVersion: string;
    sdkVersion: string;
    moduleIds: string[];
  };
}

export interface AssistantCreateSessionResponse {
  sessionId: string;
  status: AssistantSessionStatus;
  title?: string;
  contextAttachments: StudioAssistantContextAttachment[];
  /**
   * Preview (#3440): the server-acknowledged session policy. Absent only when the backend
   * composition cannot read it back; such a session cannot change its autonomy.
   */
  policy?: AssistantSessionPolicy;
}

/** Preview (#3440): a session's acknowledged effective autonomy, its ceiling and the owner's revision. */
export interface AssistantSessionPolicy {
  autonomyMode: AssistantAutonomyMode;
  maxAutonomyMode: AssistantAutonomyMode;
  allowedAutonomyModes: AssistantAutonomyMode[];
  revision: number;
}

/** Preview (#3440): a conditional autonomy-only change against the last acknowledged revision. */
export interface AssistantAutonomyUpdateRequest {
  autonomyMode: AssistantAutonomyMode;
  expectedRevision: number;
}

/** The policy that admitted a message; a later selector value never relabels it. */
export interface AssistantAcceptedPolicy {
  autonomyMode?: AssistantAutonomyMode;
  revision: number;
}

export interface AssistantSessionDetailResponse {
  sessionId: string;
  status: AssistantSessionStatus;
  title?: string;
  policy?: AssistantSessionPolicy;
  messages: AssistantRecordedMessage[];
  /** Preview (#3441): the documented session limit this session reached; a reopened session offers its continuation. */
  limit?: AssistantSessionLimit;
}

/** Preview (#3441): which documented session limit a disclosure-budget refusal reached. */
export type AssistantSessionLimit = "snapshots" | "bytes";

/** Preview (#3441): the code of the documented session limit outcome. */
export const SESSION_LIMIT_REACHED = "assistant.context.disclosure_budget_exceeded";

/** Preview (#3441): why a cancelled message stopped. A dropped stream records no reason. */
export type AssistantMessageStatusReason = "interrupted" | "withdrawn" | "user-stop";

/** A message as the session owner recorded it. */
export interface AssistantRecordedMessage {
  id: string;
  role: string;
  status: string;
  content?: string;
  statusReason?: AssistantMessageStatusReason;
  acceptedPolicyRevision?: number;
  /** Preview (#3441): the public policy the owner recorded this message as accepted under, when the server sends it. */
  acceptedPolicy?: AssistantAcceptedPolicy;
}

/** Preview (#3441): an owner-scoped session list query; actor and tenant come from the authenticated caller. */
export interface AssistantSessionListQuery {
  workspace?: string;
  take?: number;
  before?: string;
}

/** Preview (#3441): one of the caller's own sessions. */
export interface AssistantSessionSummary {
  id: string;
  title?: string;
  status: AssistantSessionStatus;
  updatedAt: string;
  expiresAt?: string;
  pendingReviewCount: number;
  recoveryState?: string;
}

export interface AssistantSessionListResponse {
  items: AssistantSessionSummary[];
  /** The cursor of the next older page, absent on the last page. */
  next?: string;
}

/** Preview (#3441): the owner's statement about an uncertain client operation. It is never a receipt. */
export type AssistantOwnerResolutionClaim = "applied" | "not-applied" | "unknown";

export interface AssistantOwnerResolution {
  claim: AssistantOwnerResolutionClaim;
  actorId?: string;
  resolvedAt?: string;
}

export interface AssistantMessageRequest {
  requestId?: string;
  source?: StudioAssistantPromptRequest["source"];
  promptMode?: StudioAssistantPromptRequest["mode"];
  message: string;
  mode: StudioAssistantMode;
  activeSurface?: StudioAssistantSurface;
  contextAttachments: StudioAssistantContextAttachment[];
  capabilityId?: string;
}

export interface AssistantMessageResponse {
  messageId: string;
  status: AssistantMessageStatus;
  streamUrl: string;
  /** Sanitized evidence admitted for this message; absent responses fail closed in presentation. */
  contextAttachments?: StudioAssistantContextAttachment[];
  warnings?: { code: string; message: string; target?: string }[];
  /** The policy the owning store stamped on the accepted message, when it owns policy revisions. */
  acceptedPolicy?: AssistantAcceptedPolicy;
}

export interface AssistantMessageViewModel {
  id: string;
  role: AssistantMessageRole;
  content: string;
  status: AssistantMessageStatus;
  /** Preview (#3441): why a recorded cancelled message stopped. */
  statusReason?: AssistantMessageStatusReason;
  /** Preview (#3441): the code of a provider or session notice this entry shows. */
  noticeCode?: string;
  /** The acknowledged policy that admitted the turn this message belongs to, when known. */
  acceptedPolicy?: AssistantAcceptedPolicy;
}

export interface AssistantActionProposal {
  id: string;
  title: string;
  summary: string;
  risk: Exclude<StudioAssistantRisk, "read-only">;
  status: AssistantProposalStatus;
  revision?: string;
  reviewReady?: boolean;
  toolId?: string;
  moduleId?: string;
  invocationMode?: StudioAssistantToolInvocationMode;
  requiredPermissions?: string[];
  policy?: AssistantToolInvocationPolicy;
  resourceTarget?: AssistantResourceTarget;
  disabledReason?: string;
  isLoading?: boolean;
  error?: string;
  confirmationPending?: boolean;
  audit?: AssistantProposalAuditState;
  preparedInvocation?: StudioAssistantPreparedInvocation;
  toolResult?: StudioAssistantToolResult;
  resultRendererId?: string;
  resultType?: string;
  result?: unknown;
  operations?: AssistantProposalOperation[];
  risks?: string[];
  rollback?: string;
  /** Preview (#3441): the owner's recorded statement about this uncertain client operation. */
  ownerResolution?: AssistantOwnerResolution;
  /** Preview (#3441): when the prepared operation's lifetime ends. */
  expiresAt?: string;
}

export type AssistantResourceTarget = StudioAssistantResourceTarget;

export interface AssistantProposalAuditState {
  state: string;
  outcome?: string;
  actor?: string;
  sessionId?: string;
  toolId?: string;
  target?: AssistantResourceTarget;
  risk?: StudioAssistantRisk;
  invocationMode?: StudioAssistantToolInvocationMode;
  policyResult?: AssistantToolPolicyResult;
  recordedAt?: string;
}

export type AssistantToolPolicyResult = "allowed" | "denied" | "requires-proposal" | "proposal-required";
export type AssistantToolInvocationOutcome = "allowed" | "denied" | "failed" | "proposal-created" | "executed";

export interface AssistantToolInvocationPolicy {
  allowedToolIds?: string[];
  deniedToolIds?: string[];
  allowedInvocationModes?: StudioAssistantToolInvocationMode[];
  deniedInvocationModes?: StudioAssistantToolInvocationMode[];
}
export interface AssistantProposalOperation {
  op: string;
  [key: string]: unknown;
}

export type AssistantActionProposalPayload = Partial<AssistantActionProposal> & {
  baseRevision?: string;
};

/** Preview (#3441): a session's recorded proposal; its status is the owner's, normalized. */
export type AssistantRecordedProposal = AssistantActionProposalPayload & { id: string; status: AssistantProposalStatus };

export interface AssistantClarificationRequest {
  id: string;
  prompt: string;
  choices?: string[];
  metadata?: Record<string, unknown>;
}

export type AssistantStreamEvent =
  | { type: "review-requested"; messageId: string }
  | { type: "module-result"; messageId: string; result: StudioAssistantToolResult }
  | { type: "turn-started"; turnId: string; maxSteps: number }
  | { type: "message-started"; messageId: string; role: AssistantMessageRole }
  | { type: "message-delta"; messageId: string; content: string }
  | { type: "context-used"; messageId: string; attachmentIds: string[] }
  | { type: "context-admitted"; attachments: StudioAssistantContextAttachment[]; diagnostics: StudioAssistantContributionDiagnostic[] }
  | { type: "clarification-requested"; messageId: string; clarification: AssistantClarificationRequest }
  | { type: "proposal-created"; proposalId: string; messageId: string; proposal?: AssistantActionProposalPayload }
  | { type: "progress"; label: string; percent?: number }
  | { type: "step-started"; stepIndex: number; maxSteps: number }
  | { type: "step-completed"; stepIndex: number; maxSteps: number }
  | { type: "tool-call-requested"; toolCallId: string; toolName: string; arguments: string; requiresApproval: boolean }
  | { type: "tool-call-started"; toolCallId: string; toolName: string }
  | { type: "tool-call-completed"; toolCallId: string; toolName: string; succeeded: boolean; summary: string }
  | { type: "plan-updated"; steps: AssistantPlanStep[] }
  | { type: "message-completed"; messageId: string }
  | { type: "turn-cancelled"; turnId: string }
  | { type: "provider-notice"; code: string; message: string }
  | { type: "error"; message: string; code?: string; limit?: AssistantSessionLimit };

export interface AssistantFeedbackRequest {
  rating: "positive" | "negative";
  comment?: string;
}

export interface AssistantProposalDecisionRequest {
  revision?: string;
  comment?: string;
}

export interface AssistantProposalDecisionResponse {
  proposalId: string;
  approvalStatus: AssistantProposalStatus;
  approvedAt?: string;
  executed?: boolean;
  clientInvocation?: StudioAssistantPreparedInvocation;
  toolResult?: StudioAssistantToolResult;
  result?: { resourceType: string; resourceId: string; summary: string };
}

export type AssistantClientAcknowledgement = StudioAssistantClientAcknowledgement;
