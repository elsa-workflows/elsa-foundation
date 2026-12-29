import { useEffect, useReducer } from "react";

/** The current time, for text that depends on it. While `active`, it renders again every 30 seconds, so that the text stays true on an open page. */
export function useNow(active = true): number {
  const [, renderAgain] = useReducer((count: number) => count + 1, 0);
  useEffect(() => {
    if (!active) return;
    const id = window.setInterval(renderAgain, 30_000);
    return () => window.clearInterval(id);
  }, [active]);
  return Date.now();
}
