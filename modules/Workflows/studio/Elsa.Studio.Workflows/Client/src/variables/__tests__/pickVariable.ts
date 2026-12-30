import { flushSync } from "react-dom";

/** The field that opens the variables, in its row or panel. */
export function variableField(container: ParentNode) {
  return container.querySelector<HTMLButtonElement>(".wf-variable-picker button")!;
}

/** What the closed field shows. */
export const chosenVariable = (container: ParentNode) => variableField(container).textContent;

export function offeredVariables(container: ParentNode) {
  const field = variableField(container);
  if (field.getAttribute("aria-expanded") !== "true") flushSync(() => field.click());
  // The list stands outside the container.
  return [...document.getElementById(field.id.replace(/field$/, "choices"))?.querySelectorAll<HTMLElement>('[role="option"]') ?? []];
}

export function pickVariable(container: ParentNode, name: string) {
  const option = offeredVariables(container).find(item => item.querySelector("span")!.textContent === name);
  if (!option) throw new Error(`${name} is not offered.`);
  flushSync(() => option.click());
}
