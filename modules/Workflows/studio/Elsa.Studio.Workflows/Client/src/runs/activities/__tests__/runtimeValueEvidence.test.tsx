import React from "react";
import { renderToStaticMarkup } from "react-dom/server";
import { describe, expect, it } from "vitest";
import { RuntimeValueEvidenceContent, RuntimeValueEvidenceResolutionProvider } from "../RuntimeValueEvidence";
import type { StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import type { ActivityExecutionInspectionValueSnapshot } from "../../../workflow-model/workflowTypes";

describe("RuntimeValueEvidenceContent prepared values", () => {
  it("renders a prepared captured value immediately while preserving sensitive-value protection", () => {
    const snapshot = { evidenceId: "value", captureMode: "Payload", accessState: "resolutionAvailable", isSensitive: false } as ActivityExecutionInspectionValueSnapshot;
    const scope = { context: {} as StudioEndpointContext, workflowExecutionId: "run", activityExecutionId: "activity",
      preparedValues: new Map([[snapshot.evidenceId, { status: "ready" as const, payload: "Confirmed destination value" }]]) };
    const markup = (sensitive: boolean) => renderToStaticMarkup(<RuntimeValueEvidenceResolutionProvider scope={scope}>
      <RuntimeValueEvidenceContent snapshot={{ ...snapshot, isSensitive: sensitive }} />
    </RuntimeValueEvidenceResolutionProvider>);
    expect(markup(false)).toContain("Confirmed destination value");
    expect(markup(false)).not.toContain("Resolving captured value");
    expect(markup(true)).not.toContain("Confirmed destination value");
    expect(markup(true)).toContain("Show captured value");
  });
});
