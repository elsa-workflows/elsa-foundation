import { flushSync } from "react-dom";
import { useState } from "react";
import { createRoot, type Root } from "react-dom/client";
import { afterEach, beforeEach, expect, it, vi } from "vitest";
import { authSessionEndedEvent, setStudioTimeZonePreference, type StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import { ActivityBookmarkHistory, ActivityHistoryJournal, HistoryInspection } from "../workflow-editor/run-history/HistoryInspection";
import { HistoryCoverage, HistoryEventList, historyDate, historyAuthorityLabel, historyEventLabel, isKnownHistoryEvent } from "../workflow-editor/run-history/historyPresentation";
import { RunHistoryTimeline } from "../workflow-editor/run-history/RunHistoryTimeline";
import { defaultHistoryFilters } from "../workflow-editor/run-history/historyLocation";
import { runtimeValueContextId } from "../workflow-editor/RuntimeValueEvidence";
import type { HistoryEventPageSource } from "../api/runtimeHistory";
import { RunHistorySummary } from "../workflow-editor/run-history/RunHistorySummary";
import { historyBookmark, historyCoverage, historyEvent, historyPage } from "./runtimeHistoryFixtures";
import type { RuntimeHistoryBookmarkPage, RuntimeHistoryEvent } from "../runtimeHistoryTypes";
import type { ActivityExecutionStateSummary, WorkflowInstanceSummary } from "../workflowTypes";
const valueApi = vi.hoisted(() => ({ getActivityExecutionInspection: vi.fn(), getActivityExecutionValuePayload: vi.fn() }));
vi.mock("../api/runtime", async original => ({ ...await original<typeof import("../api/runtime")>(), getActivityExecutionInspection: valueApi.getActivityExecutionInspection }));
vi.mock("../api/activityExecutionValuePayload", () => ({ getActivityExecutionValuePayload: valueApi.getActivityExecutionValuePayload }));
const api = vi.hoisted(() => ({ getWorkflowHistoryBookmark: vi.fn(), getWorkflowHistoryEvent: vi.fn(), listWorkflowHistoryBookmarks: vi.fn(), getWorkflowHistoryPage: vi.fn(), supportsWorkflowHistory: vi.fn() }));
vi.mock("../api/runtimeHistory", async original => ({ ...await original<typeof import("../api/runtimeHistory")>(), ...api }));
const context = { baseUrl: "https://history.example" } as StudioEndpointContext;
let root: Root, container: HTMLDivElement;
const scrollIntoView = vi.fn();
const originalScrollIntoView = HTMLElement.prototype.scrollIntoView;
function render(ui: React.ReactNode) { flushSync(() => root.render(ui)); }
function click(text: string) { const target = [...container.querySelectorAll("button")].find(item => item.textContent?.includes(text)); expect(target).toBeTruthy(); flushSync(() => target!.click()); }
function bookmarkPage(overrides: Partial<RuntimeHistoryBookmarkPage> = {}): RuntimeHistoryBookmarkPage { return { coverage: historyCoverage, items: [historyBookmark()], totalCount: null, activeCount: null, scopeComplete: true, readAt: "2026-11-05T09:02:00Z", ...overrides }; }
beforeEach(() => {
  HTMLElement.prototype.scrollIntoView = scrollIntoView;
  vi.resetAllMocks(); api.supportsWorkflowHistory.mockResolvedValue(true); api.getWorkflowHistoryPage.mockResolvedValue(historyPage());
  api.listWorkflowHistoryBookmarks.mockResolvedValue(bookmarkPage());
  api.getWorkflowHistoryBookmark.mockResolvedValue({ coverage: historyCoverage, bookmark: historyBookmark(), readAt: "2026-11-05T09:02:00Z" });
  api.getWorkflowHistoryEvent.mockResolvedValue({ coverage: historyCoverage, event: historyEvent(), readAt: "2026-11-05T09:02:00Z" });
  container = document.createElement("div"); document.body.append(container); root = createRoot(container);
});
afterEach(() => { flushSync(() => root.unmount()); container.remove(); HTMLElement.prototype.scrollIntoView = originalScrollIntoView; vi.restoreAllMocks(); });
it("shows bookmark disposition separately from passive expiry, missing creation and current eligibility", async () => {
  api.getWorkflowHistoryBookmark.mockResolvedValue({ coverage: historyCoverage, bookmark: historyBookmark({ priorState: "Unknown", createdHistoryEventId: null }), readAt: "now" });
  render(<HistoryInspection context={context} workflowExecutionId="run" selection={{ kind: "bookmark", id: "bookmark-1" }} onSelect={vi.fn()} onBack={vi.fn()} />);
  await vi.waitFor(() => expect(container.textContent).toContain("Expiry makes this handle unmatchable"));
  expect(container.textContent).toContain("Active"); expect(container.textContent).toContain("Expired");
  expect(container.textContent).toContain("Creation event not captured"); expect(container.textContent).toContain("Handle lifetimeUnknown");
  expect(container.textContent).not.toContain("Inspect creation event");
  expect([...container.querySelectorAll("button")].some(button => button.textContent === "Resume")).toBe(false);
});
it("links a retired competing handle to its winner and its own retirement event", async () => {
  api.getWorkflowHistoryBookmark.mockResolvedValue({ coverage: historyCoverage, bookmark: historyBookmark({ status: "Removed", eligibility: "not-active", selectedBookmarkId: "winner", endedHistoryEventId: "retired", endedAt: "2026-11-05T09:02:00Z" }), readAt: "now" });
  const select = vi.fn(); render(<HistoryInspection context={context} workflowExecutionId="run" selection={{ kind: "bookmark", id: "bookmark-1" }} onSelect={select} onBack={vi.fn()} />);
  await vi.waitFor(() => expect(container.textContent).toContain("Inspect winning bookmark")); click("Inspect winning bookmark");
  expect(container.querySelector(".wf-history-lifecycle-links button")?.textContent).toBe("Inspect removed event →");
  expect(select).toHaveBeenLastCalledWith({ kind: "bookmark", id: "winner" }); click("Inspect removed event");
  expect(select).toHaveBeenLastCalledWith({ kind: "event", id: "retired" });
});
it("retains a known end transition without inventing its missing end time or lifetime", async () => {
  api.getWorkflowHistoryBookmark.mockResolvedValue({ coverage: historyCoverage,
    bookmark: historyBookmark({ status: "Consumed", endedHistoryEventId: "consumed", endedAt: null, eligibility: "not-active" }), readAt: "now" });
  render(<HistoryInspection context={context} workflowExecutionId="run" selection={{ kind: "bookmark", id: "bookmark-1" }} onSelect={vi.fn()} onBack={vi.fn()} />);
  await vi.waitFor(() => expect(container.textContent).toContain("End time not recorded"));
  expect(container.textContent).toContain("Handle lifetimeUnknown");
  expect(container.textContent).toContain("Inspect consumed event");
  expect(container.querySelector(".wf-history-lifecycle-links button")?.textContent).toBe("Inspect consumed event →");
  expect(container.textContent).not.toContain("No end transition recorded");
});
it("renders unknown totals honestly and retains loaded bookmark rows during the next page read", async () => {
  api.listWorkflowHistoryBookmarks.mockResolvedValueOnce(bookmarkPage({ nextContinuationToken: "second" }));
  let complete!: (page: RuntimeHistoryBookmarkPage) => void;
  api.listWorkflowHistoryBookmarks.mockImplementationOnce(() => new Promise(resolve => { complete = resolve; }));
  render(<ActivityBookmarkHistory context={context} workflowExecutionId="run" activityExecutionId="activity-1" onSelect={vi.fn()} />);
  await vi.waitFor(() => expect(container.textContent).toContain("lifetime total unavailable")); click("Load more bookmarks");
  await vi.waitFor(() => expect([...container.querySelectorAll<HTMLButtonElement>("button")].find(button => button.textContent === "Load more bookmarks")?.disabled).toBe(true));
  expect(container.textContent).toContain("bookmark-1"); complete(bookmarkPage({ items: [] }));
  await vi.waitFor(() => expect(api.listWorkflowHistoryBookmarks.mock.calls[1][2].continuationToken).toBe("second"));
  flushSync(() => window.dispatchEvent(new Event(authSessionEndedEvent)));
  await vi.waitFor(() => expect(container.textContent).not.toContain("bookmark-1"));
});
it("shows safe unknown-schema event details and exact causal navigation without value requests", async () => {
  api.getWorkflowHistoryEvent.mockResolvedValue({ coverage: historyCoverage, event: historyEvent(1, { schemaVersion: 99, authority: "99", metadata: { "history.valueEvidenceIds": '["value-1"]' }, causation: { historyEventId: "cause" } }), readAt: "now" });
  const select = vi.fn(); render(<HistoryInspection context={context} workflowExecutionId="run" selection={{ kind: "event", id: "event-1" }} onSelect={select} onBack={vi.fn()} onActivity={vi.fn()} />);
  await vi.waitFor(() => expect(container.textContent).toContain("unrecognized schema version"));
  expect(container.textContent).toContain("Unrecognized recorded authority (99)"); expect(container.textContent).toContain("1 phase-specific value reference");
  expect(api.getWorkflowHistoryPage).not.toHaveBeenCalled(); click("Inspect causal event"); expect(select).toHaveBeenCalledWith({ kind: "event", id: "cause" });
});
it("keeps event meaning and exact navigation ahead of collapsed technical identities without losing copyable provenance", async () => {
  api.getWorkflowHistoryEvent.mockResolvedValue({ coverage: historyCoverage, event: historyEvent(2, { name: "BookmarkConsumed", bookmarkId: "bookmark-1", physicalCommitId: "commit-1" }), readAt: "now" });
  const select = vi.fn(), activity = vi.fn();
  render(<HistoryInspection context={context} workflowExecutionId="run" selection={{ kind: "event", id: "event-2" }} onSelect={select} onBack={vi.fn()} onActivity={activity} />);
  await vi.waitFor(() => expect(container.textContent).toContain("Continuation and its outcome are separate recorded facts"));
  const technical = container.querySelector<HTMLDetailsElement>(".wf-history-technical")!;
  expect(technical.open).toBe(false);
  expect(technical.textContent).toContain("Atomic commit groupcommit-1");
  expect(technical.querySelector('[aria-label="Copy event id"]')).toBeTruthy();
  const bookmark = [...container.querySelectorAll("button")].find(button => button.textContent === "Inspect bookmark →")!;
  expect(technical.contains(bookmark)).toBe(false); flushSync(() => bookmark.click());
  expect(select).toHaveBeenLastCalledWith({ kind: "bookmark", id: "bookmark-1" });
  click("Inspect owning execution"); expect(activity).toHaveBeenLastCalledWith("activity-1");
  expect(valueApi.getActivityExecutionInspection).not.toHaveBeenCalled();
});
it("discloses omitted outcome text while retaining completion provenance without fetching current values", async () => {
  const hash = "a".repeat(64);
  api.getWorkflowHistoryEvent.mockResolvedValue({ coverage: historyCoverage, event: historyEvent(2, {
    name: "ActivityContinuationCompleted", physicalCommitId: "completion-commit", metadata: {
      "history.outcomeCaptureState": "size-omitted", "history.outcomeCount": "1", "history.outcomeContentHash": hash
    }
  }), readAt: "now" });
  render(<HistoryInspection context={context} workflowExecutionId="run" selection={{ kind: "event", id: "event-2" }} onSelect={vi.fn()} onBack={vi.fn()} />);
  await vi.waitFor(() => expect(container.textContent).toContain("Full outcome detail was not captured within the metadata size policy"));
  expect(container.querySelector("h3")?.textContent).toBe("Continuation completed");
  expect(container.textContent).toContain("Atomic commit groupcompletion-commit");
  expect(container.textContent).toContain("Outcome count1");
  expect(container.textContent).toContain(`Outcome content hash${hash}`);
  expect(container.querySelector('[aria-label="Copy outcome content hash"]')).toBeTruthy();
  expect(container.textContent).not.toContain("Recorded outcomes");
  expect(valueApi.getActivityExecutionInspection).not.toHaveBeenCalled();
  expect(valueApi.getActivityExecutionValuePayload).not.toHaveBeenCalled();
  expect(api.getWorkflowHistoryPage).not.toHaveBeenCalled();
});
const skippedResumeCases = [
  ["receiver-bookmark-missing", "The saved bookmark was no longer present."],
  ["receiver-bookmark-expired", "The saved bookmark had expired."],
  ["receiver-wait-no-longer-eligible", "The saved wait was no longer eligible."],
  ["receiver-admission-superseded", "The saved wait failed its final eligibility check."],
  ["terminal-resume-ineligible", "The run had already ended."]
] as const;
function skippedResume(reason: string, sequence = 1, overrides: Partial<RuntimeHistoryEvent> = {}) {
  return historyEvent(sequence, { name: "DeliveryUnmatched", category: "DeliveryObservation", authority: "DeliveryObservation",
    checkpointId: null, checkpointOrdinal: null, physicalCommitId: null,
    metadata: { "history.reasonCode": reason }, ...overrides });
}
it.each([false, true])("explains recorded skipped resumes in the shared list (compact=%s) and selects the exact observation", compact => {
  const events = skippedResumeCases.map(([code], index) => skippedResume(code, index + 1));
  const select = vi.fn(); render(<HistoryEventList compact={compact} items={events} onSelect={select} />);
  expect(container.querySelector("ol")?.getAttribute("aria-label")).toBe(compact ? "Activity journal events" : "Run history events");
  const rows = [...container.querySelectorAll<HTMLButtonElement>(".wf-history-event")];
  expect(rows.map(row => row.querySelector("strong")?.textContent)).toEqual(Array(5).fill("Resume skipped"));
  for (const [index, [code, explanation]] of skippedResumeCases.entries()) {
    expect(rows[index].textContent).toContain(explanation); expect(rows[index].textContent).not.toContain(code);
    expect(rows[index].textContent).toContain("Recorded delivery observation");
  }
  flushSync(() => rows[3].click()); expect(select).toHaveBeenCalledWith(events[3]);
  expect(events[3].metadata["history.reasonCode"]).toBe("receiver-admission-superseded");
});
it("explains final eligibility rejection without losing unknown time, raw reason, bookmark or causal inspection", async () => {
  const code = "receiver-admission-superseded";
  api.getWorkflowHistoryEvent.mockResolvedValue({ coverage: historyCoverage, event: skippedResume(code, 2,
    { occurredAtKnown: false, causation: { historyEventId: "receipt", workflowExecutionId: "run" } }), readAt: "now" });
  const select = vi.fn();
  render(<HistoryInspection context={context} workflowExecutionId="run" selection={{ kind: "event", id: "event-2" }} onSelect={select} onBack={vi.fn()} />);
  await vi.waitFor(() => expect(container.querySelector("h3")?.textContent).toBe("Resume skipped"));
  expect(container.textContent).toContain("after the first eligibility check"); expect(container.textContent).toContain("This attempt did not start a callback");
  expect(container.textContent).toContain("OccurredNot recorded");
  const recorded = [...container.querySelectorAll("details")].find(item => item.querySelector("summary")?.textContent?.startsWith("Recorded metadata"))!;
  expect(recorded.open).toBe(false); expect(recorded.textContent).toContain(code);
  expect(recorded.querySelector('[aria-label="Copy reason code"]')).toBeTruthy();
  click("Inspect bookmark"); expect(select).toHaveBeenLastCalledWith({ kind: "bookmark", id: "bookmark-1" });
  click("Inspect causal event"); expect(select).toHaveBeenLastCalledWith({ kind: "event", id: "receipt" });
  expect(valueApi.getActivityExecutionInspection).not.toHaveBeenCalled(); expect(valueApi.getActivityExecutionValuePayload).not.toHaveBeenCalled();
  expect(api.getWorkflowHistoryPage).not.toHaveBeenCalled();
});
it("describes terminal ineligibility as a cleanup observation without claiming an activity or purge outcome", async () => {
  api.getWorkflowHistoryEvent.mockResolvedValue({ coverage: historyCoverage, event: skippedResume("terminal-resume-ineligible", 2), readAt: "now" });
  render(<HistoryInspection context={context} workflowExecutionId="run" selection={{ kind: "event", id: "event-2" }} onSelect={vi.fn()} onBack={vi.fn()} />);
  await vi.waitFor(() => expect(container.querySelector("h3")?.textContent).toBe("Resume skipped"));
  const explanation = [...container.querySelectorAll("p")].find(item => item.textContent?.includes("when the runtime inspected this queued resume during cleanup"));
  expect(explanation).toBeTruthy();
  expect(explanation!.textContent).not.toContain("Bookmark consumed"); expect(explanation!.textContent).not.toContain("Continuation completed");
  expect(explanation!.textContent).not.toContain("work was removed");
});
it.each([
  ["unknown reason", { metadata: { "history.reasonCode": "constructor" } }],
  ["unknown schema", { schemaVersion: 2 }],
  ["unknown authority", { authority: "FutureAuthority" }],
  ["different category", { category: "ActivityLifecycle" }],
  ["different event kind", { name: "ActivityCompleted" }]
] satisfies [string, Partial<RuntimeHistoryEvent>][])("keeps generic recorded rendering for %s instead of inferring a skipped callback", async (_shape, overrides) => {
  const event = skippedResume("receiver-admission-superseded", 2, overrides);
  render(<HistoryEventList items={[event]} onSelect={vi.fn()} />);
  expect(container.textContent).not.toContain("Resume skipped"); expect(container.textContent).toContain(event.metadata["history.reasonCode"]);
  api.getWorkflowHistoryEvent.mockResolvedValue({ coverage: historyCoverage, event, readAt: "now" });
  render(<HistoryInspection context={context} workflowExecutionId="run" selection={{ kind: "event", id: "event-2" }} onSelect={vi.fn()} onBack={vi.fn()} />);
  await vi.waitFor(() => expect(container.querySelector(".wf-history-technical")).toBeTruthy());
  expect(container.querySelector("h3")?.textContent).not.toBe("Resume skipped");
  expect(container.textContent).not.toContain("This attempt did not start a callback");
  expect(container.textContent).toContain(event.metadata["history.reasonCode"]);
});
it("labels committed responsibilities, source observations, settlement and incident decisions as distinct recorded events", () => {
  const labels = [
    ["ChildWorkflowDispatchRequested", "Child run dispatch requested"], ["StimulusPublicationCommitted", "Stimulus publication committed"],
    ["ChildWorkflowSettled", "Child run settled"], ["ChildStartAttemptObserved", "Child start attempt observed"],
    ["ChildStartDispositionObserved", "Child start disposition observed"], ["StimulusRoutingAttemptObserved", "Stimulus routing attempt observed"],
    ["StimulusRoutingDispositionObserved", "Stimulus routing disposition observed"], ["IncidentStrategyEvaluated", "Incident strategy evaluated"],
    ["IncidentProjectionReconciled", "Incident projection reconciled"], ["IncidentSuppressed", "Incident suppressed"],
    ["IncidentDecisionApplied", "Incident decision applied"], ["IncidentResolutionBatchApplied", "Incident strategy decisions applied"],
    ["ActivityContinuationStarted", "Activity callback started"], ["ActivityContinuationReturned", "Activity callback returned a result"],
    ["ActivityContinuationSuspended", "Continuation waiting"], ["ActivityContinuationCompleted", "Continuation completed"],
    ["ActivityContinuationFaulted", "Continuation faulted"], ["CompensationAbandoned", "Compensation abandoned"]
  ];
  const events = labels.map(([name], index) => historyEvent(index + 1, { name, authority: name.endsWith("Observed") ? "DeliveryObservation" : "CommittedTransition" }));
  render(<HistoryEventList items={events} onSelect={vi.fn()} />);
  expect([...container.querySelectorAll(".wf-history-event strong")].map(item => item.textContent)).toEqual(labels.map(([, label]) => label));
  expect(container.querySelectorAll(".wf-history-event small").length).toBeGreaterThan(0);
  expect(container.textContent?.match(/Recorded delivery observation/g)).toHaveLength(4);
});
it("keeps callback return distinct from a later continuation fault and recognizes abandoned compensation", async () => {
  api.getWorkflowHistoryEvent.mockResolvedValue({ coverage: historyCoverage, event: historyEvent(1, { name: "ActivityContinuationReturned" }), readAt: "now" });
  const element = (id: string) => <HistoryInspection context={context} workflowExecutionId="run" selection={{ kind: "event", id }} onSelect={vi.fn()} onBack={vi.fn()} />;
  render(element("event-1"));
  await vi.waitFor(() => expect(container.textContent).toContain("Activity callback returned a result"));
  expect(container.textContent).toContain("validation or disposal can still fail after the callback returns");
  expect(container.textContent).toContain("committed continuation outcome is recorded separately");
  api.getWorkflowHistoryEvent.mockResolvedValue({ coverage: historyCoverage, event: historyEvent(2, { name: "ActivityContinuationFaulted" }), readAt: "now" });
  render(element("event-2"));
  await vi.waitFor(() => expect(container.textContent).toContain("Continuation faulted"));
  expect(container.textContent).not.toContain("Callback faulted");
  api.getWorkflowHistoryEvent.mockResolvedValue({ coverage: historyCoverage, event: historyEvent(3, { name: "CompensationAbandoned" }), readAt: "now" });
  render(element("event-3"));
  await vi.waitFor(() => expect(container.textContent).toContain("Compensation abandoned"));
  expect(container.textContent).not.toContain("event kind is unrecognized");
});
it.each([
  ["ChildWorkflowDispatchRequested", "Child admission, execution and outcome are separate recorded facts"],
  ["StimulusPublicationCommitted", "Routing, recipient admission and execution are separate recorded facts"],
  ["ChildWorkflowSettled", "Parent continuation and its result are recorded separately"],
  ["ChildStartAttemptObserved", "does not establish that a child run started or executed"],
  ["ChildStartDispositionObserved", "the related run's history for actual execution"],
  ["StimulusRoutingAttemptObserved", "does not establish recipient admission or execution"],
  ["StimulusRoutingDispositionObserved", "Recipient execution and continuation outcomes require their own recorded facts"],
  ["IncidentStrategyEvaluated", "any separate resolution event show whether it was resolved"],
  ["IncidentProjectionReconciled", "does not by itself resolve the incident"],
  ["IncidentDecisionApplied", "separate lifecycle events show whether it was resolved"],
  ["IncidentResolutionBatchApplied", "does not mean every incident was resolved"]
])("explains %s without inferring recipient execution or incident resolution", async (name, explanation) => {
  api.getWorkflowHistoryEvent.mockResolvedValue({ coverage: historyCoverage, event: historyEvent(1, { name }), readAt: "now" });
  render(<HistoryInspection context={context} workflowExecutionId="run" selection={{ kind: "event", id: "event-1" }} onSelect={vi.fn()} onBack={vi.fn()} />);
  await vi.waitFor(() => expect(container.textContent).toContain(explanation));
  expect(container.textContent).not.toContain("event kind is unrecognized");
  expect(valueApi.getActivityExecutionInspection).not.toHaveBeenCalled();
  expect(api.getWorkflowHistoryPage).not.toHaveBeenCalled();
});
it.each([
  [{ "history.relatedWorkflowExecutionId": "parent/run?exact", "history.childWorkflowId": "older-child" }, "parent/run?exact"],
  [{ "history.childWorkflowId": "legacy-child" }, "legacy-child"]
])("opens the exact generic related run through normal authorized navigation", async (metadata, target) => {
  api.getWorkflowHistoryEvent.mockResolvedValue({ coverage: historyCoverage, event: historyEvent(1, { name: "ChildWorkflowSettled", metadata }), readAt: "now" });
  const navigate = vi.fn();
  render(<HistoryInspection context={context} workflowExecutionId="run" selection={{ kind: "event", id: "event-1" }} onSelect={vi.fn()} onBack={vi.fn()} navigate={navigate} />);
  await vi.waitFor(() => expect(container.textContent).toContain("Open related run →"));
  expect(navigate).not.toHaveBeenCalled(); click("Open related run →");
  expect(navigate).toHaveBeenCalledWith(`/workflows/instances/${encodeURIComponent(target)}?view=timeline`);
  expect(container.querySelector('[aria-label="Copy related run"]')).toBeTruthy();
  expect(api.getWorkflowHistoryEvent).toHaveBeenCalledTimes(1);
});
it("keeps recorded sequence when clocks regress and labels every date transition and unloaded middle range", () => {
  const items = [historyEvent(1, { occurredAt: "2026-11-05T09:00:00Z" }), historyEvent(4, { occurredAt: "2026-11-04T09:00:00Z", authority: "DeliveryObservation" })];
  render(<HistoryEventList items={items} unloadedAfterSequence={3} onSelect={vi.fn()} />);
  expect([...container.querySelectorAll("[data-history-sequence]")].map(row => row.getAttribute("data-history-sequence"))).toEqual(["1", "4"]);
  expect([...container.querySelectorAll(".wf-history-date")].map(row => row.textContent)).toEqual(items.map(item => historyDate(item.occurredAt)));
  expect(container.textContent).toContain("Earlier snapshot history is not fully loaded"); expect(container.textContent).toContain("Recorded delivery observation");
  expect(historyAuthorityLabel("Unspecified")).toBe("Authority unspecified");
});

it.each([null, "2026-11-05T09:10:00Z"])("keeps unknown occurrence out of clock labels and handle durations (%s)", occurredAt => {
  render(<HistoryEventList items={[historyEvent(1), historyEvent(2, { name: "BookmarkConsumed", occurredAt, occurredAtKnown: false })]} onSelect={vi.fn()} />);
  const unknown = container.querySelector("[data-history-event-id='event-2'] time");
  expect(unknown?.textContent).toBe("Time unknown");
  expect(unknown?.hasAttribute("datetime")).toBe(false);
  expect(container.textContent).toContain("Occurrence time unknown");
  expect(container.textContent).not.toContain("Handle lifetime");
});

it("keeps unknown occurrence distinct from the independently recorded event instant", async () => {
  api.getWorkflowHistoryEvent.mockResolvedValue({ coverage: historyCoverage,
    event: historyEvent(1, { occurredAt: "1999-01-01T00:00:00Z", occurredAtKnown: false, recordedAt: "2026-11-13T10:00:00Z" }), readAt: "now" });
  render(<HistoryInspection context={context} workflowExecutionId="run" selection={{ kind: "event", id: "event-1" }} onSelect={vi.fn()} onBack={vi.fn()} />);
  await vi.waitFor(() => expect(container.textContent).toContain("OccurredNot recorded"));
  expect(container.textContent).toContain("2026-11-13T10:00:00Z");
  expect(container.textContent).not.toContain("1999");
});
it("does not claim an empty search is globally complete while another scanned range remains", async () => {
  api.getWorkflowHistoryPage.mockResolvedValue(historyPage([], { nextContinuationToken: "next" }));
  render(<RunHistoryTimeline context={context} workflowExecutionId="run" filters={{ ...defaultHistoryFilters, search: "delivery-42" }} onFiltersChange={vi.fn()} onSelectEvent={vi.fn()} />);
  await vi.waitFor(() => expect(container.textContent).toContain("No matching events in this searched range"));
  expect(container.textContent).toContain("Continue searching recorded history"); expect(container.textContent).toContain("more history not loaded");
});
it("submits search explicitly, clears query filters and keeps live/follow toggles independent", async () => {
  const changed = vi.fn();
  function ControlledTimeline() {
    const [filters, setFilters] = useState(defaultHistoryFilters);
    return <RunHistoryTimeline context={context} workflowExecutionId="run" filters={filters}
      onFiltersChange={next => { changed(next); setFilters(next); }} onSelectEvent={vi.fn()} />;
  }
  render(<ControlledTimeline />);
  await vi.waitFor(() => expect(api.getWorkflowHistoryPage).toHaveBeenCalledTimes(1));
  const filterButton = container.querySelector<HTMLButtonElement>('button[aria-label="Filter events"]')!;
  vi.spyOn(filterButton, "getBoundingClientRect").mockReturnValue(new DOMRect(16, 16, 28, 28));
  flushSync(() => filterButton.click());
  const filterDialog = document.body.querySelector<HTMLElement>('[role="dialog"][aria-label="Filter events"]')!;
  expect(filterDialog).toBeTruthy();
  const input = filterDialog.querySelector<HTMLInputElement>('[role="searchbox"][aria-label="Search recorded events"]')!;
  flushSync(() => {
    Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, "value")!.set!.call(input, "  bookmark-42  ");
    input.dispatchEvent(new Event("input", { bubbles: true }));
  });
  expect(changed).not.toHaveBeenCalled(); expect(api.getWorkflowHistoryPage).toHaveBeenCalledTimes(1);
  flushSync(() => [...filterDialog.querySelectorAll("button")].find(button => button.textContent === "Search")!.click());
  await vi.waitFor(() => expect(changed).toHaveBeenLastCalledWith({ ...defaultHistoryFilters, search: "bookmark-42" }));
  await vi.waitFor(() => expect(api.getWorkflowHistoryPage.mock.calls.at(-1)?.[2].search).toBe("bookmark-42"));
  flushSync(() => [...filterDialog.querySelectorAll("button")].find(button => button.textContent === "Clear filters")!.click());
  await vi.waitFor(() => expect(changed).toHaveBeenLastCalledWith(defaultHistoryFilters));
  const category = filterDialog.querySelector<HTMLSelectElement>('[aria-label="History category"]')!;
  flushSync(() => { category.value = "BookmarkLifecycle"; category.dispatchEvent(new Event("change", { bubbles: true })); });
  await vi.waitFor(() => expect(api.getWorkflowHistoryPage.mock.calls.at(-1)?.[2].category).toBe("BookmarkLifecycle"));
  const changesBeforeToggles = changed.mock.calls.length;
  flushSync(() => container.querySelector<HTMLButtonElement>('button[aria-label="Pause live updates"]')!.click());
  expect(container.querySelector<HTMLButtonElement>('button[aria-label="Resume live updates"]')?.getAttribute("aria-pressed")).toBe("false");
  flushSync(() => container.querySelector<HTMLButtonElement>('button[aria-label="Follow latest"]')!.click());
  expect(container.querySelector<HTMLButtonElement>('button[aria-label="Following latest"]')?.getAttribute("aria-pressed")).toBe("true");
  expect(scrollIntoView).toHaveBeenCalledWith({ block: "nearest" });
  expect(changed).toHaveBeenCalledTimes(changesBeforeToggles);
  expect(valueApi.getActivityExecutionInspection).not.toHaveBeenCalled(); expect(valueApi.getActivityExecutionValuePayload).not.toHaveBeenCalled();
});
it("discloses long open handles as waits for a stimulus and separates elapsed from active execution", async () => {
  const item = historyBookmark({ eligibility: "eligible", bookmark: { ...historyBookmark().bookmark, createdAt: "2026-11-03T09:00:00Z" } });
  api.listWorkflowHistoryBookmarks.mockResolvedValue(bookmarkPage({ items: [item] }));
  render(<RunHistorySummary context={context} instance={{ workflowExecutionId: "run", status: "Suspended", startedAt: "2026-11-03T09:00:00Z" } as WorkflowInstanceSummary} name="Approval" activities={[{ activityExecutionId: "activity-1", status: "Suspended", activityType: "Elsa.CreateUserTask" } as ActivityExecutionStateSummary]} activitiesLimited={false} onBookmark={vi.fn()} enabled />);
  await vi.waitFor(() => expect(container.textContent).toContain("Waiting at last observation"));
  expect(container.textContent).toContain("User Task Completed"); expect(container.textContent).toContain("Handle open for"); expect(container.textContent).toContain("Elapsed includes waiting");
});

