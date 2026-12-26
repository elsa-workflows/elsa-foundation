import React from "react";
import { flushSync } from "react-dom";
import { createRoot } from "react-dom/client";
import { afterEach, describe, expect, it, vi } from "vitest";
import type { StudioActivityDiagnostic } from "@elsa-workflows/studio-sdk";
import { ActivityDiagnosticList } from "../ActivityDiagnosticList";

const mounted: Array<() => void> = [];

afterEach(() => {
  for (const unmount of mounted.splice(0)) unmount();
});

describe("ActivityDiagnosticList", () => {
  it.each(["error", "Error"])("shows a blocking severity as an error whatever its casing (%s)", severity => {
    const rendered = renderList({ ...diagnostic("activity.graph.variable.initial-value-invalid"),
      severity: severity as StudioActivityDiagnostic["severity"], metadata: { actionLabel: "Edit variable initial value" } });
    expect(rendered.querySelector(".ad-diagnostic-item.is-error")).not.toBeNull();
    expect(rendered.querySelector("button")?.getAttribute("aria-label")).toBe("Edit variable initial value");
  });

  it("asks to focus the setting of a diagnostic", () => {
    const onFocus = vi.fn().mockResolvedValue({ kind: "focused", announcement: "Focused graph node." });
    const rendered = renderList(diagnostic("activity.graph.note"), onFocus);
    const button = rendered.querySelector<HTMLButtonElement>("[aria-label='Focus activity.graph.note']")!;
    flushSync(() => button.click());
    expect(onFocus).toHaveBeenCalledWith(expect.objectContaining({ code: "activity.graph.note" }), button);
  });
});

function renderList(item: StudioActivityDiagnostic, onFocus = vi.fn()) {
  const container = document.createElement("div");
  document.body.appendChild(container);
  const root = createRoot(container);
  flushSync(() => root.render(<ActivityDiagnosticList diagnostics={[item]} onFocus={onFocus} />));
  mounted.push(() => {
    flushSync(() => root.unmount());
    container.remove();
  });
  return container;
}

function diagnostic(code: string): StudioActivityDiagnostic {
  return {
    code,
    severity: "Info",
    message: `${code} message`,
    subject: { kind: "ActivityDefinitionDraft", id: "draft-1", revision: 4 },
    location: { jsonPointer: "/rootActivity" },
    metadata: {}
  };
}
