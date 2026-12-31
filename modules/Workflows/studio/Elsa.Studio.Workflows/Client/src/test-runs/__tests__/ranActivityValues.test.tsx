import type { StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import type { ReactNode } from "react";
import { flushSync } from "react-dom";
import { createRoot } from "react-dom/client";
import { expect, it, vi } from "vitest";
import type { ExecutableActivityGraph } from "../../executables/executableGraph";
import type { ActivityExecutionStateSummary } from "../../workflow-model/workflowTypes";
import { RanActivityValues } from "../RanActivityValues";

const ran = (id: string) => ({ activityExecutionId: id, activityType: id }) as ActivityExecutionStateSummary;
vi.mock("../../runs/activities/WorkflowActivityExecutionDetails", () => ({
  WorkflowActivityExecutionDetails: ({ activity, childExecutions }: { activity: ActivityExecutionStateSummary; childExecutions: ReactNode }) =>
    <><p>Values of {activity.activityExecutionId}</p>{childExecutions}</>
}));
vi.mock("../../runs/activities/ActivityExecutionBrowser", () => ({
  ChildExecutionBrowser: ({ onIncident }: { onIncident(execution: ActivityExecutionStateSummary): void }) => <button onClick={() => onIncident(ran("Step"))}>1 issue</button>
}));

it("opens a failed step inside a reusable activity in place, and leads back", () => {
  const container = document.body.appendChild(document.createElement("div"));
  const root = createRoot(container);
  flushSync(() => root.render(<RanActivityValues context={{} as StudioEndpointContext} activity={{ execution: ran("Greet"), children: [] }}
    graph={{ factsByNodeId: new Map() } as unknown as ExecutableActivityGraph} catalog={[]} expressionEditors={[]} refreshKey={0} />));
  const press = (name: string) => flushSync(() => [...container.querySelectorAll("button")].find(button => button.textContent?.includes(name))!.click());

  press("1 issue");
  expect(container.textContent).toContain("Values of Step");
  expect(document.activeElement?.getAttribute("aria-label")).toBe("Step");

  press("Back to Greet");
  expect(container.textContent).toContain("Values of Greet");
  expect(document.activeElement?.getAttribute("aria-label")).toBe("Greet");

  flushSync(() => root.unmount());
  container.remove();
});