it("updates mounted waiting-summary and bookmark dates without refetching or changing retained instants", async () => {
  const instant = "2026-07-15T23:30:00Z";
  const item = historyBookmark({ eligibility: "eligible", bookmark: { ...historyBookmark().bookmark, createdAt: instant } });
  const retained = bookmarkPage({ items: [item], readAt: instant });
  api.listWorkflowHistoryBookmarks.mockResolvedValue(retained);
  const expected = (zone: string, offset: string) => `${new Intl.DateTimeFormat(undefined, { timeZone: zone, dateStyle: "medium", timeStyle: "medium" }).format(new Date(instant))} UTC${offset}`;
  setStudioTimeZonePreference("Europe/Amsterdam");
  try {
    render(<><RunHistorySummary context={context} instance={{ workflowExecutionId: "run", status: "Suspended", startedAt: instant } as WorkflowInstanceSummary} name="Approval" activities={[{ activityExecutionId: "activity-1", status: "Suspended" } as ActivityExecutionStateSummary]} activitiesLimited={false} onBookmark={vi.fn()} enabled />
      <ActivityBookmarkHistory context={context} workflowExecutionId="run" activityExecutionId="activity-1" onSelect={vi.fn()} /></>);
    await vi.waitFor(() => expect(container.querySelector(".wf-history-run-summary")?.textContent).toContain(expected("Europe/Amsterdam", "+02:00")));
    expect(container.querySelector(".wf-history-bookmark-record")?.textContent).toContain(expected("Europe/Amsterdam", "+02:00"));
    const reads = api.listWorkflowHistoryBookmarks.mock.calls.length;
    flushSync(() => setStudioTimeZonePreference("UTC"));
    expect(container.querySelector(".wf-history-run-summary")?.textContent).toContain(expected("UTC", "+00:00"));
    expect(container.querySelector(".wf-history-bookmark-record")?.textContent).toContain(expected("UTC", "+00:00"));
    expect(api.listWorkflowHistoryBookmarks).toHaveBeenCalledTimes(reads);
    expect(retained.readAt).toBe(instant); expect(item.bookmark.createdAt).toBe(instant);
  } finally { flushSync(() => setStudioTimeZonePreference("browser")); }
});


