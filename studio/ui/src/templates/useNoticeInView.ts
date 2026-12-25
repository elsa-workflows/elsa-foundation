import { useEffect, useRef, type ReactNode } from "react";

/** Scrolls to a page's notice when it appears, because the action it is about can be far below it. */
export function useNoticeInView(notice: ReactNode) {
  const noticeRef = useRef<HTMLDivElement>(null);
  const hasNotice = Boolean(notice);
  useEffect(() => { if (hasNotice) noticeRef.current?.scrollIntoView?.({ block: "nearest" }); }, [hasNotice]);
  return noticeRef;
}
