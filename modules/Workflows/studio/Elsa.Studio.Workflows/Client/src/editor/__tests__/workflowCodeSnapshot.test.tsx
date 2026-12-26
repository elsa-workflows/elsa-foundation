import { flushSync } from "react-dom";
import { createRoot } from "react-dom/client";
import { expect, it, vi } from "vitest";
import type { WorkflowDraft } from "../../workflow-model/workflowTypes";
import { setDialogs } from "../../shared/dialogs";
import { WorkflowCodeView } from "../WorkflowCodeView";

const editor = vi.hoisted(() => ({
  jsonLanguageAdapter: { language: "json", displayName: "JSON", loadEditor: vi.fn() },
  props: null as unknown as { readOnly: boolean; document: { value: string }; languageAdapter: { language: string; displayName: string; loadEditor?: unknown }; onChange(value: { value: string }): void }
}));
vi.mock("@elsa-workflows/studio-code-editor", () => ({ jsonLanguageAdapter: editor.jsonLanguageAdapter, StudioCodeEditor: (props: typeof editor.props) => {
  editor.props = props;
  return <textarea aria-label="Workflow JSON" readOnly={props.readOnly} value={props.document.value} onChange={event => props.onChange({ value: event.currentTarget.value })} />;
} }));

it("protects JSON that isn't applied yet when the page closes", () => {
  setDialogs({ confirm: vi.fn(), prompt: vi.fn(), alert: vi.fn() });
  const draft = { id: "draft", definitionId: "definition", state: { rootActivity: null }, layout: [], validationErrors: [] } as WorkflowDraft;
  const container = document.createElement("div"); document.body.append(container); const root = createRoot(container);
  const mayClose = () => window.dispatchEvent(new Event("beforeunload", { cancelable: true }));
  try {
    flushSync(() => root.render(<WorkflowCodeView draft={draft} onApply={() => null} />));
    expect(mayClose()).toBe(true);
    flushSync(() => editor.props.onChange({ value: "unapplied authoring JSON" }));
    expect(mayClose()).toBe(false);
    flushSync(() => [...container.querySelectorAll("button")].find(button => button.textContent === "Reset")!.click());
    expect(mayClose()).toBe(true);
  } finally { flushSync(() => root.unmount()); container.remove(); }
});

it("keeps unapplied authoring JSON while displaying an immutable captured snapshot", () => {
  const draft = { id: "draft", definitionId: "definition", state: { rootActivity: null }, layout: [], validationErrors: [] } as WorkflowDraft;
  const snapshot = { ...draft, state: { ...draft.state, name: "captured" } };
  const container = document.createElement("div"); document.body.append(container); const root = createRoot(container);
  const onApply = vi.fn(() => null);
  const render = (inspectionSnapshot?: WorkflowDraft) => flushSync(() => root.render(<WorkflowCodeView draft={draft} readOnly={Boolean(inspectionSnapshot)} inspectionSnapshot={inspectionSnapshot} onApply={onApply} />));
  try {
    render();
    expect(editor.props.languageAdapter).toBe(editor.jsonLanguageAdapter);
    expect(editor.props.languageAdapter.loadEditor).toBeTypeOf("function");
    flushSync(() => editor.props.onChange({ value: "unapplied authoring JSON" }));
    expect(editor.props.document.value).toBe("unapplied authoring JSON");
    render(snapshot); expect(editor.props.readOnly).toBe(true); expect(editor.props.document.value).toContain("captured");
    flushSync(() => editor.props.onChange({ value: "attempted snapshot mutation" }));
    expect(editor.props.document.value).toContain("captured");
    expect(container.textContent).not.toContain("Apply");
    render(); expect(editor.props.document.value).toBe("unapplied authoring JSON");
    const apply = [...container.querySelectorAll("button")].find(button => button.textContent?.trim() === "Apply")!;
    flushSync(() => apply.click()); expect(onApply).toHaveBeenCalledWith("unapplied authoring JSON");
  } finally { flushSync(() => root.unmount()); container.remove(); }
});
