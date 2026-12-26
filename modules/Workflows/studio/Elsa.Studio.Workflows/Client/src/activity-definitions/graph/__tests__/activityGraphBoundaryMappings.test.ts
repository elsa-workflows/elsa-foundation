import { expect, it } from "vitest";
import { followContract } from "../activityGraphBoundaryMappings";

const outcome = (referenceKey: string) => ({ referenceKey, name: referenceKey, isEmitted: true });
const payload = {
  variables: [],
  outputMappings: [{ outputReferenceKey: "kept", source: {} }, { outputReferenceKey: "gone", source: {} }],
  outcomeMappings: [{ sourceOutcomeReferenceKey: "a", boundaryOutcomeReferenceKey: "done" }, { sourceOutcomeReferenceKey: "b", boundaryOutcomeReferenceKey: "gone" }]
};

it("drops the value of a removed output and the connection to a removed outcome", () => {
  expect(followContract(payload, { outputs: [{ referenceKey: "kept", name: "Kept" }], outcomes: [outcome("done")] })).toEqual({
    variables: [], outputMappings: [payload.outputMappings[0]], outcomeMappings: [payload.outcomeMappings[0]]
  });
});

it("leaves the design as it is when nothing was removed", () => {
  const contract = { outputs: [{ referenceKey: "kept", name: "Kept" }, { referenceKey: "gone", name: "Gone" }], outcomes: [outcome("done"), outcome("gone")] };
  expect(followContract(payload, contract)).toBe(payload);
});

it("keeps the value of an output and the connection to an outcome when its reference key changes", () => {
  const output = (referenceKey: string) => ({ referenceKey, name: referenceKey });
  expect(followContract(payload, { outputs: [output("kept"), output("renamed")], outcomes: [outcome("done"), outcome("gone")] }, { kind: "output", from: "gone", to: "renamed" })).toEqual({
    ...payload, outputMappings: [payload.outputMappings[0], { outputReferenceKey: "renamed", source: {} }]
  });
  expect(followContract(payload, { outputs: [output("kept"), output("gone")], outcomes: [outcome("done"), outcome("renamed")] }, { kind: "outcome", from: "gone", to: "renamed" })).toEqual({
    ...payload, outcomeMappings: [payload.outcomeMappings[0], { sourceOutcomeReferenceKey: "b", boundaryOutcomeReferenceKey: "renamed" }]
  });
});
