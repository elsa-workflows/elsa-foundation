import assert from "node:assert/strict";
import test from "node:test";
import { executeWorkflow } from "../../studio/tests/acceptance/executeWorkflow.mjs";

const path = "/runtime/workflows/executables/artifact-1/execute";
const reply = (status, body, headers = {}) => ({
  status: () => status, ok: () => status >= 200 && status < 300, text: async () => typeof body === "string" ? body : JSON.stringify(body), headers: () => headers
});
const shed = (retryAfterSeconds = 1, headers = {}) => reply(429, { shed: true, reason: "NodeBusy", retryAfterSeconds }, headers);

function harness(responses) {
  let clock = 0;
  const calls = [], sleeps = [];
  return {
    calls, sleeps,
    post: async (p, data) => { calls.push({ p, data }); return responses.length > 1 ? responses.shift() : responses[0]; },
    options: { sleep: async ms => { sleeps.push(ms); clock += ms; }, now: () => clock }
  };
}

test("a shed 429 waits the hinted time and retries until the run starts", async () => {
  const h = harness([shed(2), shed(1), reply(200, { workflowExecutionId: "run-1" })]);
  const run = await executeWorkflow(h.post, path, { sourceReferenceId: "s" }, h.options);
  assert.deepEqual(run, { workflowExecutionId: "run-1" });
  assert.deepEqual(h.sleeps, [2_000, 1_000]);
  assert.equal(h.calls.length, 3);
  assert.deepEqual(h.calls[2].data, { sourceReferenceId: "s" });
});

test("a long hint is capped, and a missing hint falls back to the header then one second", async () => {
  const h = harness([shed(60), reply(429, { shed: true }, { "retry-after": "3" }), reply(429, { shed: true }), reply(200, {})]);
  await executeWorkflow(h.post, path, {}, h.options);
  assert.deepEqual(h.sleeps, [5_000, 3_000, 1_000]);
});

test("a Retry-After header on an unconfirmed 429 does not retry Execute", async () => {
  const h = harness([reply(429, "busy", { "retry-after": "1" }), reply(200, {})]);
  await assert.rejects(executeWorkflow(h.post, path, {}, h.options), /429 busy/);
  assert.deepEqual(h.sleeps, []);
  assert.equal(h.calls.length, 1);
});

test("the budget running out fails with the last status and body", async () => {
  const h = harness([shed(5)]);
  await assert.rejects(executeWorkflow(h.post, path, {}, h.options), error => {
    assert.match(error.message, /429/);
    assert.match(error.message, /NodeBusy/);
    assert.match(error.message, new RegExp(path));
    return true;
  });
  assert.equal(h.sleeps.reduce((a, b) => a + b, 0), 30_000);
  assert.equal(h.calls.length, 7);
});

test("any other failure fails at once without waiting", async () => {
  for (const response of [reply(500, "boom"), reply(429, "plain throttle"), reply(400, { shed: true })]) {
    const h = harness([response]);
    await assert.rejects(executeWorkflow(h.post, path, {}, h.options), new RegExp(`POST ${path}: ${response.status()} `));
    assert.deepEqual(h.sleeps, []);
    assert.equal(h.calls.length, 1);
  }
});
