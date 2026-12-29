import { flushSync } from "react-dom";
import { fieldMenuTrigger } from "../activity-properties/FieldMenu";

/** Opens the menu of the first field in the container and finds an action by the start of its text. Closes the menu again when it has no such action. */
export function fieldAction(container: HTMLElement, name: string) {
  const trigger = fieldMenuTrigger(container);
  if (!trigger) return null;
  if (trigger.getAttribute("aria-expanded") === "false") flushSync(() => trigger.click());
  const menu = document.getElementById(trigger.getAttribute("aria-controls")!)!;
  const action = [...menu.querySelectorAll<HTMLButtonElement>("button")].find(item => item.textContent?.startsWith(name)) ?? null;
  if (!action) flushSync(() => trigger.click());
  return action;
}

export function chooseFieldAction(container: HTMLElement, name: string) {
  const action = fieldAction(container, name)!;
  flushSync(() => action.click());
}
