import type { RuntimeHistoryCoverage, RuntimeHistoryEvent, RuntimeHistoryPage } from "../runtimeHistoryTypes";

export const historyCoverage: RuntimeHistoryCoverage = { state: "partial", limitation: "Workflow events are not recorded.",
  policyId: "engine-activity-journal-v1", policyVersion: 1,
  supportedKinds: ["ActivityStarted", "ActivityCompleted", "ActivityFaulted", "ActivityCancelled"],
  firstSequence: 1, lastSequence: 3, purgedThroughSequence: 0 };
export function historyEvent(sequence = 1, overrides: Partial<RuntimeHistoryEvent> = {}): RuntimeHistoryEvent {
  return { historyEventId: `event-${sequence}`, workflowExecutionId: "run", sequence,
    name: "ActivityStarted", occurredAt: "2026-11-05T09:00:00Z", recordedAt: "2026-11-05T09:00:01Z",
    activityExecutionId: "activity-1", executableNodeId: "node-1", commitId: `commit-${sequence}`, commitOrdinal: 0,
    metadata: {}, ...overrides };
}
export function historyPage(items: RuntimeHistoryEvent[] = [historyEvent()], overrides: Partial<RuntimeHistoryPage> = {}): RuntimeHistoryPage {
  return { coverage: historyCoverage, items, upperSequence: Math.max(3, ...items.map(item => item.sequence)), scannedThroughSequence: 3,
    scannedCount: 3, nextContinuationToken: null, catchUpToken: "tail-3", scopeComplete: true,
    readAt: "2026-11-05T09:02:00Z", ...overrides };
}
