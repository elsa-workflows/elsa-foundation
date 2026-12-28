export interface RuntimeHistoryCoverage {
  state: "complete" | "partial" | "unsupported" | "invalid";
  limitation?: string | null;
  policyId?: string | null;
  policyVersion?: number | null;
  supportedKinds: string[];
  firstSequence: number;
  lastSequence: number;
  purgedThroughSequence: number;
}

export interface RuntimeHistoryEvent {
  historyEventId: string;
  workflowExecutionId: string;
  sequence: number;
  name: string;
  occurredAt: string;
  recordedAt: string;
  /** Absent on an event of the run itself. */
  activityExecutionId?: string | null;
  executableNodeId?: string | null;
  commitId: string;
  commitOrdinal: number;
  parentActivityExecutionId?: string | null;
  metadata: Record<string, string>;
}

export interface RuntimeHistoryPage {
  coverage: RuntimeHistoryCoverage;
  items: RuntimeHistoryEvent[];
  upperSequence: number;
  scannedThroughSequence: number;
  scannedCount: number;
  nextContinuationToken?: string | null;
  catchUpToken?: string | null;
  scopeComplete: boolean;
  scopeLimitation?: string | null;
  readAt: string;
}

export interface RuntimeHistoryRequest {
  limit?: number;
  continuationToken?: string | null;
  activityExecutionId?: string | null;
  includeDescendants?: boolean;
  search?: string | null;
}

export interface RuntimeHistoryEventDetails { coverage: RuntimeHistoryCoverage; event: RuntimeHistoryEvent; readAt: string }

export type RunHistorySelection = { id: string } | null;