it("separates current capture/source availability from the historically captured prefix and keeps unknown settlement explicit", () => {
  render(<HistoryCoverage coverage={{ ...historyCoverage, captureAvailable: false, captureLimitation: "Current writer unavailable", sourceHistoryPending: null, sourceHistoryLimitation: "Timer responsibility cannot be inspected" }} readAt="2026-11-05T09:02:00Z" scopeComplete={false} scopeLimitation="Ancestor unavailable" />);
  expect(container.textContent).toContain("History available from run start");
  expect(container.textContent).toContain("Unavailable now; recorded history remains separate");
  expect(container.textContent).toContain("Cannot establish source settlement");
  expect(container.textContent).toContain("Ancestor unavailable"); expect(container.textContent).toContain("Timer responsibility cannot be inspected");
  expect(container.textContent).not.toContain("capture was disabled");
});

it.each([
  { firstSequence: 0, lastSequence: 0, purgedThroughSequence: 0, expected: "No retained events" },
  { firstSequence: 75, lastSequence: 74, purgedThroughSequence: 74, expected: "No retained events" },
  { firstSequence: 3, lastSequence: 3, purgedThroughSequence: 2, expected: "3–3" },
  { firstSequence: 1, lastSequence: 100, purgedThroughSequence: 0, expected: "1–100" },
])("describes the retained event range truthfully at $firstSequence/$lastSequence", ({ expected, ...range }) => {
  render(<HistoryCoverage coverage={{ ...historyCoverage, ...range, settledSequence: range.lastSequence }} />);
  const valueFor = (label: string) => Array.from(container.querySelectorAll("dt")).find(item => item.textContent === label)?.nextElementSibling?.textContent;
  expect(valueFor("Available positions")).toBe(expected);
  expect(valueFor("Settled through")).toContain(String(range.lastSequence));
  if (range.purgedThroughSequence > 0) expect(valueFor("Purged through")).toBe(String(range.purgedThroughSequence));
});

