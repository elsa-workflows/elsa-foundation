import { flushSync } from "react-dom";
import { useState } from "react";
import { createRoot, type Root } from "react-dom/client";
import { afterEach, beforeEach, expect, it, vi } from "vitest";
import { setStudioTimeZonePreference, type StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import { ActivityHistoryJournal, HistoryInspection } from "../HistoryInspection";
import { HistoryCoverage, HistoryEventList } from "../historyPresentation";
import { RunHistoryTimeline } from "../RunHistoryTimeline";
import { defaultHistoryFilters } from "../historyLocation";
import { historyCoverage, historyEvent, historyPage } from "./runtimeHistoryFixtures";
const api = vi.hoisted(() => ({ getWorkflowHistoryEvent: vi.fn(), getWorkflowHistoryPage: vi.fn(), supportsWorkflowHistory: vi.fn() }));
vi.mock("../runtimeHistoryApi", async original => ({ ...await original<typeof import("../runtimeHistoryApi")>(), ...api }));
const context = { baseUrl: "https://history.example" } as StudioEndpointContext;
let root: Root, container: HTMLDivElement;
const scrollIntoView = vi.fn();
const originalScrollIntoView = HTMLElement.prototype.scrollIntoView;
function render(ui: React.ReactNode) { flushSync(() => root.render(ui)); }
function click(text: string) { const target = [...container.querySelectorAll("button")].find(item => item.textContent?.includes(text)); expect(target).toBeTruthy(); flushSync(() => target!.click()); }
beforeEach(() => {
  HTMLElement.prototype.scrollIntoView = scrollIntoView;
  vi.resetAllMocks(); api.supportsWorkflowHistory.mockResolvedValue(true); api.getWorkflowHistoryPage.mockResolvedValue(historyPage());
  api.getWorkflowHistoryEvent.mockResolvedValue({ coverage: historyCoverage, event: historyEvent(), readAt: "2026-11-05T09:02:00Z" });
  container = document.createElement("div"); document.body.append(container); root = createRoot(container);
});
afterEach(() => { flushSync(() => root.unmount()); container.remove(); HTMLElement.prototype.scrollIntoView = originalScrollIntoView; vi.restoreAllMocks(); });
it("keeps recorded sequence when clocks regress and labels every date transition and unloaded middle range", () => {
  const items = [historyEvent(1, { occurredAt: "2026-11-05T09:00:00Z" }), historyEvent(4, { occurredAt: "2026-11-04T09:00:00Z" })];
  render(<HistoryEventList items={items} unloadedAfterSequence={3} onSelect={vi.fn()} />);
  expect([...container.querySelectorAll("[data-history-sequence]")].map(row => row.getAttribute("data-history-sequence"))).toEqual(["1", "4"]);
  expect(container.querySelectorAll(".wf-history-date")).toHaveLength(2);
  expect(container.textContent).toContain("Earlier snapshot history is not fully loaded");
});

it("names the offset once per date, and again when the clock changes", () => {
  setStudioTimeZonePreference("Europe/Amsterdam");
  try {
    render(<HistoryEventList onSelect={vi.fn()} items={[historyEvent(1, { occurredAt: "2026-10-25T00:30:00Z" }),
      historyEvent(2, { occurredAt: "2026-10-25T00:31:00Z" }), historyEvent(3, { occurredAt: "2026-10-25T01:30:00Z" })]} />);
    expect([...container.querySelectorAll(".wf-history-date")].map(item => item.textContent?.split(" · ")[1])).toEqual(["UTC+02:00", "UTC+01:00"]);
    const times = [...container.querySelectorAll("time")];
    expect(times.map(item => item.textContent).join()).not.toContain("UTC");
    expect(times[0].title).toContain("UTC+02:00");
  } finally { setStudioTimeZonePreference("browser"); }
});

it("does not claim an empty search is globally complete while another scanned range remains", async () => {
  api.getWorkflowHistoryPage.mockResolvedValue(historyPage([], { nextContinuationToken: "next" }));
  render(<RunHistoryTimeline context={context} workflowExecutionId="run" filters={{ ...defaultHistoryFilters, search: "order-42" }} onFiltersChange={vi.fn()} onSelectEvent={vi.fn()} />);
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
    Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, "value")!.set!.call(input, "  order-42  ");
    input.dispatchEvent(new Event("input", { bubbles: true }));
  });
  expect(changed).not.toHaveBeenCalled(); expect(api.getWorkflowHistoryPage).toHaveBeenCalledTimes(1);
  flushSync(() => [...filterDialog.querySelectorAll("button")].find(button => button.textContent === "Search")!.click());
  await vi.waitFor(() => expect(changed).toHaveBeenLastCalledWith({ ...defaultHistoryFilters, search: "order-42" }));
  await vi.waitFor(() => expect(api.getWorkflowHistoryPage.mock.calls.at(-1)?.[2].search).toBe("order-42"));
  flushSync(() => [...filterDialog.querySelectorAll("button")].find(button => button.textContent === "Clear filters")!.click());
  await vi.waitFor(() => expect(changed).toHaveBeenLastCalledWith(defaultHistoryFilters));
  await vi.waitFor(() => expect(container.querySelector(".wf-history-event")).toBeTruthy());
  const changesBeforeToggles = changed.mock.calls.length;
  flushSync(() => container.querySelector<HTMLButtonElement>('button[aria-label="Pause live updates"]')!.click());
  expect(container.querySelector<HTMLButtonElement>('button[aria-label="Resume live updates"]')?.getAttribute("aria-pressed")).toBe("false");
  flushSync(() => container.querySelector<HTMLButtonElement>('button[aria-label="Follow latest"]')!.click());
  expect(container.querySelector<HTMLButtonElement>('button[aria-label="Following latest"]')?.getAttribute("aria-pressed")).toBe("true");
  expect(scrollIntoView).toHaveBeenCalledWith({ block: "nearest" });
  expect(changed).toHaveBeenCalledTimes(changesBeforeToggles);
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

