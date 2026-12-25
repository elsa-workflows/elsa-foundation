import { flushSync } from "react-dom";
import { createRoot } from "react-dom/client";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import type { StudioEndpointContext, StudioNotificationInput } from "@elsa-workflows/studio-sdk";
import type { WorkflowTestRunView } from "../../workflow-model/workflowTypes";
import { useWorkflowOperations } from "../../editor/useWorkflowOperations";
import { setNotifications } from "../../shared/notifications";

const start = vi.hoisted(() => vi.fn());
vi.mock("../../publishing/publishingApi", async original => ({ ...await original<object>(), startWorkflowDraftTestRun: start }));
const draft = { id: "draft", definitionId: "definition", state: { rootActivity: { nodeId: "write", activityVersionId: "write-v1", inputs: [], outputs: [] } }, layout: [], validationErrors: [] };
const view: WorkflowTestRunView = { testRunId: "test", definitionId: "definition", definitionVersionId: "draft", status: "DispatchAccepted", workflowExecutionId: "run/1" };
const notify = vi.fn((_input: StudioNotificationInput) => ({ id: "toast", update: vi.fn(), dismiss: vi.fn() }));
let root: ReturnType<typeof createRoot>;
let operations: ReturnType<typeof useWorkflowOperations>;
const setError = vi.fn();
const startTestRun = vi.fn();
const setStatus = vi.fn();
const showTestRun = vi.fn();

beforeEach(() => {
  vi.clearAllMocks();
  setNotifications({ notify, track: work => work });
  root = createRoot(document.createElement("div"));
  function Probe() {
    operations = useWorkflowOperations({ context: {} as StudioEndpointContext, draft, details: null, catalog: [], busy: false,
      saveDraft: vi.fn(), flushPendingSave: vi.fn(), reload: vi.fn(), startTestRun, setPublishedArtifact: vi.fn(),
      setOperation: vi.fn(), setStatus, setError, showTestRun, showVersions: vi.fn(), setAutosavePaused: vi.fn() });
    return null;
  }
  flushSync(() => root.render(<Probe />));
});
afterEach(() => { flushSync(() => root.unmount()); setNotifications(undefined); });

describe("Starting a Test Run", () => {
  it("shows the result in the Test run tab and needs no message for it", async () => {
    start.mockResolvedValue(view);
    await operations.runTestDrive(draft, {}, { kind: "direct" }, "Direct start", []);
    expect(startTestRun).toHaveBeenCalledWith(expect.objectContaining({ view }));
    expect(showTestRun).toHaveBeenCalledWith("result");
    expect(notify).not.toHaveBeenCalled();
  });

  it("retains dispatch failures inline with their error details", async () => {
    start.mockRejectedValue(new Error("Connection lost"));
    await operations.runTestDrive(draft, {}, { kind: "direct" }, "Direct start", []);
    expect(notify).not.toHaveBeenCalled();
    expect(setStatus).toHaveBeenCalledWith("");
    expect(setError).toHaveBeenCalledWith(expect.objectContaining({ message: "Connection lost" }));
    expect(startTestRun).not.toHaveBeenCalled();
  });
});
