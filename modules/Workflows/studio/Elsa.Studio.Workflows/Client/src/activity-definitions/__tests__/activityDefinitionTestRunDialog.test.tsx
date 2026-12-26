import React from "react";
import { flushSync } from "react-dom";
import { createRoot } from "react-dom/client";
import { afterEach, describe, expect, it, vi } from "vitest";
import { StudioHttpError, type StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import { ActivityDefinitionTestRunDialog, type PreparedActivityTestRunRevision } from "../ActivityDefinitionTestRunDialog";
import type { ActivityDefinitionDraftView } from "../activityDefinitionTypes";
import { ApiCapabilityUnavailableError } from "../../shared/capabilities";
import type { ActivityDraftTestRunView } from "../../publishing/publishingApi";
import type { ActivityExecutionInspection, ActivityExecutionInspectionValueSnapshot } from "../../workflow-model/workflowTypes";

const api = vi.hoisted(() => ({
  startActivityDraftTestRun: vi.fn(),
  getActivityDraftTestRun: vi.fn(),
  getActivityDraftTestRunByIdempotencyKey: vi.fn(),
  getActivityVersionTestRunByIdempotencyKey: vi.fn(),
  startActivityVersionTestRun: vi.fn(),
  getActivityExecutionInspection: vi.fn(),
  getActivityExecutionValuePayload: vi.fn()
}));

vi.mock("../../runs/activities/activityExecutionValuePayloadApi", () => ({ getActivityExecutionValuePayload: api.getActivityExecutionValuePayload }));

vi.mock("../../publishing/publishingApi", async importOriginal => ({
  ...await importOriginal<typeof import("../../publishing/publishingApi")>(),
  startActivityDraftTestRun: api.startActivityDraftTestRun,
  getActivityDraftTestRun: api.getActivityDraftTestRun,
  getActivityDraftTestRunByIdempotencyKey: api.getActivityDraftTestRunByIdempotencyKey,
  getActivityVersionTestRunByIdempotencyKey: api.getActivityVersionTestRunByIdempotencyKey,
  startActivityVersionTestRun: api.startActivityVersionTestRun
}));

vi.mock("../../runs/runtimeApi", async importOriginal => ({
  ...await importOriginal<typeof import("../../runs/runtimeApi")>(),
  getActivityExecutionInspection: api.getActivityExecutionInspection
}));

afterEach(() => {
  vi.resetAllMocks();
  document.body.replaceChildren();
});

describe("ActivityDefinitionTestRunDialog", () => {
  it("prepares the exact revision once under React Strict Mode", async () => {
    const prepared: PreparedActivityTestRunRevision = {
      revision: 5,
      validation: {
        draftId: "activity-draft-1",
        revision: 5,
        isValid: true,
        validatedAt: "2026-07-20T00:00:00Z",
        diagnostics: []
      }
    };
    const prepareExactRevision = vi.fn(async (onPhase: (phase: "saving" | "validating") => void) => {
      onPhase("validating");
      return prepared;
    });
    const container = document.createElement("div");
    document.body.appendChild(container);
    const root = createRoot(container);

    flushSync(() => root.render(
      <React.StrictMode>
        <ActivityDefinitionTestRunDialog
          context={{} as StudioEndpointContext}
          draft={draft()}
          definitionLabel="Greeting"
          inputEditors={[]}
          expressionEditors={[]}
          prepareExactRevision={prepareExactRevision}
          onFocusDiagnostic={vi.fn()}
          onClose={vi.fn()}
          onOpenRun={vi.fn()}
        />
      </React.StrictMode>
    ));

    await waitFor(() => expect(document.body.textContent).toContain("Inputs"));
    expect(document.body.textContent).toContain("Run test");
    expect(document.body.textContent).not.toContain("Revision 5 validated");
    expect(prepareExactRevision).toHaveBeenCalledTimes(1);

    flushSync(() => root.unmount());
  });

  it("keeps the draft result based on inspection and lists each recorded input once", async () => {
    const { sourceVersionId: _, ...draftReceipt } = completedRun();
    api.startActivityDraftTestRun.mockResolvedValue(draftReceipt);
    api.getActivityExecutionInspection.mockResolvedValue(inspection([
      snapshot("ActivityOutput", "greeting", "Hello, Jack Bauer!", "2026-07-20T00:00:02Z"),
      snapshot("ActivityInput", "FirstName", "Jack", "2026-07-20T00:00:01Z", "first-name"),
      snapshot("ActivityInput", "LastName", "Bauer", "2026-07-20T00:00:01Z", "last-name"),
      snapshot("ActivityInput", "FirstName", "Jack", "2026-07-20T00:00:02Z", "first-name"),
      snapshot("ActivityInput", "LastName", "Bauer", "2026-07-20T00:00:02Z", "last-name")
    ]));
    api.getActivityExecutionValuePayload.mockImplementation(async (_context, _run, _activity, evidenceId: string) => ({ evidenceId, payload: evidenceId }));
    const container = document.createElement("div");
    document.body.appendChild(container);
    const root = createRoot(container);

    flushSync(() => root.render(
      <ActivityDefinitionTestRunDialog
        context={{} as StudioEndpointContext}
        draft={draft()}
        definitionLabel="Greeter"
        inputEditors={[]}
        expressionEditors={[]}
        prepareExactRevision={async () => ({ revision: 5, validation: {
          draftId: "activity-draft-1", revision: 5, isValid: true, validatedAt: "2026-07-20T00:00:00Z", diagnostics: []
        } })}
        onFocusDiagnostic={vi.fn()}
        onClose={vi.fn()}
        onOpenRun={vi.fn()}
      />
    ));

    await waitFor(() => expect(buttonByText("Run test")).toBeTruthy());
    flushSync(() => buttonByText("Run test").click());

    await waitFor(() => expect(document.body.querySelector("[aria-label='Outcome']")?.textContent).toContain("Done"));
    expect(document.body.querySelector("[aria-label='Result status']")).toBeNull();
    const result = document.body.querySelector("[aria-label='Test run result']")!;
    expect(result.querySelector(".ad-test-run-stage")?.textContent).toBe("Completed");
    await waitFor(() => expect(result.querySelector("[aria-label='Outputs']")?.textContent).toContain("Hello, Jack Bauer!"));
    expect(result.querySelector(".ad-selected-record")).toBeNull();
    expect(buttonByText("Run again")).toBeTruthy();

    const details = result.querySelector<HTMLDetailsElement>("details.ad-test-run-details")!;
    flushSync(() => {
      details.open = true;
      details.dispatchEvent(new Event("toggle"));
    });
    await waitFor(() => expect(result.querySelector("[aria-label='Recorded inputs']")).not.toBeNull());
    const recordedNames = [...result.querySelectorAll("[aria-label='Recorded inputs'] .wf-runtime-input header strong")].map(item => item.textContent);
    expect(recordedNames).toEqual(["FirstName", "LastName"]);

    flushSync(() => root.unmount());
  });

  it("shows a draft's committed outputs and outcome when the receipt carries them", async () => {
    const { sourceVersionId: _, ...draftReceipt } = completedRun();
    api.startActivityDraftTestRun.mockResolvedValue({ ...draftReceipt, status: "Running", resultStatus: "Pending" });
    api.getActivityDraftTestRun.mockResolvedValue({ ...draftReceipt, resultStatus: "Available", outputs: { echo: "A committed greeting" }, outcome: "Accepted" });
    api.getActivityExecutionInspection.mockResolvedValue(inspection([]));
    const { root } = mountDraftRun();

    await waitFor(() => expect(buttonByText("Run test")).toBeTruthy());
    flushSync(() => buttonByText("Run test").click());
    await waitFor(() => expect(resultStatus()).toBe("ResultAvailable"));
    expect(document.body.querySelector("[aria-label='Outcome']")?.textContent).toBe("OutcomeAccepted");
    expect(document.body.querySelector("[aria-label='Outputs']")?.textContent).toContain("A committed greeting");
    expect(document.body.textContent).not.toContain("No output snapshots were recorded");
    expect(buttonByText("Run again")).toBeTruthy();
    flushSync(() => root.unmount());
  });

  it("says a server without draft Test Runs cannot run a draft and looks up no receipt", async () => {
    api.startActivityDraftTestRun.mockRejectedValue(new ApiCapabilityUnavailableError("elsa.api.publishing", "activity-draft-test-run-dispatch"));
    const { root } = mountDraftRun();

    await waitFor(() => expect(buttonByText("Run test")).toBeTruthy());
    flushSync(() => buttonByText("Run test").click());
    await waitFor(() => expect(document.body.textContent).toContain("This server cannot run a draft."));
    expect(document.body.textContent).not.toContain("reconciling");
    expect(api.getActivityDraftTestRunByIdempotencyKey).not.toHaveBeenCalled();
    expect(buttonByText("Run test").disabled).toBe(false);
    flushSync(() => root.unmount());
  });

  it("waits for the exact published receipt, presents only committed values, and reruns the same version with a new key", async () => {
    const first = completedRun();
    const available = { ...first, resultStatus: "Available", outputs: { echo: "A committed greeting", none: null, count: 0, flag: false, empty: "" }, outcome: "Accepted" };
    api.startActivityVersionTestRun
      .mockResolvedValueOnce({ ...first, status: "Running", resultStatus: "Pending" })
      .mockResolvedValueOnce({ ...available, testRunId: "rerun", workflowExecutionId: "rerun-execution" });
    api.getActivityDraftTestRun.mockResolvedValueOnce(available);
    api.getActivityExecutionInspection.mockResolvedValue(inspection([
      snapshot("ActivityOutput", "echo", "Partial inspection value", first.updatedAt)
    ]));
    const { root, context, onOpenRun } = mountPublishedRun();
    await waitFor(() => expect(buttonByText("Run test")).toBeTruthy());
    flushSync(() => buttonByText("Run test").click());
    await waitFor(() => expect(resultStatus()).toBe("ResultPending"));
    expect(document.body.textContent).not.toContain("Partial inspection value");
    expect(document.body.querySelector("[aria-label='Outcome']")).toBeNull();

    await waitFor(() => expect(resultStatus()).toBe("ResultAvailable"));
    expect(document.body.querySelector("[aria-label='Outcome']")?.textContent).toBe("OutcomeAccepted");
    const rows = [...document.body.querySelectorAll("[aria-label='Outputs'] [role='listitem']")];
    expect(rows.map(row => [row.querySelector("strong")?.textContent, row.querySelector("code")?.textContent]))
      .toEqual([["echo", "A committed greeting"], ["none", "null"], ["count", "0"], ["flag", "false"], ["empty", '""']]);
    expect(document.body.textContent).not.toContain("Partial inspection value");
    expect(api.getActivityDraftTestRun).toHaveBeenCalledWith(context, first.testRunId);
    openRunDetails();
    flushSync(() => buttonByText("Open focused run data").click());
    expect(onOpenRun).toHaveBeenCalledWith("/workflows/instances/workflow-execution-1?activityExecutionId=activity-execution-1");

    flushSync(() => buttonByText("Run again").click());
    await waitFor(() => expect(api.startActivityVersionTestRun).toHaveBeenCalledTimes(2));
    const [[, versionA, requestA], [, versionB, requestB]] = api.startActivityVersionTestRun.mock.calls;
    expect([versionA, versionB]).toEqual(["version-1", "version-1"]);
    expect(requestA.idempotencyKey).not.toBe(requestB.idempotencyKey);
    expect(api.startActivityDraftTestRun).not.toHaveBeenCalled();
    flushSync(() => root.unmount());
  });

  it("reconciles an ambiguous published dispatch by its exact version and original key", async () => {
    api.startActivityVersionTestRun.mockRejectedValueOnce(new Error("Lost acknowledgement"));
    api.getActivityExecutionInspection.mockResolvedValue(inspection([]));
    api.getActivityVersionTestRunByIdempotencyKey.mockResolvedValueOnce({
      ...completedRun(), resultStatus: "Available", outputs: {}, outcome: "Done"
    });
    const { root, context } = mountPublishedRun();
    await waitFor(() => expect(buttonByText("Run test")).toBeTruthy());
    flushSync(() => buttonByText("Run test").click());
    await waitFor(() => expect(resultStatus()).toBe("ResultAvailable"));
    const [, version, request] = api.startActivityVersionTestRun.mock.calls[0];
    expect(api.getActivityVersionTestRunByIdempotencyKey.mock.calls).toEqual([[context, version, request.idempotencyKey]]);
    expect(api.startActivityVersionTestRun).toHaveBeenCalledTimes(1);
    expect(document.body.textContent).toContain("This execution produced no declared output values.");
    flushSync(() => root.unmount());
  });

  it("sends a published start that never arrived again with its own key", async () => {
    api.startActivityVersionTestRun
      .mockRejectedValueOnce(new TypeError("Failed to fetch"))
      .mockResolvedValueOnce({ ...completedRun(), resultStatus: "Available", outputs: {}, outcome: "Done" });
    api.getActivityExecutionInspection.mockResolvedValue(inspection([]));
    api.getActivityVersionTestRunByIdempotencyKey.mockRejectedValue(new StudioHttpError(404, "No receipt"));
    const { root } = mountPublishedRun();
    await waitFor(() => expect(buttonByText("Run test")).toBeTruthy());
    flushSync(() => buttonByText("Run test").click());
    await waitFor(() => expect(resultStatus()).toBe("ResultAvailable"));
    const [[, , lost], [, , repeated]] = api.startActivityVersionTestRun.mock.calls;
    expect(repeated).toEqual(lost);
    expect(document.body.querySelector(".ad-test-run-operation-error")).toBeNull();
    expect(buttonByText("Close").disabled).toBe(false);
    flushSync(() => root.unmount());
  });

  it("stops when the server failed and has no receipt", async () => {
    api.startActivityVersionTestRun.mockRejectedValue(new StudioHttpError(500, "Server failure"));
    api.getActivityVersionTestRunByIdempotencyKey.mockRejectedValue(new StudioHttpError(404, "No receipt"));
    const { root } = mountPublishedRun();
    await waitFor(() => expect(buttonByText("Run test")).toBeTruthy());
    flushSync(() => buttonByText("Run test").click());
    await waitFor(() => expect(document.body.textContent).toContain("has no record of it"));
    expect(api.startActivityVersionTestRun).toHaveBeenCalledTimes(1);
    expect(buttonByText("Close").disabled).toBe(false);
    expect(buttonByText("Run test").disabled).toBe(false);
    flushSync(() => root.unmount());
  });

  it.each([
    ["Failed", "Failed", "This Test Run ended without a successful result."],
    ["Unavailable", "Unavailable", "The committed result could not be read."],
    ["Expired", "Expired", "The committed result is no longer retained."],
    [undefined, "Unavailable", "The committed result could not be read."]
  ] as const)("keeps %s distinct from available output, even with inspection snapshots", async (status, label, message) => {
    api.startActivityVersionTestRun.mockResolvedValue({
      ...completedRun(), status: status === "Failed" ? "Faulted" : "Completed", resultStatus: status
    });
    api.getActivityExecutionInspection.mockResolvedValue(inspection([
      snapshot("ActivityOutput", "echo", "Not the committed result", completedRun().updatedAt)
    ]));
    const { root } = mountPublishedRun();
    await waitFor(() => expect(buttonByText("Run test")).toBeTruthy());
    flushSync(() => buttonByText("Run test").click());
    await waitFor(() => expect(resultStatus()).toBe(`Result${label}`));
    expect(document.body.textContent).toContain(message);
    expect(document.body.querySelector("[aria-label='Outcome']")).toBeNull();
    expect(document.body.querySelector("[aria-label='Outputs']")).toBeNull();
    expect(document.body.textContent).not.toContain("Not the committed result");
    flushSync(() => root.unmount());
  });

  it("opens details for a rejected published run that has no execution identity", async () => {
    api.getActivityExecutionInspection.mockClear();
    const receipt = completedRun();
    api.startActivityVersionTestRun.mockResolvedValue({
      ...receipt,
      status: "ValidationRejected",
      workflowExecutionId: null,
      outerActivityExecutionId: null,
      expiration: { ...receipt.expiration, evidenceRetained: false }
    } satisfies ActivityDraftTestRunView);
    const container = document.createElement("div");
    document.body.appendChild(container);
    const root = createRoot(container);
    flushSync(() => root.render(
      <ActivityDefinitionTestRunDialog
        context={{} as StudioEndpointContext}
        draft={{ ...draft(), status: "published" }}
        sourceVersion={{ versionId: "version-1", version: "1.1.0", publishedAt: "2026-07-20T00:00:00Z" }}
        definitionLabel="Greeter"
        inputEditors={[]}
        expressionEditors={[]}
        prepareExactRevision={vi.fn()}
        onFocusDiagnostic={vi.fn()}
        onClose={vi.fn()}
        onOpenRun={vi.fn()}
      />
    ));

    await waitFor(() => expect(buttonByText("Run test")).toBeTruthy());
    flushSync(() => buttonByText("Run test").click());
    await waitFor(() => expect(document.body.querySelector("details.ad-test-run-details")).not.toBeNull());
    const details = document.body.querySelector<HTMLDetailsElement>("details.ad-test-run-details")!;
    flushSync(() => {
      details.open = true;
      details.dispatchEvent(new Event("toggle"));
    });
    expect(details.textContent).toContain(receipt.testRunId);
    expect(details.textContent).not.toContain("Reserved workflow execution");
    expect(api.getActivityExecutionInspection).not.toHaveBeenCalled();
    flushSync(() => root.unmount());
  });

  it("renders required input validation errors inside StudioField for omitted and value modes", async () => {
    api.startActivityVersionTestRun.mockClear();
    const requiredInput = (referenceKey: string, name: string, alias = "String") => ({
      referenceKey,
      name,
      displayName: name,
      description: null,
      category: null,
      order: 0,
      uiHint: null,
      uiSpecifications: null,
      type: { alias, collectionKind: "Single" as const },
      isRequired: true,
      isNullable: false,
      default: null,
      storageDriverKey: "elsa.json",
      durability: "Durable" as const
    });
    const baseDraft = draft();
    const draftWithRequiredInputs: ActivityDefinitionDraftView = {
      ...baseDraft,
      status: "published",
      contract: {
        ...baseDraft.contract,
        inputs: [
          requiredInput("first-name", "FirstName", "String"),
          requiredInput("attempts", "Attempts", "Int32")
        ]
      }
    };
    const container = document.createElement("div");
    document.body.appendChild(container);
    const root = createRoot(container);

    flushSync(() => root.render(
      <ActivityDefinitionTestRunDialog
        context={{} as StudioEndpointContext}
        draft={draftWithRequiredInputs}
        sourceVersion={{ versionId: "version-1", version: "2.0.0", publishedAt: "2026-07-20T00:00:00Z" }}
        definitionLabel="Greeter"
        inputEditors={[]}
        expressionEditors={[]}
        prepareExactRevision={vi.fn()}
        onFocusDiagnostic={vi.fn()}
        onClose={vi.fn()}
        onOpenRun={vi.fn()}
      />
    ));

    await waitFor(() => expect(buttonByText("Run test")).toBeTruthy());
    flushSync(() => buttonByText("Run test").click());

    expect(api.startActivityVersionTestRun).not.toHaveBeenCalled();
    expect(document.body.querySelector(".ad-test-run-input-error")).toBeNull();

    const firstSelect = document.body.querySelector<HTMLSelectElement>("select[aria-label='FirstName']")!;
    const firstField = firstSelect.closest(".studio-field")!;
    expect(firstField.getAttribute("data-invalid")).toBe("true");
    expect(firstSelect.getAttribute("aria-invalid")).toBe("true");
    const firstError = firstField.querySelector(".studio-field-error[role='alert']")!;
    expect(firstError.textContent).toBe("FirstName is required.");
    expect(firstSelect.getAttribute("aria-describedby")).toContain(firstError.id);

    const attemptsSelect = document.body.querySelector<HTMLSelectElement>("select[aria-label='Attempts']")!;
    const attemptsField = attemptsSelect.closest(".studio-field")!;
    flushSync(() => {
      attemptsSelect.value = "Value";
      attemptsSelect.dispatchEvent(new Event("change", { bubbles: true }));
    });
    expect(attemptsField.getAttribute("data-invalid")).toBe("false");

    flushSync(() => buttonByText("Run test").click());
    expect(api.startActivityVersionTestRun).not.toHaveBeenCalled();
    expect(attemptsField.getAttribute("data-invalid")).toBe("false");

    const attemptsValueInput = document.body.querySelector<HTMLInputElement>("input[aria-label='Attempts']")!;
    const attemptsValueField = attemptsValueInput.closest(".studio-field")!;
    expect(attemptsValueField.getAttribute("data-invalid")).toBe("true");
    expect(attemptsValueInput.getAttribute("aria-invalid")).toBe("true");
    const attemptsValueError = attemptsValueField.querySelector(".studio-field-error[role='alert']")!;
    expect(attemptsValueError.textContent).toBe("Attempts is required.");
    expect(attemptsValueInput.getAttribute("aria-describedby")).toContain(attemptsValueError.id);

    flushSync(() => root.unmount());
  });
});

function mountDraftRun() {
  const container = document.createElement("div");
  document.body.appendChild(container);
  const root = createRoot(container);
  flushSync(() => root.render(
    <ActivityDefinitionTestRunDialog
      context={{} as StudioEndpointContext}
      draft={draft()}
      definitionLabel="Greeter"
      inputEditors={[]}
      expressionEditors={[]}
      prepareExactRevision={async () => ({ revision: 5, validation: {
        draftId: "activity-draft-1", revision: 5, isValid: true, validatedAt: "2026-07-20T00:00:00Z", diagnostics: []
      } })}
      onFocusDiagnostic={vi.fn()}
      onClose={vi.fn()}
      onOpenRun={vi.fn()}
    />
  ));
  return { root };
}

function mountPublishedRun() {
  const container = document.createElement("div");
  document.body.appendChild(container);
  const root = createRoot(container);
  const context = {} as StudioEndpointContext;
  const onOpenRun = vi.fn();
  flushSync(() => root.render(
    <ActivityDefinitionTestRunDialog
      context={context}
      draft={{ ...draft(), status: "published" }}
      sourceVersion={{ versionId: "version-1", version: "1.1.0", publishedAt: "2026-07-20T00:00:00Z" }}
      definitionLabel="Greeter"
      inputEditors={[]}
      expressionEditors={[]}
      prepareExactRevision={vi.fn()}
      onFocusDiagnostic={vi.fn()}
      onClose={vi.fn()}
      onOpenRun={onOpenRun}
    />
  ));
  return { root, context, onOpenRun };
}

function resultStatus() {
  return document.body.querySelector("[aria-label='Result status']")?.textContent;
}

function openRunDetails() {
  const details = document.body.querySelector<HTMLDetailsElement>("details.ad-test-run-details")!;
  flushSync(() => {
    details.open = true;
    details.dispatchEvent(new Event("toggle"));
  });
}

function buttonByText(text: string) {
  const button = [...document.body.querySelectorAll("button")].find(candidate => candidate.textContent?.trim() === text);
  if (!button) throw new Error(`Button '${text}' not found.`);
  return button;
}

function completedRun(): ActivityDraftTestRunView {
  return {
    testRunId: "activity-test-run-1",
    draftId: "activity-draft-1",
    sourceVersionId: "version-1",
    draftRevision: 0,
    workflowExecutionId: "workflow-execution-1",
    outerActivityExecutionId: "activity-execution-1",
    status: "Completed",
    expiration: {
      sourceReferenceExpiresAt: "2026-07-20T01:00:00Z",
      receiptExpiresAt: "2026-07-27T00:00:00Z",
      sourceReferenceExpired: false,
      sourceReferenceRetained: true,
      evidenceRetained: true,
      runStillActive: false
    },
    cancellation: { capabilityAdvertised: false, available: false, status: "Unavailable" },
    requestedAt: "2026-07-20T00:00:00Z",
    updatedAt: "2026-07-20T00:00:03Z"
  } as ActivityDraftTestRunView;
}

function inspection(valueSnapshots: ActivityExecutionInspectionValueSnapshot[]) {
  return {
    activityExecutionId: "activity-execution-1",
    workflowExecutionId: "workflow-execution-1",
    startedAt: "2026-07-20T00:00:01Z",
    completedAt: "2026-07-20T00:00:01.250Z",
    outcomeNames: ["Done"],
    incidents: [],
    valueSnapshots
  } as unknown as ActivityExecutionInspection;
}

function snapshot(subject: string, name: string, value: string, capturedAt: string, inputKey?: string): ActivityExecutionInspectionValueSnapshot {
  return {
    evidenceId: value,
    name,
    subject,
    inputKey,
    captureMode: "Payload",
    capturedAt,
    type: { kind: "alias", id: "String", schema: null },
    captureReason: "Test evidence.",
    isSensitive: false,
    accessState: "resolutionAvailable",
    metadata: {}
  };
}

function draft(): ActivityDefinitionDraftView {
  return {
    draftId: "activity-draft-1",
    definitionId: "activity-def-1",
    tenantId: "default",
    revision: 5,
    sourceVersionId: null,
    status: "active",
    contract: {
      contractSchemaVersion: "1",
      inputs: [],
      outputs: [],
      outcomes: []
    },
    provider: {
      providerKey: "elsa.activity-graph",
      schemaVersion: "1",
      manifestFingerprint: "sha256:test",
      payload: {}
    },
    layout: [],
    validation: null,
    presentationLabel: null,
    createdAt: "2026-07-20T00:00:00Z",
    updatedAt: "2026-07-20T00:00:00Z"
  };
}

async function waitFor(assertion: () => void) {
  const deadline = Date.now() + 2_000;
  while (true) {
    try {
      assertion();
      return;
    } catch (error) {
      if (Date.now() >= deadline) throw error;
      await new Promise(resolve => setTimeout(resolve, 10));
    }
  }
}