it.each(["unsupported", "invalid"] as const)("does not invent an available range for %s history", state => {
  render(<HistoryCoverage coverage={{ ...historyCoverage, state, firstSequence: 0, lastSequence: 0, settledSequence: 0 }} />);
  const label = Array.from(container.querySelectorAll("dt")).find(item => item.textContent === "Available positions");
  expect(label?.nextElementSibling?.textContent).toBe("Not available");
});

it.each(["__proto__", "constructor", "toString"])("keeps inherited object keys as unknown event kinds (%s)", async name => {
  const event = historyEvent(1, { name });
  expect(isKnownHistoryEvent(event)).toBe(false);
  const label = historyEventLabel(event);
  expect(typeof label).toBe("string");
  render(<HistoryEventList items={[event]} onSelect={vi.fn()} />);
  expect(container.textContent).toContain(label);
  api.getWorkflowHistoryEvent.mockResolvedValue({ coverage: historyCoverage, event, readAt: "now" });
  render(<HistoryInspection context={context} workflowExecutionId="run" selection={{ kind: "event", id: "event-1" }} onSelect={vi.fn()} onBack={vi.fn()} />);
  await vi.waitFor(() => expect(container.textContent).toContain("event kind is unrecognized"));
  expect(container.textContent).toContain(name);
  expect(valueApi.getActivityExecutionValuePayload).not.toHaveBeenCalled();
});


