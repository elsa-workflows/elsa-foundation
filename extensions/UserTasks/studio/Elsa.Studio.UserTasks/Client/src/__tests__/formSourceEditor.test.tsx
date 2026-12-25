// @vitest-environment jsdom
import React, { Activity } from "react";
import { flushSync } from "react-dom";
import { createRoot } from "react-dom/client";
import { expect, it, vi } from "vitest";
import { FormSourceEditor } from "../FormSourceEditor";

vi.mock("@elsa-workflows/studio-code-editor", () => ({
  jsonLanguageAdapter: {},
  StudioCodeEditor: ({ document, onChange }: { document: { value: string }; onChange(next: { value: string }): void }) =>
    <button onClick={() => onChange({ value: "unapplied" })}>{document.value}</button>
}));

it("keeps unapplied source when its workspace tab goes to the background and returns", async () => {
  const container = document.createElement("div"), root = createRoot(container);
  const form = { id: "purchase", version: "1", name: "Purchase response", provider: "elsa.basic-forms/1", fields: [] };
  const show = (visible: boolean) => flushSync(() => root.render(<Activity mode={visible ? "visible" : "hidden"}><FormSourceEditor form={form} onApply={vi.fn()} /></Activity>));
  const source = () => container.querySelector<HTMLButtonElement>(".user-task-designer__source-editor button")!;
  show(true);
  flushSync(() => source().click());
  show(false); show(true);
  await new Promise(resolve => setTimeout(resolve, 0));
  expect(source().textContent).toBe("unapplied");
  root.unmount();
});
