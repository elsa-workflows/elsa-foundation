/**
 * Where the focus rests when the focused control disappears: on the body or, on a page that catches it, on a container of that control.
 * Read it while the control still exists. A focus on any other element is a newer choice of the user.
 */
export function focusFallbacks(focused: Element | null): ReadonlySet<EventTarget | null> {
  const fallbacks = new Set<EventTarget | null>([document.body]);
  for (let element = focused; element; element = element.parentElement) fallbacks.add(element);
  return fallbacks;
}