it("waits for the exact recorded value action and keeps an earlier phase distinct from a later input with the same name", async () => {
  api.getWorkflowHistoryEvent.mockResolvedValue({ coverage: historyCoverage, event: historyEvent(1, { metadata: { "history.valueEvidenceIds": '["early-value"]', "history.valuePhase": "invoke", "history.valueEvaluationId": "evaluation-1" } }), readAt: "now" });
  const snapshot = { name: "Response", subject: "ActivityInput", capturedAt: "2026-11-05T09:00:00Z", captureMode: "DiagnosticSnapshot", captureState: "diagnosticSnapshotCaptured", accessState: "visible", phase: "invoke", sequence: 1, metadata: {} };
  valueApi.getActivityExecutionInspection.mockResolvedValue({ workflowExecutionId: "run", activityExecutionId: "activity-1", valueSnapshots: [
    { ...snapshot, evidenceId: "early-value", snapshot: { kind: "string", preview: "Earlier captured response" } },
    { ...snapshot, evidenceId: "later-value", phase: "resume", sequence: 2, snapshot: { kind: "string", preview: "Later captured response" } }
  ] });
  render(<HistoryInspection context={context} workflowExecutionId="run" selection={{ kind: "event", id: "event-1" }} onSelect={vi.fn()} onBack={vi.fn()} />);
  await vi.waitFor(() => expect(container.textContent).toContain("Inspect recorded value"));
  expect(valueApi.getActivityExecutionInspection).not.toHaveBeenCalled(); expect(valueApi.getActivityExecutionValuePayload).not.toHaveBeenCalled();
  click("Inspect recorded value");
  await vi.waitFor(() => expect(container.textContent).toContain("Earlier captured response"));
  expect(container.textContent).not.toContain("Later captured response");
  expect(container.querySelector("[aria-label='Recorded value Data']")?.textContent).toContain("invoke");
  expect(valueApi.getActivityExecutionInspection).toHaveBeenCalledWith(context, "run", "activity-1", expect.any(AbortSignal));
});

it("reports an unavailable old value reference without substituting the current evaluation", async () => {
  api.getWorkflowHistoryEvent.mockResolvedValue({ coverage: historyCoverage, event: historyEvent(1, { metadata: { "history.valueEvidenceIds": '["purged-value"]' } }), readAt: "now" });
  valueApi.getActivityExecutionInspection.mockResolvedValue({ workflowExecutionId: "run", activityExecutionId: "activity-1", valueSnapshots: [
    { evidenceId: "latest-value", name: "Response", snapshot: { kind: "string", preview: "Current response must not substitute" } }
  ] });
  render(<HistoryInspection context={context} workflowExecutionId="run" selection={{ kind: "event", id: "event-1" }} onSelect={vi.fn()} onBack={vi.fn()} />);
  await vi.waitFor(() => expect(container.textContent).toContain("Inspect recorded value")); click("Inspect recorded value");
  await vi.waitFor(() => expect(container.textContent).toContain("This exact captured observation is unavailable"));
  expect(container.textContent).not.toContain("Current response must not substitute"); expect(valueApi.getActivityExecutionValuePayload).not.toHaveBeenCalled();
});


