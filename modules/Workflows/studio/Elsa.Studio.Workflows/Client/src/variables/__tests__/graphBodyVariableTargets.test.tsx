import React from "react";
import { flushSync } from "react-dom";
import { createRoot, type Root } from "react-dom/client";
import { afterEach, describe, expect, it } from "vitest";
import { toVisibleGraphVariable } from "../../activity-definitions/graph/ActivityGraphImplementationEditor";
import { VariableTargetSelect } from "../variableTargetPicker";

let active: { root: Root; container: HTMLElement } | null = null;

afterEach(() => {
  if (!active) return;
  flushSync(() => active!.root.unmount());
  active.container.remove();
  active = null;
});

// Spec 1244 US4 AS1: a Set in a reusable activity's body targets the activity's own variables, which the picker
// labels as the activity graph's, addressed as scope `workflow` (placement remaps them to the placed graph).
describe("graph body variable targets", () => {
  it("offers the graph's own variables labelled as the activity graph's", () => {
    const visible = toVisibleGraphVariable({ referenceKey: "draft", name: "Draft" });
    expect(visible).toEqual([{ referenceKey: "draft", name: "Draft", scopeId: "workflow", isWorkflowScope: true, scopeLabel: "activity graph" }]);

    const container = document.createElement("div");
    document.body.appendChild(container);
    const root = createRoot(container);
    flushSync(() => root.render(<VariableTargetSelect ariaLabel="Variable" visibleVariables={visible} status="ready" selected="" onSelect={() => undefined} />));
    active = { root, container };

    const options = Array.from(container.querySelectorAll("option")).map(option => option.textContent);
    expect(options).toContain("Draft · activity graph");
  });
});
