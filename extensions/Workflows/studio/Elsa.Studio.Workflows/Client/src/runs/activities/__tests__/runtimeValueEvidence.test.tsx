import React from "react";
import { renderToStaticMarkup } from "react-dom/server";
import { describe, expect, it } from "vitest";
import { RuntimeValueEvidenceContent, RuntimeValueEvidenceResolutionProvider, runtimeValuePayloadKey } from "../RuntimeValueEvidence";
import type { StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import type { ActivityExecutionInspectionValueSnapshot } from "../../../workflow-model/workflowTypes";

describe("RuntimeValueEvidenceContent presentation defaults", () => {
  it("renders a prepared captured value immediately while preserving sensitive-value protection", () => {
    const snapshot = { evidenceId: "value", captureMode: "Payload", accessState: "resolutionAvailable", isSensitive: false } as ActivityExecutionInspectionValueSnapshot;
    const scope = { context: {} as StudioEndpointContext, workflowExecutionId: "run", activityExecutionId: "activity",
      preparedValues: new Map([[runtimeValuePayloadKey(snapshot), { status: "ready" as const, payload: "Confirmed destination value" }]]) };
    const markup = (sensitive: boolean) => renderToStaticMarkup(<RuntimeValueEvidenceResolutionProvider scope={scope}>
      <RuntimeValueEvidenceContent snapshot={{ ...snapshot, isSensitive: sensitive }} />
    </RuntimeValueEvidenceResolutionProvider>);
    expect(markup(false)).toContain("Confirmed destination value");
    expect(markup(false)).not.toContain("Resolving captured value");
    expect(markup(true)).not.toContain("Confirmed destination value");
    expect(markup(true)).toContain("Show captured value");
  });
  it("keeps shared diagnostic object roots expanded unless compact Activity presentation is requested", () => {
    const snapshot: ActivityExecutionInspectionValueSnapshot = {
      evidenceId: "evidence-1",
      name: "Result",
      subject: "ActivityOutput",
      captureMode: "DiagnosticSnapshot",
      captureState: "diagnosticSnapshotCaptured",
      state: "captured",
      type: { typeName: "Result" },
      capturedAt: "2026-10-18T10:00:00Z",
      payload: null,
      snapshot: {
        kind: "object",
        typeName: "Result",
        properties: [{ name: "value", value: { kind: "number", value: 7 } }],
        truncated: false
      },
      captureReason: "Diagnostic snapshot captured.",
      isSensitive: false,
      accessState: "visible",
      metadata: {}
    };

    const markup = renderToStaticMarkup(<RuntimeValueEvidenceContent snapshot={snapshot} />);
    const template = document.createElement("template");
    template.innerHTML = markup;

    expect(template.content.querySelector<HTMLDetailsElement>(".wf-runtime-snapshot-node")?.open).toBe(true);
    expect(template.content.textContent).toContain("7");
  });
});