it("searches causal successors only on request and excludes matching text without an exact causal reference", async () => {
  api.getWorkflowHistoryPage.mockResolvedValue(historyPage([
    historyEvent(2, { causation: { historyEventId: "event-1" } }),
    historyEvent(3, { causation: { historyEventId: "other-event" }, metadata: { "history.status": "event-1" } })
  ], { nextContinuationToken: "more-causal-range" }));
  render(<HistoryInspection context={context} workflowExecutionId="run" selection={{ kind: "event", id: "event-1" }} onSelect={vi.fn()} onBack={vi.fn()} />);
  await vi.waitFor(() => expect(container.textContent).toContain("Find causal successors")); expect(api.getWorkflowHistoryPage).not.toHaveBeenCalled();
  click("Find causal successors");
  await vi.waitFor(() => expect(container.querySelector("[data-history-event-id='event-2']")).toBeTruthy());
  expect(container.querySelector("[data-history-event-id='event-3']")).toBeNull();
  expect(container.textContent).toContain("Continue searching causal history");
  expect(api.getWorkflowHistoryPage.mock.calls[0][2].search).toBe("event-1");
});

it("refreshes the retained exact bookmark on checkpoint signals and explicit request, coalescing in-flight reads without changing selection", async () => {
  const active = { coverage: historyCoverage, bookmark: historyBookmark({ eligibility: "eligible" }), readAt: "2026-11-05T09:02:00Z" };
  const consumed = { coverage: historyCoverage, bookmark: historyBookmark({ status: "Consumed", eligibility: "not-active", endedAt: "2026-11-05T09:03:00Z", eligibilityObservedAt: "2026-11-05T09:03:01Z" }), readAt: "2026-11-05T09:03:01Z" };
  let complete!: (value: typeof consumed) => void;
  api.getWorkflowHistoryBookmark.mockResolvedValueOnce(active).mockImplementationOnce(() => new Promise(resolve => { complete = resolve; })).mockResolvedValue(consumed);
  const select = vi.fn();
  const element = (refreshKey: number) => <HistoryInspection context={context} workflowExecutionId="run" selection={{ kind: "bookmark", id: "bookmark-1" }} refreshKey={refreshKey} onSelect={select} onBack={vi.fn()} />;
  render(element(0)); await vi.waitFor(() => expect(container.textContent).toContain("current eligibility: Eligible"));
  render(element(1)); await vi.waitFor(() => expect(api.getWorkflowHistoryBookmark).toHaveBeenCalledTimes(2));
  const inFlight = api.getWorkflowHistoryBookmark.mock.calls[1][3] as AbortSignal;
  render(element(2)); expect(inFlight.aborted).toBe(false); expect(api.getWorkflowHistoryBookmark).toHaveBeenCalledTimes(2);
  expect(container.textContent).toContain("previous recorded observation"); expect(container.textContent).toContain("current eligibility: Eligible");
  complete(consumed); await vi.waitFor(() => expect(api.getWorkflowHistoryBookmark).toHaveBeenCalledTimes(3));
  await vi.waitFor(() => expect(container.textContent).toContain("current eligibility: Not active"));
  await vi.waitFor(() => expect([...container.querySelectorAll<HTMLButtonElement>("button")].find(button => button.textContent === "Refresh bookmark observation")?.disabled).toBe(false));
  click("Refresh bookmark observation"); await vi.waitFor(() => expect(api.getWorkflowHistoryBookmark).toHaveBeenCalledTimes(4));
  expect(select).not.toHaveBeenCalled(); expect(api.getWorkflowHistoryBookmark.mock.calls.every(call => call[1] === "run" && call[2] === "bookmark-1")).toBe(true);
});

it("retains individually observed bookmark pages during a bounded first-page refresh and replaces old pages only on success", async () => {
  const second = historyBookmark({ bookmark: { ...historyBookmark().bookmark, identity: { ...historyBookmark().bookmark.identity, bookmarkId: "older-loaded-page" } }, firstRecordedSequence: 2, eligibilityObservedAt: "2026-11-05T09:04:00Z" });
  let complete!: (value: RuntimeHistoryBookmarkPage) => void;
  api.listWorkflowHistoryBookmarks.mockResolvedValueOnce(bookmarkPage({ nextContinuationToken: "second" }))
    .mockResolvedValueOnce(bookmarkPage({ items: [second], readAt: "2026-11-05T09:04:00Z" }))
    .mockImplementationOnce(() => new Promise(resolve => { complete = resolve; }));
  render(<ActivityBookmarkHistory context={context} workflowExecutionId="run" activityExecutionId="activity-1" onSelect={vi.fn()} />);
  await vi.waitFor(() => expect(container.textContent).toContain("bookmark-1")); click("Load more bookmarks");
  await vi.waitFor(() => expect(container.textContent).toContain("older-loaded-page")); click("Refresh bookmarks");
  await vi.waitFor(() => expect(api.listWorkflowHistoryBookmarks).toHaveBeenCalledTimes(3));
  expect(api.listWorkflowHistoryBookmarks.mock.calls[2][2].continuationToken).toBeNull();
  expect(container.textContent).toContain("older-loaded-page"); await vi.waitFor(() => expect(container.textContent).toContain("Previously loaded observations remain visible"));
  expect(container.textContent).not.toContain("No bookmarks recorded");
  complete(bookmarkPage({ items: [historyBookmark({ status: "Consumed", eligibility: "not-active" })] }));
  await vi.waitFor(() => expect(container.textContent).not.toContain("older-loaded-page"));
  expect(container.textContent).toContain("Consumed"); expect(container.textContent).toContain("loaded handles retain their individual observation times");
});

it("keeps503 bookmark observations but stops a rejected continuation until explicit first-page refresh", async () => {
  vi.useFakeTimers();
  try {
    const second = historyBookmark({ bookmark: { ...historyBookmark().bookmark,
      identity: { ...historyBookmark().bookmark.identity, bookmarkId: "second-page-handle" } }, firstRecordedSequence: 2 });
    api.listWorkflowHistoryBookmarks.mockResolvedValueOnce(bookmarkPage({ nextContinuationToken: "second" }))
      .mockResolvedValueOnce(bookmarkPage({ items: [second] }))
      .mockRejectedValueOnce(Object.assign(new Error("temporary"), { status: 503 }))
      .mockRejectedValueOnce(Object.assign(new Error("cursor changed"), { status: 400 }))
      .mockResolvedValue(bookmarkPage({ items: [historyBookmark({ status: "Consumed", eligibility: "not-active" })] }));
    render(<ActivityBookmarkHistory context={context} workflowExecutionId="run" activityExecutionId="activity-1" onSelect={vi.fn()} />);
    await vi.waitFor(() => expect(container.textContent).toContain("Load more bookmarks")); click("Load more bookmarks");
    await vi.waitFor(() => expect(container.textContent).toContain("second-page-handle"));
    await vi.advanceTimersByTimeAsync(5000);
    await vi.waitFor(() => expect(container.textContent).toContain("temporary"));
    expect(container.textContent).toContain("second-page-handle");
    await vi.advanceTimersByTimeAsync(5000);
    await vi.waitFor(() => expect(container.textContent).toContain("continuation is invalid"));
    expect(container.textContent).not.toContain("second-page-handle");
    await vi.advanceTimersByTimeAsync(10000); expect(api.listWorkflowHistoryBookmarks).toHaveBeenCalledTimes(4);
    click("Refresh bookmarks"); await vi.waitFor(() => expect(container.textContent).toContain("Consumed"));
    expect(api.listWorkflowHistoryBookmarks.mock.calls[4][2].continuationToken).toBeNull();
  } finally { vi.useRealTimers(); }
});

