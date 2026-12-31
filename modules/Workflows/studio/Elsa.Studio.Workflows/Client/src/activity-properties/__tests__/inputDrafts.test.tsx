import { flushSync } from "react-dom";
import { createRoot, type Root } from "react-dom/client";
import { afterEach, beforeEach, expect, it } from "vitest";
import type { StudioActivityInputDescriptor } from "@elsa-workflows/studio-sdk";
import type { ActivityNode, ValidationError } from "../../workflow-model/workflowTypes";
import { InputDrafts, useUnsavedInputErrors } from "../inputDrafts";

const headers: StudioActivityInputDescriptor = { name: "Headers", displayName: "Request headers", referenceKey: "headers", typeName: "System.Object" };
let root: Root;
let drafts: InputDrafts;
let errors: ValidationError[];

beforeEach(() => {
  root = createRoot(document.createElement("div"));
  drafts = new InputDrafts();
});
afterEach(() => flushSync(() => root.unmount()));

function Probe({ workflow }: { workflow: ActivityNode }) {
  errors = useUnsavedInputErrors(drafts, workflow, null);
  return null;
}

function show(...activities: ActivityNode[]) {
  const workflow: ActivityNode = {
    nodeId: "root", activityVersionId: "flowchart", inputs: [], outputs: [],
    structure: { kind: "Flowchart", schemaVersion: "1", payload: { activities } }
  };
  flushSync(() => root.render(<Probe workflow={workflow} />));
}

function send(value: unknown): ActivityNode {
  return { nodeId: "send", activityVersionId: "send-v1", inputs: [], outputs: [], structure: null, headers: value };
}

it("reports an input until what was typed can be saved", () => {
  show(send({ a: 1 }));
  flushSync(() => drafts.write(send({ a: 1 }), headers, "{"));
  expect(errors).toEqual([expect.objectContaining({ message: "The changes to Request headers can't be saved yet.", path: "send/inputs/headers" })]);

  flushSync(() => drafts.clear(send({ a: 1 }), headers));
  expect(errors).toEqual([]);
});

it("keeps a draft after a save that only reorders the stored properties", () => {
  drafts.write(send({ a: 1, b: 2 }), headers, "{");
  show(send({ b: 2, a: 1 }));
  expect(errors).toHaveLength(1);
  expect(drafts.read(send({ b: 2, a: 1 }), headers)).toBe("{");
});

it("forgets a draft when its activity is deleted or its stored value changes elsewhere", () => {
  drafts.write(send({ a: 1 }), headers, "{");
  show();
  expect(errors).toEqual([]);
  show(send({ a: 2 }));
  expect(errors).toEqual([]);
  expect(drafts.read(send({ a: 2 }), headers)).toBeNull();
});

it("keeps a draft when a save turns the stored value into JSON text", () => {
  const stored = (value: unknown) => send({ typeName: "", expression: { type: "Object", value } });
  drafts.write(stored({ a: 1 }), headers, "{");
  expect(drafts.read(stored('{"a":1}'), headers)).toBe("{");
});
