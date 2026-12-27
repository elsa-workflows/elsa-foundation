import React from "react";

export interface HorizontalScrollCueProps<E extends HTMLElement> {
  ref: React.RefObject<E | null>;
  "data-scroll-start"?: "true";
  "data-scroll-end"?: "true";
}

/** Tracks horizontal overflow on a scroll container so CSS can render subtle scroll-edge cues. */
export function useHorizontalScrollCues<E extends HTMLElement>(): HorizontalScrollCueProps<E> {
  const ref = React.useRef<E>(null);
  const [edges, setEdges] = React.useState({ start: false, end: false });

  React.useEffect(() => {
    const element = ref.current;
    if (!element) return;
    const update = () => {
      const start = element.scrollLeft > 1;
      const end = element.scrollLeft + element.clientWidth < element.scrollWidth - 1;
      setEdges(previous => (previous.start === start && previous.end === end ? previous : { start, end }));
    };
    update();
    element.addEventListener("scroll", update, { passive: true });
    const observer = typeof ResizeObserver === "undefined" ? null : new ResizeObserver(update);
    observer?.observe(element);
    if (element.firstElementChild) observer?.observe(element.firstElementChild);
    return () => {
      element.removeEventListener("scroll", update);
      observer?.disconnect();
    };
  }, []);

  return {
    ref,
    "data-scroll-start": edges.start ? "true" : undefined,
    "data-scroll-end": edges.end ? "true" : undefined
  };
}
