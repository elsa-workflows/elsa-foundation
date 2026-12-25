import { useEffect, useRef, type ReactNode } from "react";

/** Scrolls to a page's notice when it appears, because the action it is about can be far below it. */
export function useNoticeInView(notice: ReactNode) {
  const noticeRef = useRef<HTMLDivElement>(null);
  const hasNotice = Boolean(notice);
  useEffect(() => {
    const element = noticeRef.current;
    if (!hasNotice || !element?.scrollIntoView) return;
    const { top } = element.getBoundingClientRect();
    element.scrollIntoView({ block: "nearest" });
    // Studio keeps the focused control in view, and would scroll back to the button that the user pressed.
    // Someone who went on typing in a field keeps the focus.
    if (element.getBoundingClientRect().top !== top && !document.activeElement?.matches("input, textarea, select")) element.focus({ preventScroll: true });
  }, [hasNotice]);
  return noticeRef;
}