it("shows one pending batch without enabling continuous Follow latest or moving for the next arrival", async () => {
  vi.useFakeTimers();
  try {
    api.getWorkflowHistoryPage.mockResolvedValueOnce(historyPage())
      .mockResolvedValueOnce(historyPage([historyEvent(4)], { upperSequence: 4, scannedThroughSequence: 4, catchUpToken: "after-4" }))
      .mockResolvedValueOnce(historyPage([], { upperSequence: 4, scannedThroughSequence: 4, catchUpToken: "after-4" }))
      .mockResolvedValueOnce(historyPage([historyEvent(5)], { upperSequence: 5, scannedThroughSequence: 5, catchUpToken: "after-5" }))
      .mockResolvedValue(historyPage([]));
    render(<RunHistoryTimeline context={context} workflowExecutionId="run" filters={defaultHistoryFilters} onFiltersChange={vi.fn()} onSelectEvent={vi.fn()} />);
    await vi.waitFor(() => expect(container.querySelector("[data-history-event-id='event-1']")).toBeTruthy());
    await vi.advanceTimersByTimeAsync(2000);
    await vi.waitFor(() => expect(container.textContent).toContain("1 new recorded events · Show"));
    click("1 new recorded events · Show");
    await vi.advanceTimersByTimeAsync(20);
    await vi.waitFor(() => expect(container.querySelector("[data-history-event-id='event-4']")).toBeTruthy());
    expect(container.querySelector<HTMLButtonElement>('button[aria-label="Follow latest"]')?.getAttribute("aria-pressed")).toBe("false");
    await vi.waitFor(() => expect(api.getWorkflowHistoryPage).toHaveBeenCalledTimes(3));
    scrollIntoView.mockClear();
    await vi.advanceTimersByTimeAsync(2000);
    await vi.waitFor(() => expect(container.textContent).toContain("1 new recorded events · Show"));
    expect(container.querySelector("[data-history-event-id='event-5']")).toBeNull();
    expect(scrollIntoView).not.toHaveBeenCalled();
  } finally { vi.useRealTimers(); }
});

it.each(["event", "bookmark"] as const)("does not reclaim newer manual focus when an exact %s read completes", async kind => {
  let complete!: (value: unknown) => void;
  const read = kind === "bookmark" ? api.getWorkflowHistoryBookmark : api.getWorkflowHistoryEvent;
  read.mockImplementation(() => new Promise(resolve => { complete = resolve; }));
  render(<><input aria-label="Other history control" /><HistoryInspection context={context} workflowExecutionId="run"
    selection={{ kind, id: `${kind}-1` }} onSelect={vi.fn()} onBack={vi.fn()} /></>);
  await vi.waitFor(() => expect(read).toHaveBeenCalled());
  const other = container.querySelector<HTMLInputElement>("input")!;
  other.focus(); expect(document.activeElement).toBe(other);
  complete(kind === "bookmark" ? { coverage: historyCoverage, bookmark: historyBookmark(), readAt: "now" }
    : { coverage: historyCoverage, event: historyEvent(), readAt: "now" });
  await vi.waitFor(() => expect(container.textContent).toContain(kind === "bookmark" ? "Inspect creation event" : "Recorded position"));
  expect(document.activeElement).toBe(other);
  expect(scrollIntoView).not.toHaveBeenCalled();
});
it("focuses the loaded exact bookmark when the original navigation intent is unchanged", async () => {
  let complete!: (value: unknown) => void;
  api.getWorkflowHistoryBookmark.mockImplementation(() => new Promise(resolve => { complete = resolve; }));
  render(<HistoryInspection context={context} workflowExecutionId="run" selection={{ kind: "bookmark", id: "bookmark-1" }} onSelect={vi.fn()} onBack={vi.fn()} />);
  await vi.waitFor(() => expect(api.getWorkflowHistoryBookmark).toHaveBeenCalled());
  complete({ coverage: historyCoverage, bookmark: historyBookmark(), readAt: "now" });
  await vi.waitFor(() => expect(document.activeElement).toBe(container.querySelector("h3")));
  expect(scrollIntoView).toHaveBeenCalledWith({ block: "start", inline: "nearest" });
});

it("keeps healthy timeline chrome minimal with toolbar popovers, active filter chips and Show all reveal", async () => {
  const scheduled = historyEvent(2, { name: "ActivityScheduled", historyEventId: "scheduled-2" });
  api.getWorkflowHistoryPage.mockResolvedValue(historyPage([historyEvent(1), scheduled]));
  const changed = vi.fn();
  function Controlled() {
    const [filters, setFilters] = useState(defaultHistoryFilters);
    return <RunHistoryTimeline context={context} workflowExecutionId="run" filters={filters}
      selectedEventId="scheduled-2" selectedEvent={scheduled}
      overviewContent={<div>Overview body</div>}
      onFiltersChange={next => { changed(next); setFilters(next); }} onSelectEvent={vi.fn()} />;
  }
  render(<Controlled />);
  await vi.waitFor(() => expect(container.querySelector("[data-history-event-id='event-1']")).toBeTruthy());

  // Healthy coverage is tucked into the footer popover rather than an inline banner.
  expect(container.querySelector(".wf-history-coverage")).toBeNull();
  const coverageBtn = container.querySelector<HTMLButtonElement>('button[aria-label="Recording coverage"]')!;
  expect(coverageBtn).toBeTruthy();
  vi.spyOn(coverageBtn, "getBoundingClientRect").mockReturnValue(new DOMRect(16, 16, 24, 24));
  flushSync(() => coverageBtn.click());
  expect(document.body.querySelector('[role="dialog"][aria-label="Recording coverage"]')?.textContent).toContain("History available from run start");
  flushSync(() => document.dispatchEvent(new KeyboardEvent("keydown", { key: "Escape", bubbles: true })));
  expect(document.body.querySelector('[role="dialog"][aria-label="Recording coverage"]')).toBeNull();

  // Overview opens in a toolbar popover.
  const overviewBtn = container.querySelector<HTMLButtonElement>('button[aria-label="Run overview"]')!;
  vi.spyOn(overviewBtn, "getBoundingClientRect").mockReturnValue(new DOMRect(16, 16, 28, 28));
  flushSync(() => overviewBtn.click());
  expect(document.body.querySelector('[role="dialog"][aria-label="Run overview"]')?.textContent).toContain("Overview body");
  flushSync(() => document.dispatchEvent(new KeyboardEvent("keydown", { key: "Escape", bubbles: true })));

  // Hidden selected observation offers a one-click Show all reveal and adds a dismissable filter chip.
  expect(container.querySelector(".wf-playback-selected-observation")?.textContent).toContain("Hidden by filter");
  click("Show all");
  await vi.waitFor(() => expect(changed).toHaveBeenLastCalledWith({ ...defaultHistoryFilters, detail: "all" }));
  expect(container.querySelector(".wf-history-active-filters")?.textContent).toContain("All events");
  click("All events");
  await vi.waitFor(() => expect(changed).toHaveBeenLastCalledWith(defaultHistoryFilters));
});

it("defaults the Events timeline to Lifecycle milestones and switches cleanly across Lifecycle, Highlights, and All", async () => {
  const started = historyEvent(1, { historyEventId: "evt-start", name: "ActivityStarted" });
  const continuation = historyEvent(2, { historyEventId: "evt-cont", name: "ActivityContinuationCompleted" });
  const scheduled = historyEvent(3, { historyEventId: "evt-sched", name: "ActivityScheduled" });
  const completed = historyEvent(4, { historyEventId: "evt-done", name: "ActivityCompleted" });
  api.getWorkflowHistoryPage.mockResolvedValue(historyPage([started, continuation, scheduled, completed]));

  function Controlled() {
    const [filters, setFilters] = useState(defaultHistoryFilters);
    return <RunHistoryTimeline context={context} workflowExecutionId="run" filters={filters}
      onFiltersChange={setFilters} onSelectEvent={vi.fn()} />;
  }

  render(<Controlled />);
  await vi.waitFor(() => expect(container.querySelectorAll(".wf-history-event")).toHaveLength(2));
  expect(container.querySelector("[data-history-event-id='evt-start']")).toBeTruthy();
  expect(container.querySelector("[data-history-event-id='evt-done']")).toBeTruthy();
  expect(container.querySelector("[data-history-event-id='evt-cont']")).toBeNull();
  expect(container.querySelector("[data-history-event-id='evt-sched']")).toBeNull();

  const detailBar = container.querySelector<HTMLElement>("[aria-label='Event detail level']")!;
  const detailBtn = (label: string) => [...detailBar.querySelectorAll<HTMLButtonElement>("button")].find(b => b.textContent?.trim() === label)!;

  flushSync(() => detailBtn("Highlights").click());
  expect(container.querySelectorAll(".wf-history-event")).toHaveLength(3);
  expect(container.querySelector("[data-history-event-id='evt-cont']")).toBeTruthy();
  expect(container.querySelector("[data-history-event-id='evt-sched']")).toBeNull();

  flushSync(() => detailBtn("All").click());
  expect(container.querySelectorAll(".wf-history-event")).toHaveLength(4);
  expect(container.querySelector("[data-history-event-id='evt-sched']")).toBeTruthy();

  flushSync(() => detailBtn("Lifecycle").click());
  expect(container.querySelectorAll(".wf-history-event")).toHaveLength(2);
});

