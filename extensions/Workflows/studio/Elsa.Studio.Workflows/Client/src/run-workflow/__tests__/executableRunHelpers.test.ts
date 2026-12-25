import { StudioHttpError } from "@elsa-workflows/studio-sdk";
import { expect, it } from "vitest";
import { describeExecutableRunError } from "../executableRunHelpers";

it("names the active run when the activation strategy refuses a start", () => {
  const error = new StudioHttpError(409, "Request failed with 409.", null, { reason: "AlreadyRunning", activeWorkflowExecutionId: "run-1" });

  expect(describeExecutableRunError(error).message).toContain("run run-1 has not ended");
});