it("shows an event with its copyable technical identity and opens the execution that owns it", async () => {
  api.getWorkflowHistoryEvent.mockResolvedValue({ coverage: historyCoverage, readAt: "2026-11-05T09:02:00Z",
    event: historyEvent(2, { name: "ActivityCompleted", commitId: "commit-1", metadata: { "history.outcomeNames": "Done" } }) });
  const activity = vi.fn();
  render(<HistoryInspection context={context} workflowExecutionId="run" selection={{ id: "event-2" }} onBack={vi.fn()} onActivity={activity} />);
  await vi.waitFor(() => expect(container.querySelector("h3")?.textContent).toBe("Activity completed"));
  expect(container.textContent).toContain("Recorded outcomesDone");
  const technical = container.querySelector<HTMLDetailsElement>(".wf-history-technical")!;
  expect(technical.open).toBe(false);
  expect(technical.textContent).toContain("Atomic commit groupcommit-1");
  expect(technical.querySelector('[aria-label="Copy event id"]')).toBeTruthy();
  click("Inspect owning execution");
  expect(activity).toHaveBeenLastCalledWith("activity-1");
});

it("shows the cancellation of a run without naming an activity", async () => {
  const cancelled = historyEvent(3, { name: "RunCancelled", activityExecutionId: null, executableNodeId: null });
  api.getWorkflowHistoryEvent.mockResolvedValue({ coverage: historyCoverage, event: cancelled, readAt: "2026-11-05T09:02:00Z" });
  render(<><HistoryEventList items={[cancelled]} onSelect={vi.fn()} />
    <HistoryInspection context={context} workflowExecutionId="run" selection={{ id: "event-3" }} onActivity={vi.fn()} onFocusTimeline={vi.fn()} /></>);
  await vi.waitFor(() => expect(container.querySelector("h3")?.textContent).toBe("Run cancelled"));
  expect(container.querySelector(".wf-history-event-body")?.textContent).toBe("Run cancelled");
  expect(container.textContent).not.toMatch(/Activity node|Activity execution|Inspect owning execution|Focus this execution/);
});

it("says nothing about coverage when the whole history was recorded", () => {
  render(<><HistoryCoverage coverage={historyCoverage} readAt="2026-11-05T09:02:00Z" />
    <HistoryCoverage variant="disclosure" coverage={historyCoverage} readAt="2026-11-05T09:02:00Z" /></>);
  expect(container.textContent).toBe("");
});

it("names what is missing when the start of the history was removed", () => {
  render(<HistoryCoverage readAt="2026-11-05T09:02:00Z" coverage={{ ...historyCoverage, state: "partial",
    limitation: "The start of this run's history was removed.", firstSequence: 3, purgedThroughSequence: 2 }} />);
  const valueFor = (label: string) => [...container.querySelectorAll("dt")].find(item => item.textContent === label)?.nextElementSibling?.textContent;
  expect(container.textContent).toContain("Partial recorded history.The start of this run's history was removed.");
  expect(valueFor("Available positions")).toBe("3–3");
  expect(valueFor("Purged through")).toBe("2");
});

it("reports an incomplete execution scope without calling the recording partial", () => {
  render(<HistoryCoverage coverage={historyCoverage} readAt="2026-11-05T09:02:00Z" scopeComplete={false}
    scopeLimitation="Some descendant activity history is unavailable." />);
  expect(container.textContent).toContain("This execution scope is incomplete.Some descendant activity history is unavailable.");
  expect(container.textContent).not.toContain("Partial recorded history.");
});

it("does not invent an available range for a host without durable history", () => {
  render(<HistoryCoverage coverage={{ ...historyCoverage, state: "unsupported", firstSequence: 0, lastSequence: 0 }} readAt="2026-11-05T09:02:00Z" />);
  const label = [...container.querySelectorAll("dt")].find(item => item.textContent === "Available positions");
  expect(label?.nextElementSibling?.textContent).toBe("Not available");
  expect(container.textContent).toContain("This host does not support durable history.");
});

