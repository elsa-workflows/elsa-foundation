import {
  type CSSProperties,
  type HTMLAttributes,
  type ReactNode,
  type RefObject,
  useCallback,
  useEffect,
  useLayoutEffect,
  useRef,
  useState
} from "react";
import { createPortal } from "react-dom";

export interface AnchoredPopoverOptions {
  gap?: number;
  viewportPadding?: number;
  /** For a long list that is read beside its anchor. Without it, a popover scrolls only when it doesn't fit the window. */
  maxHeight?: number;
  minWidth?: number;
  /** Aligns the popover to the anchor's start (default) or end inline edge before viewport clamping. */
  align?: "start" | "end";
  /** Stays above or below the anchor and scrolls there, such as beside a field the user types in. */
  keepAnchorVisible?: boolean;
  /** Finds the element, such as the form row of the anchor, that the popover stands beside at the start side where the window has room. */
  beside?(anchor: HTMLElement): Element | null;
}

export interface AnchoredPopoverPosition {
  placement: "top" | "bottom" | "start";
  top: number;
  left: number;
  width: number;
  maxHeight: number;
}

export type AnchoredPopoverDismissReason = "anchor-hidden" | "outside-pointer" | "escape";

export interface AnchoredPopoverProps extends AnchoredPopoverOptions, Pick<HTMLAttributes<HTMLDivElement>, "role" | "aria-label" | "onKeyDown" | "onMouseDown"> {
  anchorRef: RefObject<HTMLElement | null>;
  open: boolean;
  children: ReactNode;
  className?: string;
  id?: string;
  /** Never gets smaller while it is open, so that a search field in it stays in place when the list under it gets shorter. */
  keepHeight?: boolean;
  onDismiss?(reason: AnchoredPopoverDismissReason): void;
  /** Called after an open popover receives its first measured position. */
  onPositioned?(): void;
}

export function calculateAnchoredPopoverPosition(
  anchor: DOMRect,
  popover: Pick<DOMRect, "width" | "height">,
  viewport: { width: number; height: number },
  { gap = 6, viewportPadding = 8, maxHeight: highest = Infinity, minWidth = 0, align = "start", keepAnchorVisible = false }: Omit<AnchoredPopoverOptions, "beside"> = {},
  beside?: DOMRect
): AnchoredPopoverPosition {
  const availableBelow = Math.max(0, viewport.height - viewportPadding - anchor.bottom - gap);
  const availableAbove = Math.max(0, anchor.top - viewportPadding - gap);
  const desiredHeight = Math.min(popover.height, highest);
  const placement = availableBelow >= desiredHeight || availableBelow >= availableAbove ? "bottom" : "top";
  const windowHeight = Math.max(0, viewport.height - viewportPadding * 2);
  const availableHeight = !keepAnchorVisible ? windowHeight
    : placement === "bottom" ? availableBelow : availableAbove;
  const maxHeight = Math.min(highest, availableHeight);
  const maxWidth = Math.max(0, viewport.width - viewportPadding * 2);
  const width = Math.min(maxWidth, Math.max(minWidth, anchor.width, popover.width));
  const startLeft = beside ? beside.left - gap - width : -1;
  if (startLeft >= viewportPadding) {
    const height = Math.min(highest, windowHeight);
    const top = clamp(anchor.top, viewportPadding, viewportPadding + windowHeight - Math.min(popover.height, height));
    return { placement: "start", top, left: startLeft, width, maxHeight: height };
  }
  const preferredLeft = align === "end" ? anchor.right - width : anchor.left;
  const left = clamp(preferredLeft, viewportPadding, Math.max(viewportPadding, viewport.width - viewportPadding - width));
  const renderedHeight = Math.min(popover.height, maxHeight);
  const top = clamp(
    placement === "bottom" ? anchor.bottom + gap : anchor.top - gap - renderedHeight,
    viewportPadding,
    viewportPadding + windowHeight - renderedHeight
  );

  return { placement, top, left, width, maxHeight };
}

