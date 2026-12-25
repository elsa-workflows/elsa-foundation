import type { StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import { expect, it, vi } from "vitest";
import type { ActivityExecutionBrowseRequest } from "../../runs/runtimeApi";
import { readRanActivities } from "../readRanActivities";

const browse = vi.hoisted(() => vi.fn());
vi.mock("../../runs/runtimeApi", () => ({ browseActivityExecutions: browse }));

/** A loop of many rounds: only the last steps are on the first page. */
const parents: Record<string, string | null> = { workflow: null, hello: "workflow", loop: "workflow", "body-30": "loop", "say-30": "body-30" };
const item = (id: string) => ({ execution: { activityExecutionId: id, parentActivityExecutionId: parents[id], executionSequence: Object.keys(parents).indexOf(id) } });

it("reads the open step and the containers of the last steps of a long run, which started before them", async () => {
  browse.mockImplementation(async (_context: unknown, _run: string, { anchorActivityExecutionId }: ActivityExecutionBrowseRequest) =>
    anchorActivityExecutionId ? { items: [item(anchorActivityExecutionId)] } : { items: [item("say-30")], previousCursor: "older" });

  const { executions, partial } = await readRanActivities({} as StudioEndpointContext, "run", new AbortController().signal, "hello");

  expect(executions.map(execution => execution.activityExecutionId)).toEqual(["workflow", "hello", "loop", "body-30", "say-30"]);
  expect(partial).toBe(true);
});
