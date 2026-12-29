import { useCallback, useEffect, useRef, type RefObject } from "react";

/** Distance from the end, in pixels, within which the reader still counts as following. */
const END_TOLERANCE = 40;

/**
 * Keeps a scrolling conversation at its end while content is added, until the reader scrolls up.
 * Returns a function that starts following again.
 */
export function useFollowEnd(scrollRef: RefObject<HTMLElement | null>, active: boolean): () => void {
  const following = useRef(false);

  useEffect(() => {
    const element = scrollRef.current;
    if (!element || !active) return;
    following.current = true;
    const toEnd = () => { if (following.current) element.scrollTop = element.scrollHeight; };
    const onScroll = () => { following.current = element.scrollHeight - element.scrollTop - element.clientHeight <= END_TOLERANCE; };
    const added = new MutationObserver(toEnd);
    added.observe(element, { childList: true, characterData: true, subtree: true });
    element.addEventListener("scroll", onScroll);
    toEnd();
    return () => {
      added.disconnect();
      element.removeEventListener("scroll", onScroll);
    };
  }, [scrollRef, active]);

  return useCallback(() => { following.current = true; }, []);
}