it("does not reclaim newer manual focus when an exact event read completes", async () => {
  let complete!: (value: unknown) => void;
  api.getWorkflowHistoryEvent.mockImplementation(() => new Promise(resolve => { complete = resolve; }));
  render(<><input aria-label="Other history control" /><HistoryInspection context={context} workflowExecutionId="run" selection={{ id: "event-1" }} onBack={vi.fn()} /></>);
  await vi.waitFor(() => expect(api.getWorkflowHistoryEvent).toHaveBeenCalled());
  const other = container.querySelector<HTMLInputElement>("input")!;
  other.focus();
  complete({ coverage: historyCoverage, event: historyEvent(), readAt: "2026-11-05T09:02:00Z" });
  await vi.waitFor(() => expect(container.textContent).toContain("Recorded position"));
  expect(document.activeElement).toBe(other);
  expect(scrollIntoView).not.toHaveBeenCalled();
});

it("focuses the loaded event when the original navigation intent is unchanged", async () => {
  render(<HistoryInspection context={context} workflowExecutionId="run" selection={{ id: "event-1" }} onBack={vi.fn()} />);
  await vi.waitFor(() => expect(document.activeElement).toBe(container.querySelector("h3")));
  expect(scrollIntoView).toHaveBeenCalledWith({ block: "start", inline: "nearest" });
});

it("keeps the run overview in a toolbar popover and the partial coverage and a selection outside the list visible", async () => {
  api.getWorkflowHistoryPage.mockResolvedValue(historyPage(undefined, { coverage: { ...historyCoverage, state: "partial" } }));
  render(<RunHistoryTimeline context={context} workflowExecutionId="run" filters={defaultHistoryFilters} selectedEventId="event-9"
    selectedEvent={historyEvent(9, { name: "ActivityCompleted" })} overviewContent={<div>Overview body</div>} onFiltersChange={vi.fn()} onSelectEvent={vi.fn()} />);
  await vi.waitFor(() => expect(container.querySelector("[data-history-event-id='event-1']")).toBeTruthy());
  expect(container.querySelector(".wf-history-coverage")?.getAttribute("data-state")).toBe("partial");
  expect(container.querySelector(".wf-playback-selected-observation")?.textContent).toContain("Not in this list");

  const overview = container.querySelector<HTMLButtonElement>('button[aria-label="Run overview"]')!;
  vi.spyOn(overview, "getBoundingClientRect").mockReturnValue(new DOMRect(16, 16, 28, 28));
  flushSync(() => overview.click());
  const popover = () => document.body.querySelector('[role="dialog"][aria-label="Run overview"]');
  expect(popover()?.textContent).toContain("Overview body");
  flushSync(() => document.dispatchEvent(new KeyboardEvent("keydown", { key: "Escape", bubbles: true })));
  expect(popover()).toBeNull();
});

it("expands journal event details inline, switches between rows and returns focus on Escape", async () => {
  const first = historyEvent(1), second = historyEvent(2, { name: "ActivityCompleted" });
  api.getWorkflowHistoryPage.mockResolvedValue(historyPage([first, second]));
  api.getWorkflowHistoryEvent.mockImplementation(async (_context, _run, id) => ({
    coverage: historyCoverage, event: id === "event-2" ? second : first, readAt: "2026-11-05T09:00:05Z"
  }));
  render(<ActivityHistoryJournal context={context} workflowExecutionId="run" activityExecutionId="activity-1" onActivity={vi.fn()} onOpenTimeline={vi.fn()} />);
  await vi.waitFor(() => expect(container.querySelectorAll(".wf-history-event")).toHaveLength(2));
  const [firstRow, secondRow] = [...container.querySelectorAll<HTMLButtonElement>(".wf-history-event")];
  const inline = () => container.querySelector(".wf-history-inspection-inline");

  flushSync(() => secondRow.click());
  await vi.waitFor(() => expect(inline()?.textContent).toContain("#2"));
  expect(secondRow.getAttribute("aria-expanded")).toBe("true");
  expect(inline()?.textContent).not.toContain("Back to activity inspection");
  expect(inline()?.textContent).not.toContain("Inspect owning execution");

  flushSync(() => firstRow.click());
  await vi.waitFor(() => expect(inline()?.textContent).toContain("#1"));
  expect(secondRow.getAttribute("aria-expanded")).toBe("false");

  flushSync(() => inline()!.dispatchEvent(new KeyboardEvent("keydown", { key: "Escape", bubbles: true, cancelable: true })));
  expect(firstRow.getAttribute("aria-expanded")).toBe("false");
  expect(inline()).toBeNull();
  await vi.waitFor(() => expect(document.activeElement).toBe(firstRow));
});