export function AnchoredPopover({
  anchorRef,
  open,
  children,
  className,
  id,
  keepHeight = false,
  onDismiss,
  onPositioned,
  role,
  "aria-label": ariaLabel,
  onKeyDown,
  onMouseDown,
  ...options
}: AnchoredPopoverProps) {
  const popoverRef = useRef<HTMLDivElement>(null);
  const animationFrameRef = useRef<number | null>(null);
  const [position, setPosition] = useState<AnchoredPopoverPosition | null>(null);
  const [contentHeight, setContentHeight] = useState(0);
  const optionsRef = useRef(options);
  const onDismissRef = useRef(onDismiss);
  const onPositionedRef = useRef(onPositioned);
  optionsRef.current = options;
  onDismissRef.current = onDismiss;
  onPositionedRef.current = onPositioned;
  // A modal dialog covers the page and keeps the focus, so a popover of a control inside it belongs in it too. Found
  // while rendering, because callers move the focus into the popover as soon as it opens.
  const container = open ? anchorRef.current?.closest('[aria-modal="true"]') ?? document.body : null;
  const positioned = open && position !== null;
  const positionedRef = useRef(positioned);
  positionedRef.current = positioned;

  useLayoutEffect(() => {
    if (positioned) onPositionedRef.current?.();
  }, [positioned]);

  const updatePosition = useCallback(() => {
    const anchor = anchorRef.current;
    const popover = popoverRef.current;
    if (!anchor || !popover) return;

    const anchorRect = anchor.getBoundingClientRect();
    // No size: not laid out yet, or no longer, such as in a panel that a narrow window hides.
    if (anchorRect.width === 0 && anchorRect.height === 0) {
      if (positionedRef.current) onDismissRef.current?.("anchor-hidden");
      return;
    }
    const viewport = { width: window.innerWidth, height: window.innerHeight };
    if (!isVisible(anchorRect, viewport)) {
      onDismissRef.current?.("anchor-hidden");
      return;
    }

    const { beside, ...placement } = optionsRef.current;
    // The height of all its content: the box itself is still limited by the previous position.
    const height = popover.scrollHeight + popover.offsetHeight - popover.clientHeight;
    setContentHeight(height);
    setPosition(calculateAnchoredPopoverPosition(
      anchorRect,
      { width: popover.getBoundingClientRect().width, height },
      viewport,
      placement,
      beside?.(anchor)?.getBoundingClientRect()
    ));
  }, [anchorRef]);

  const schedulePositionUpdate = useCallback(() => {
    if (animationFrameRef.current != null) return;
    animationFrameRef.current = requestAnimationFrame(() => {
      animationFrameRef.current = null;
      updatePosition();
    });
  }, [updatePosition]);

  useLayoutEffect(() => {
    if (!open) {
      setPosition(null);
      return;
    }
    updatePosition();
  }, [container, open, updatePosition]);

  useEffect(() => {
    if (!open) return;
    const handleViewportChange = () => schedulePositionUpdate();
    window.addEventListener("resize", handleViewportChange);
    window.addEventListener("scroll", handleViewportChange, true);

    const observer = typeof ResizeObserver === "undefined"
      ? null
      : new ResizeObserver(handleViewportChange);
    if (anchorRef.current) observer?.observe(anchorRef.current);
    if (popoverRef.current) observer?.observe(popoverRef.current);

    return () => {
      window.removeEventListener("resize", handleViewportChange);
      window.removeEventListener("scroll", handleViewportChange, true);
      observer?.disconnect();
      if (animationFrameRef.current != null) {
        cancelAnimationFrame(animationFrameRef.current);
        animationFrameRef.current = null;
      }
    };
  }, [anchorRef, container, open, schedulePositionUpdate]);

  useEffect(() => {
    if (!open) return;
    const handlePointerDown = (event: PointerEvent) => {
      const target = event.target as Node | null;
      if (target && !anchorRef.current?.contains(target) && !popoverRef.current?.contains(target)) {
        onDismissRef.current?.("outside-pointer");
      }
    };
    const handleKeyDown = (event: KeyboardEvent) => {
      if (event.key !== "Escape") return;
      event.preventDefault();
      anchorRef.current?.focus();
      onDismissRef.current?.("escape");
    };
    document.addEventListener("pointerdown", handlePointerDown);
    document.addEventListener("keydown", handleKeyDown);
    return () => {
      document.removeEventListener("pointerdown", handlePointerDown);
      document.removeEventListener("keydown", handleKeyDown);
    };
  }, [anchorRef, open]);

  if (!container) return null;

  const style: CSSProperties = {
    position: "fixed",
    zIndex: 1000,
    top: position?.top ?? 0,
    left: position?.left ?? 0,
    width: position?.width,
    maxHeight: position?.maxHeight,
    minHeight: keepHeight && position ? Math.min(contentHeight, position.maxHeight) : undefined,
    overflow: "auto",
    opacity: position ? 1 : 0,
    pointerEvents: position ? undefined : "none"
  };

  return createPortal(
    <div
      ref={popoverRef}
      id={id}
      role={role}
      aria-label={ariaLabel}
      onKeyDown={onKeyDown}
      onMouseDown={onMouseDown}
      className={["studio-anchored-popover", className].filter(Boolean).join(" ")}
      data-placement={position?.placement}
      style={style}
      inert={!position}
      aria-hidden={!position}
    >
      {children}
    </div>,
    container
  );
}

function clamp(value: number, minimum: number, maximum: number) {
  return Math.min(Math.max(value, minimum), maximum);
}

function isVisible(rect: DOMRect, viewport: { width: number; height: number }) {
  return rect.bottom > 0 && rect.right > 0 && rect.top < viewport.height && rect.left < viewport.width;
}
