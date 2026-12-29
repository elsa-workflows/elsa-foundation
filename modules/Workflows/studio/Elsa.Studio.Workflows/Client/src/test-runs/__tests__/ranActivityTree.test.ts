import { expect, it } from "vitest";
import type { ActivityExecutionStateSummary } from "../../workflow-model/workflowTypes";
import { buildRanActivityTree, type RanActivity } from "../ranActivityTree";

const ran = (activityExecutionId: string, executableNodeId: string, parentActivityExecutionId: string | null) =>
  ({ activityExecutionId, executableNodeId, parentActivityExecutionId }) as ActivityExecutionStateSummary;
const show = ({ execution, round, children }: RanActivity): unknown =>
  [execution.activityExecutionId, ...(round ? [`${round.number} of ${round.count}`] : []), ...(children.length ? [children.map(show)] : [])];

it("puts steps inside the round of the loop that ran them and counts each loop on its own", () => {
  // The workflow itself isn't in the list, so its steps are the first level.
  expect(buildRanActivityTree([
    ran("hello", "hello", "root"), ran("loop", "loop", "root"),
    ran("body-1", "body", "loop"), ran("say-1", "say", "body-1"),
    ran("body-2", "body", "loop"), ran("say-2", "say", "body-2"), ran("say-3", "say", "body-2")
  ]).map(show)).toEqual([["hello"], ["loop", [
    ["body-1", "1 of 2", [["say-1"]]],
    ["body-2", "2 of 2", [["say-2", "1 of 2"], ["say-3", "2 of 2"]]]
  ]]]);
});
