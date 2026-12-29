import { flushSync } from "react-dom";
import { collectionKinds } from "../../workflow-model/workflowTypes";
import type { DeclarationOptions } from "../useDeclarationOptions";

export function options(editors: Record<string, string>, more: Partial<DeclarationOptions> = {}): DeclarationOptions {
  return {
    types: Object.keys(editors).map(value => ({ value, label: value })),
    collectionKindsFor: () => collectionKinds,
    editorFor: alias => editors[alias] ?? "text",
    storageFor: () => [],
    storageStatus: "ready",
    ...more
  };
}

type Control = HTMLInputElement | HTMLTextAreaElement | HTMLSelectElement;

/** The control with this visible label, found the way an author does. */
export function field(container: ParentNode, label: string): Control {
  const found = [...container.querySelectorAll("label")].find(element => element.textContent === label);
  return (found?.control ?? null) as Control;
}

export function edit(control: Control, value: string) {
  const prototype = Object.getPrototypeOf(control) as object;
  Object.getOwnPropertyDescriptor(prototype, "value")!.set!.call(control, value);
  flushSync(() => control.dispatchEvent(new Event(control.tagName === "SELECT" ? "change" : "input", { bubbles: true })));
}

export function clickOn(container: ParentNode, name: string) {
  const button = [...container.querySelectorAll<HTMLElement>("button, [role='option']")].find(element => (element.getAttribute("aria-label") ?? element.textContent) === name);
  if (!button) throw new Error(`No button "${name}".`);
  flushSync(() => button.click());
}

export function press(target: Element, key: string) {
  flushSync(() => target.dispatchEvent(new KeyboardEvent("keydown", { key, bubbles: true, cancelable: true })));
}
