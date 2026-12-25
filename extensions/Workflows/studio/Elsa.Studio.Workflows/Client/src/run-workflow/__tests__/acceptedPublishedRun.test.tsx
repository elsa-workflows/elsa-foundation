import { flushSync } from "react-dom";
import { createRoot, type Root } from "react-dom/client";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import type { StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import type { ActivationStrategy } from "../../workflow-model/workflowTypes";
import {
  confirmAcceptedPublishedRun,
  initialPublishedRunVisibilityMs,
  isPendingAcceptedPublishedRun,
  peekAcceptedPublishedRun,
  rememberAcceptedPublishedRun,
  resetAcceptedPublishedRuns
} from "../acceptedPublishedRun";
import { useExecutableWorkflowRun, type ExecutableWorkflowRunTarget } from "../useExecutableWorkflowRun";

const api = vi.hoisted(() => ({
  runExecutable: vi.fn(),
  getExecutable: vi.fn(),
  getWorkflowDefinitionVersion: vi.fn(),
  listActivationStrategies: vi.fn()
}));
vi.mock("../../runs/runtimeApi", () => ({
  runExecutable: api.runExecutable,
  getExecutable: api.getExecutable,
  listExecutables: vi.fn()
}));
vi.mock("../../editor/activationStrategiesApi", () => ({ listActivationStrategies: api.listActivationStrategies }));
vi.mock("../../workflow-model/workflowDesignApi", () => ({
  getWorkflowDefinitionVersion: api.getWorkflowDefinitionVersion
}));

const backendA = { baseUrl: "https://backend-a.example" } as StudioEndpointContext;
const backendB = { baseUrl: "https://backend-b.example" } as StudioEndpointContext;
const target: ExecutableWorkflowRunTarget = {
  artifactId: "artifact-1",
  definitionVersionId: "version-1",
  sourceReferenceId: "reference-1"
};

describe("accepted published run registry", () => {
  beforeEach(() => {
    vi.useFakeTimers();
    resetAcceptedPublishedRuns();
  });
  afterEach(() => {
    resetAcceptedPublishedRuns();
    vi.useRealTimers();
  });

  it("treats the exact backend and execution as pending until the first successful read", () => {
    rememberAcceptedPublishedRun(backendA, "run-1");
    expect(isPendingAcceptedPublishedRun(backendA, "run-1")).toBe(true);
    expect(isPendingAcceptedPublishedRun(backendA, "run-2")).toBe(false);
    expect(isPendingAcceptedPublishedRun(backendB, "run-1")).toBe(false);
    expect(peekAcceptedPublishedRun(backendA, "run-1")?.confirmed).toBe(false);
  });

  it("stops treating a run as pending after it is confirmed, even inside the visibility window", () => {
    rememberAcceptedPublishedRun(backendA, "run-1");
    confirmAcceptedPublishedRun(backendA, "run-1");
    expect(isPendingAcceptedPublishedRun(backendA, "run-1")).toBe(false);
    expect(peekAcceptedPublishedRun(backendA, "run-1")).toBeNull();
  });

  it("expires the pending window without transferring it to another backend or run", () => {
    rememberAcceptedPublishedRun(backendA, "run-1");
    vi.advanceTimersByTime(initialPublishedRunVisibilityMs);
    expect(isPendingAcceptedPublishedRun(backendA, "run-1")).toBe(false);
    expect(isPendingAcceptedPublishedRun(backendB, "run-1")).toBe(false);
    expect(peekAcceptedPublishedRun(backendA, "run-1")).toBeNull();
  });

  it("clears the registry so a later page cannot inherit pending state", () => {
    rememberAcceptedPublishedRun(backendA, "run-1");
    resetAcceptedPublishedRuns();
    expect(isPendingAcceptedPublishedRun(backendA, "run-1")).toBe(false);
  });
});

describe("published run execute remembers the accepted execution once", () => {
  let root: Root;
  let container: HTMLDivElement;
  let current: ReturnType<typeof useExecutableWorkflowRun>;
  const onDispatchStart = vi.fn();
  const onStarted = vi.fn();
  const onError = vi.fn();

  function Probe() {
    current = useExecutableWorkflowRun({
      context: backendA,
      onDispatchStart,
      onStarted,
      onError
    });
    return null;
  }

  beforeEach(() => {
    resetAcceptedPublishedRuns();
    vi.resetAllMocks();
    api.getWorkflowDefinitionVersion.mockResolvedValue({ state: { inputs: [] } });
    api.runExecutable.mockResolvedValue({ workflowExecutionId: "run-accepted", actorStatus: "Running", persistenceOutcome: "Accepted" });
    container = document.createElement("div");
    document.body.append(container);
    root = createRoot(container);
    flushSync(() => root.render(<Probe />));
  });

  afterEach(() => {
    flushSync(() => root.unmount());
    container.remove();
    resetAcceptedPublishedRuns();
  });

  it("records the accepted run after a single execute and does not dispatch again from the same request", async () => {
    await current.request(target);
    flushSync(() => root.render(<Probe />));
    expect(api.runExecutable).toHaveBeenCalledTimes(1);
    expect(api.runExecutable).toHaveBeenCalledWith(backendA, "artifact-1", {}, "reference-1", undefined);
    expect(onStarted).toHaveBeenCalledTimes(1);
    expect(isPendingAcceptedPublishedRun(backendA, "run-accepted")).toBe(true);
    expect(isPendingAcceptedPublishedRun(backendB, "run-accepted")).toBe(false);
    expect(onError).not.toHaveBeenCalled();
  });

  it("asks for a correlation ID before starting a workflow whose strategy needs one", async () => {
    api.getWorkflowDefinitionVersion.mockResolvedValue({ state: { inputs: [], strategyOptions: { activationStrategyType: "Correlation" } } });
    api.listActivationStrategies.mockResolvedValue([activationStrategy("Singleton", false), activationStrategy("Correlation", true)]);

    await current.request(target);
    flushSync(() => root.render(<Probe />));
    expect(api.runExecutable).not.toHaveBeenCalled();
    expect(current.pending).toMatchObject({ inputs: [], requiresCorrelationId: true });

    await current.confirm({}, "order-42");
    expect(api.runExecutable).toHaveBeenCalledWith(backendA, "artifact-1", {}, "reference-1", "order-42");
  });

  it("starts a singleton without asking for anything", async () => {
    api.getWorkflowDefinitionVersion.mockResolvedValue({ state: { inputs: [], strategyOptions: { activationStrategyType: "Singleton" } } });
    api.listActivationStrategies.mockResolvedValue([activationStrategy("Singleton", false), activationStrategy("Correlation", true)]);

    await current.request(target);

    expect(api.runExecutable).toHaveBeenCalledTimes(1);
  });
});

function activationStrategy(alias: string, requiresCorrelationId: boolean): ActivationStrategy {
  return { alias, displayName: alias, description: "", requiresCorrelationId };
}