it("keeps degraded recording coverage visible inline in the timeline", async () => {
  api.getWorkflowHistoryPage.mockResolvedValue(historyPage([historyEvent(1)], {
    coverage: { ...historyCoverage, state: "partial", hasGaps: true, purgedThroughSequence: 3 }
  }));
  render(<RunHistoryTimeline context={context} workflowExecutionId="run" filters={defaultHistoryFilters} onFiltersChange={vi.fn()} onSelectEvent={vi.fn()} />);
  await vi.waitFor(() => expect(container.querySelector(".wf-history-coverage")).toBeTruthy());
  expect(container.querySelector(".wf-history-coverage")?.getAttribute("data-state")).toBe("partial");
});

it("expands journal event details inline, switches between rows, handles Escape, and keeps same-journal causal links inline", async () => {
  const first = historyEvent(1, { historyEventId: "evt-start", name: "ActivityStarted", activityExecutionId: "activity-1" });
  const second = historyEvent(2, {
    historyEventId: "evt-complete",
    name: "ActivityCompleted",
    activityExecutionId: "activity-1",
    bookmarkId: "bookmark-1",
    causation: { historyEventId: "evt-start" }
  });
  api.getWorkflowHistoryPage.mockResolvedValue(historyPage([first, second]));
  api.getWorkflowHistoryEvent.mockImplementation(async (_ctx, _run, id) => ({
    coverage: historyCoverage,
    event: id === "evt-complete" ? second : first,
    readAt: "2026-11-05T09:00:05Z"
  }));
  const onSelectHistory = vi.fn();
  render(<ActivityHistoryJournal context={context} workflowExecutionId="run" activityExecutionId="activity-1" onSelectHistory={onSelectHistory} onActivity={vi.fn()} onOpenTimeline={vi.fn()} />);
  await vi.waitFor(() => expect(container.querySelectorAll(".wf-history-event")).toHaveLength(2));

  const [firstRow, secondRow] = [...container.querySelectorAll<HTMLButtonElement>(".wf-history-event")];
  expect(firstRow.getAttribute("aria-expanded")).toBe("false");
  expect(secondRow.getAttribute("aria-expanded")).toBe("false");

  // Expand the second row inline without invoking external navigation.
  flushSync(() => secondRow.click());
  await vi.waitFor(() => expect(container.querySelector(".wf-history-inspection-inline")?.textContent).toContain("#2"));
  expect(secondRow.getAttribute("aria-expanded")).toBe("true");
  expect(onSelectHistory).not.toHaveBeenCalled();
  expect(container.querySelector(".wf-history-inspection-inline")?.textContent).not.toContain("Back to activity inspection");
  expect(container.querySelector(".wf-history-inspection-inline")?.textContent).not.toContain("Inspect owning execution");

  // Clicking a bookmark action forwards to external history selection.
  click("Inspect bookmark →");
  expect(onSelectHistory).toHaveBeenCalledWith({ kind: "bookmark", id: "bookmark-1" });

  // Clicking a causal link pointing to an event in the same journal expands that row inline instead of navigating away.
  onSelectHistory.mockClear();
  click("Inspect causal event →");
  await vi.waitFor(() => expect(firstRow.getAttribute("aria-expanded")).toBe("true"));
  expect(secondRow.getAttribute("aria-expanded")).toBe("false");
  expect(onSelectHistory).not.toHaveBeenCalled();

  // Pressing Escape inside the expanded detail collapses it and returns focus to the triggering row.
  const detail = container.querySelector<HTMLElement>(".wf-history-event-inline-detail")!;
  flushSync(() => detail.dispatchEvent(new KeyboardEvent("keydown", { key: "Escape", bubbles: true, cancelable: true })));
  expect(firstRow.getAttribute("aria-expanded")).toBe("false");
  expect(container.querySelector(".wf-history-event-inline-detail")).toBeNull();
  await vi.waitFor(() => expect(document.activeElement).toBe(firstRow));
});

it("selects a loaded later Timeline row with its incoming cursor and original filters", async () => {
  const first = historyEvent(1, { name: "ActivityStarted" });
  const last = historyEvent(105, { name: "ActivityCompleted", activityExecutionId: first.activityExecutionId });
  api.getWorkflowHistoryPage.mockResolvedValueOnce(historyPage([first], { nextContinuationToken: "source-2" }))
    .mockResolvedValueOnce(historyPage([last], { nextContinuationToken: "source-3" }));
  const onSelectEvent = vi.fn<(event: RuntimeHistoryEvent, source?: HistoryEventPageSource) => void>();
  const filters = { ...defaultHistoryFilters, search: "selected group", category: "ActivityLifecycle", activityExecutionId: "activity-1" };
  render(<RunHistoryTimeline context={context} workflowExecutionId="run" filters={filters} onFiltersChange={vi.fn()} onSelectEvent={onSelectEvent} />);
  await vi.waitFor(() => expect(container.querySelector(".wf-history-more")).toBeTruthy());
  click("Continue searching recorded history");
  await vi.waitFor(() => expect(container.querySelector(`[data-history-event-id='${last.historyEventId}']`)).toBeTruthy());
  flushSync(() => container.querySelector<HTMLButtonElement>(`[data-history-event-id='${last.historyEventId}']`)!.click());
  const [event, source] = onSelectEvent.mock.calls[0];
  expect(event).toEqual(last);
  expect(source?.request).toEqual({ activityExecutionId: "activity-1", includeDescendants: false, category: "ActivityLifecycle",
    name: "", search: "selected group", limit: 100, continuationToken: "source-2" });
  expect(source?.isCurrent()).toBe(true);
  flushSync(() => window.dispatchEvent(new Event(authSessionEndedEvent)));
  expect(source?.isCurrent()).toBe(false);
  expect(container.querySelector(`[data-history-event-id='${last.historyEventId}']`)).toBeNull();
});

it("rereads the selected page on event inspector mount and refresh and surfaces page scope", async () => {
  const event = historyEvent(105, { name: "ActivityCompleted" });
  const pageSource: HistoryEventPageSource = { event, request: { limit: 100, continuationToken: "source-2" }, isCurrent: () => true };
  const view = { event, coverage: historyCoverage, readAt: "now", pageScope: { scopeComplete: false, scopeLimitation: "Some run scope was not captured." } };
  const preparedEvent = { workflowExecutionId: "run", contextIdentity: runtimeValueContextId(context), historyEventId: event.historyEventId, value: view, pageSource };
  api.getWorkflowHistoryEvent.mockResolvedValueOnce(view).mockRejectedValueOnce({ status: 403 });
  const element = (refreshKey: number) => <HistoryInspection context={context} workflowExecutionId="run" selection={{ kind: "event", id: event.historyEventId }}
    preparedEvent={preparedEvent} onSelect={vi.fn()} refreshKey={refreshKey} />;
  render(element(0));
  await vi.waitFor(() => expect(api.getWorkflowHistoryEvent).toHaveBeenCalledTimes(1));
  expect(api.getWorkflowHistoryEvent).toHaveBeenLastCalledWith(context, "run", event.historyEventId, expect.any(AbortSignal), pageSource);
  await vi.waitFor(() => expect(container.textContent).toContain("Some run scope was not captured."));
  expect(container.querySelector(".wf-history-seq-pill")?.textContent).toBe("#105");
  render(element(1));
  await vi.waitFor(() => expect(container.textContent).toContain("History is unavailable with your current access."));
  expect(api.getWorkflowHistoryEvent).toHaveBeenCalledTimes(2);
  expect(api.getWorkflowHistoryEvent).toHaveBeenLastCalledWith(context, "run", event.historyEventId, expect.any(AbortSignal), pageSource);
  expect(container.querySelector(".wf-history-seq-pill")).toBeNull();
});
