import { useEffect, useRef } from "react";

/** Opening a page removes the row or button that had the focus. The page then takes it, so a screen reader announces its title. */
export function useFocusOnOpen() {
  const pageRef = useRef<HTMLElement>(null);
  useEffect(() => { if (document.activeElement === document.body) pageRef.current?.focus({ preventScroll: true }); }, []);
  return pageRef;
}
