import { afterEach, describe, expect, it, vi } from "vitest";
import { flushSync } from "react-dom";
import { createRoot, type Root } from "react-dom/client";
import type { StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import { clearApiCapabilityCache } from "../../../shared/capabilities";
import { canReviewDefinition, IncidentNextStep, useDefinitionReviewAccess } from "../IncidentNextStep";
import type { IncidentStateSummary, WorkflowInstanceSummary } from "../../../workflow-model/workflowTypes";

let active: { root: Root; container: HTMLDivElement } | null = null;

afterEach(() => {
  clearApiCapabilityCache();
  if (!active) return;
  flushSync(() => active!.root.unmount());
  active.container.remove();
  active = null;
});

describe("incident next-step definition handoff", () => {
  it("shares one exact read observation between the run action and incident handoff", async () => {
    const { context, getJson, mutations } = definitionContext("shared-readable", id => Promise.resolve(definition(id)));
    const onOpenDefinition = vi.fn();
    const container = renderSharedDefinitionSurface(context, summary(), incident(), onOpenDefinition);

    await vi.waitFor(() => expect([...container.querySelectorAll("button")]
      .filter(candidate => candidate.textContent === "Review workflow definition")).toHaveLength(2));
    expect(getJson.mock.calls.map(call => call[0])).toEqual([
      "/shared-readable/capabilities",
      "/shared-readable/design/workflows/definitions/definition-1"
    ]);
    const incidentHandoff = [...container.querySelectorAll<HTMLButtonElement>("button")]
      .filter(candidate => candidate.textContent === "Review workflow definition")[1]!;
    click(incidentHandoff);
    expect(onOpenDefinition).toHaveBeenCalledWith("definition-1");
    expect(mutations.postJson).not.toHaveBeenCalled();
    expect(mutations.putJson).not.toHaveBeenCalled();
    expect(mutations.deleteJson).not.toHaveBeenCalled();
  });

  it("keeps both the run action and incident handoff hidden when the exact read is denied", async () => {
    const { context, getJson } = definitionContext("shared-denied", () => Promise.reject(new Error("403")));
    const container = renderSharedDefinitionSurface(context, summary(), incident());

    await vi.waitFor(() => expect(getJson.mock.calls.some(call => String(call[0]).includes("/design/workflows/definitions/"))).toBe(true));
    await Promise.resolve();
    await Promise.resolve();
    expect([...container.querySelectorAll("button")]
      .filter(candidate => candidate.textContent === "Review workflow definition")).toHaveLength(0);
    expect(container.textContent).not.toMatch(/403|permission|forbidden|manage/i);
  });

  it("offers the exact run definition after a read-only matching GET", async () => {
    const { context, getJson, mutations } = definitionContext("readable", id => Promise.resolve(definition(id)));
    const onOpenDefinition = vi.fn();
    const container = render(context, summary(), incident(), onOpenDefinition);

    await vi.waitFor(() => expect(getJson.mock.calls.some(call => String(call[0]).endsWith("/definition-1"))).toBe(true));
    expect(getJson.mock.calls.map(call => call[0])).toEqual([
      "/readable/capabilities",
      "/readable/design/workflows/definitions/definition-1"
    ]);
    await vi.waitFor(() => expect(button(container, "Review workflow definition")).not.toBeNull());

    click(button(container, "Review workflow definition")!);
    expect(onOpenDefinition).toHaveBeenCalledOnce();
    expect(onOpenDefinition).toHaveBeenCalledWith("definition-1");
    expect(container.textContent).toContain("This run keeps using the workflow version it started with. Definition changes affect future runs.");
    expect(mutations.postJson).not.toHaveBeenCalled();
    expect(mutations.putJson).not.toHaveBeenCalled();
    expect(mutations.deleteJson).not.toHaveBeenCalled();
  });

  it.each([
    ["a denied read", (_id: string) => Promise.reject(new Error("403"))],
    ["a mismatched definition response", (_id: string) => Promise.resolve(definition("other-definition"))]
  ])("keeps a review handoff unavailable for %s", async (_label, load) => {
    const { context } = definitionContext(`unconfirmed-${Math.random()}`, load);
    const { getJson } = context.http as unknown as { getJson: ReturnType<typeof vi.fn> };
    const container = render(context, summary(), incident());

    await vi.waitFor(() => expect(getJson.mock.calls.some(call => String(call[0]).includes("/design/workflows/definitions/"))).toBe(true));
    await Promise.resolve();
    await Promise.resolve();
    expect(button(container, "Review workflow definition")).toBeNull();
    expect(container.textContent).not.toMatch(/403|permission|forbidden|manage/i);
  });

  it("ignores a late definition response after the selected run target changes", async () => {
    let resolveFirst!: (value: unknown) => void;
    let resolveSecond!: (value: unknown) => void;
    const { context, getJson } = definitionContext("target-race", id => new Promise(resolve => {
      if (id === "definition-1") resolveFirst = resolve;
      else resolveSecond = resolve;
    }));
    const onOpenDefinition = vi.fn();
    const first = summary();
    const container = render(context, first, incident(), onOpenDefinition);
    await vi.waitFor(() => expect(getJson.mock.calls.some(call => String(call[0]).endsWith("/definition-1"))).toBe(true));

    const second = summary({ workflowExecutionId: "workflow-execution-2", definitionId: "definition-2", artifactId: "artifact-2" });
    const selectedIncident = incident({ workflowExecutionId: "workflow-execution-2", incidentId: "incident-2" });
    rerender(context, second, selectedIncident, onOpenDefinition);
    await vi.waitFor(() => expect(getJson.mock.calls.some(call => String(call[0]).endsWith("/definition-2"))).toBe(true));

    resolveFirst(definition("definition-1"));
    await Promise.resolve();
    expect(button(container, "Review workflow definition")).toBeNull();
    resolveSecond(definition("definition-2"));
    await vi.waitFor(() => expect(button(container, "Review workflow definition")).not.toBeNull());
    click(button(container, "Review workflow definition")!);
    expect(onOpenDefinition).toHaveBeenCalledWith("definition-2");
    expect(container.textContent).toContain("This run keeps using the workflow version it started with.");
    expect(container.textContent).not.toContain("artifact-pinned");
  });

  it("does not request a definition belonging to a different current run", () => {
    const { context, getJson } = definitionContext("run-mismatch", id => Promise.resolve(definition(id)));
    const currentRun = summary();
    render(context, currentRun, incident({ workflowExecutionId: "another-run" }));

    expect(active?.container.textContent).toContain("This incident does not match the run currently open.");
    expect(active?.container.textContent).not.toContain("Definition ID");
    expect(getJson).not.toHaveBeenCalled();
  });

  it("says current run context is unavailable when no run summary was loaded", () => {
    const container = render(undefined, null, incident());

    expect(container.textContent).toContain("The current run context is unavailable here.");
    expect(container.textContent).not.toContain("This incident does not match the run currently open.");
  });
});

describe("incident next-step state guidance", () => {
  it("points to the retry of a failed activity that the run goes on without", () => {
    const currentIncident = incident({ isBlocking: false });
    render(undefined, summary(), currentIncident);
    flushSync(() => active!.root.render(<IncidentNextStep summary={summary()} incident={currentIncident} waitsForRetry />));
    expect(active!.container.textContent).toContain("then retry it at the top of this run");
  });

  it("tells a user who can't manage the run that somebody else has to retry", () => {
    const container = render(undefined, summary({ needsAttention: true, canManage: false }), incident({ isBlocking: false }));
    expect(container.textContent).toContain("waits for a retry by somebody who can manage this run");
  });

  it("tells that nobody can retry a test run", () => {
    const container = render(undefined, summary({ needsAttention: true, canManage: false, runKind: "TestRun" }), incident({ isBlocking: false }));
    expect(container.textContent).toContain("a test run can't be retried");
  });

  it.each([
    ["historical", incident({ status: "Resolved", isBlocking: false }), "This incident is historical."],
    ["active non-blocking", incident({ isBlocking: false }), "active but does not block the run"],
    ["blocking", incident(), "This incident blocks the run."]
  ])("keeps %s distinct for the selected incident", (_state, currentIncident, expectedCopy) => {
    const container = render(undefined, summary(), currentIncident);

    expect(container.textContent).toContain("Current run");
    expect(container.textContent).toContain(expectedCopy);
  });

  it("treats a resolved blocking incident as historical", () => {
    const historicalWait = incident({
      status: "Resolved",
      isBlocking: true,
      resolutionOutcome: { actionKind: "WaitForIntervention", systemSource: "PoisonedSchedulerWork", metadata: {} }
    });
    const container = render(undefined, summary(), historicalWait);

    expect(container.textContent).toContain("This incident is historical.");
    expect(container.textContent).not.toContain("This incident blocks the run.");
  });

  it.each(["Completed", "Faulted", "Cancelled"])("does not point at a blocked run for an ended %s run", runStatus => {
    const container = render(undefined, summary({ status: runStatus }), incident());

    expect(container.textContent).toContain(`This run has ended (${runStatus}).`);
    expect(container.textContent).not.toContain("This incident blocks the run.");
  });

});

function render(
  context: StudioEndpointContext | undefined,
  currentSummary: WorkflowInstanceSummary | null,
  currentIncident: IncidentStateSummary,
  onOpenDefinition?: (id: string) => void
) {
  const container = document.createElement("div");
  document.body.appendChild(container);
  const root = createRoot(container);
  active = { root, container };
  flushSync(() => root.render(<IncidentNextStep context={context} summary={currentSummary} incident={currentIncident} onOpenDefinition={onOpenDefinition} />));
  return container;
}

function renderSharedDefinitionSurface(
  context: StudioEndpointContext,
  currentSummary: WorkflowInstanceSummary,
  currentIncident: IncidentStateSummary,
  onOpenDefinition?: (id: string) => void
) {
  function SharedDefinitionSurface() {
    const access = useDefinitionReviewAccess(context, currentSummary.definitionId);
    return <>
      {canReviewDefinition(access, context, currentSummary.definitionId) ? (
        <button type="button" onClick={() => onOpenDefinition?.(currentSummary.definitionId)}>Review workflow definition</button>
      ) : null}
      <IncidentNextStep
        context={context}
        summary={currentSummary}
        incident={currentIncident}
        onOpenDefinition={onOpenDefinition}
        definitionAccess={access}
      />
    </>;
  }

  const container = document.createElement("div");
  document.body.appendChild(container);
  const root = createRoot(container);
  active = { root, container };
  flushSync(() => root.render(<SharedDefinitionSurface />));
  return container;
}

function rerender(
  context: StudioEndpointContext,
  currentSummary: WorkflowInstanceSummary,
  currentIncident: IncidentStateSummary,
  onOpenDefinition?: (id: string) => void
) {
  flushSync(() => active!.root.render(<IncidentNextStep context={context} summary={currentSummary} incident={currentIncident} onOpenDefinition={onOpenDefinition} />));
}

function definitionContext(name: string, load: (id: string) => Promise<unknown>) {
  const mutations = { postJson: vi.fn(), putJson: vi.fn(), deleteJson: vi.fn() };
  const getJson = vi.fn(async (url: string) => {
    if (url.endsWith("/capabilities")) return { capabilities: [{
      id: "elsa.api.workflow-design",
      contractVersion: "1",
      links: [{ rel: "workflow-definitions", href: "design/workflows/definitions" }]
    }] };
    const id = decodeURIComponent(url.split("/").at(-1) ?? "");
    return load(id);
  });
  return {
    context: { baseUrl: `https://studio.example/${name}`, http: { getJson, ...mutations } } as unknown as StudioEndpointContext,
    getJson,
    mutations
  };
}

function definition(id: string) {
  return { definition: { id, name: `Definition ${id}`, createdAt: "", lastModifiedAt: "", versionCount: 1 }, versions: [] };
}

function button(container: HTMLElement, label: string) {
  return [...container.querySelectorAll<HTMLButtonElement>("button")].find(candidate => candidate.textContent === label) ?? null;
}

function click(element: HTMLElement) {
  flushSync(() => element.dispatchEvent(new MouseEvent("click", { bubbles: true })));
}

function summary(overrides: Partial<WorkflowInstanceSummary> = {}): WorkflowInstanceSummary {
  return {
    workflowExecutionId: "workflow-execution-1",
    artifactId: "artifact-pinned",
    definitionId: "definition-1",
    definitionVersionId: "definition-version-1",
    artifactVersion: "1.0.0",
    artifactHash: "sha256:pinned",
    status: "Running",
    createdAt: "2026-10-01T12:00:00Z",
    activityCount: 1,
    incidentCount: 1,
    ...overrides
  };
}

function incident(overrides: Partial<IncidentStateSummary> = {}): IncidentStateSummary {
  return {
    incidentId: "incident-1",
    workflowExecutionId: "workflow-execution-1",
    activityExecutionId: "activity-execution-1",
    executableNodeId: "exec-node",
    severity: "Error",
    status: "Open",
    failureType: "ActivityInputFailed",
    message: "Wrapper failure",
    createdAt: "2026-10-01T12:00:00Z",
    isBlocking: true,
    metadata: {},
    ...overrides
  };
}

it("does not offer the artifact producer as an unattributed child source definition", async () => {
  const { context, getJson } = definitionContext("child-without-source", id => Promise.resolve(definition(id)));
  const container = render(context, summary({ parentWorkflowExecutionId: "parent-run", sourceReferenceId: null }), incident(), vi.fn());
  await vi.waitFor(() => expect(container.textContent).toContain("Source definition is unavailable for this child run."));
  expect([...container.querySelectorAll("button")].some(button => button.textContent?.includes("Review workflow definition"))).toBe(false);
  expect(container.textContent).not.toContain("Checking whether this definition");
  expect(getJson).not.toHaveBeenCalled();
});
