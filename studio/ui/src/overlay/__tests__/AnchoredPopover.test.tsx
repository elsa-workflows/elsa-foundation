import React, { createRef, useRef, useState } from "react";
import { flushSync } from "react-dom";
import { createRoot } from "react-dom/client";
import { afterEach, describe, expect, it, vi } from "vitest";
import {
  AnchoredPopover,
  calculateAnchoredPopoverPosition
} from "../AnchoredPopover";

let cleanup: (() => void) | null = null;

afterEach(() => {
  cleanup?.();
  cleanup = null;
  vi.unstubAllGlobals();
});

describe("calculateAnchoredPopoverPosition", () => {
  it("flips above and shifts inside the viewport when space is constrained", () => {
    expect(calculateAnchoredPopoverPosition(
      rect({ top: 260, right: 310, bottom: 292, left: 250, width: 60, height: 32 }),
      { width: 180, height: 160 },
      { width: 320, height: 300 },
      { gap: 6, viewportPadding: 8, maxHeight: 210, minWidth: 176 }
    )).toEqual({
      placement: "top",
      top: 94,
      left: 132,
      width: 180,
      maxHeight: 210
    });
  });

  const middle = rect({ top: 100, right: 132, bottom: 132, left: 12, width: 120, height: 32 });

  it("moves over its anchor when it fits the window but not above or below", () => {
    expect(calculateAnchoredPopoverPosition(middle, { width: 120, height: 200 }, { width: 320, height: 240 }))
      .toMatchObject({ placement: "bottom", top: 32, maxHeight: 224 });
  });

  it("scrolls only when it is taller than the window", () => {
    expect(calculateAnchoredPopoverPosition(middle, { width: 120, height: 400 }, { width: 320, height: 240 }))
      .toMatchObject({ top: 8, maxHeight: 224 });
  });

  it("scrolls beside an anchor that must stay visible", () => {
    expect(calculateAnchoredPopoverPosition(middle, { width: 120, height: 200 }, { width: 320, height: 240 }, { keepAnchorVisible: true }))
      .toMatchObject({ placement: "bottom", top: 138, maxHeight: 94 });
  });

  it("aligns to the anchor's end edge when align is end", () => {
    expect(calculateAnchoredPopoverPosition(
      rect({ top: 40, right: 300, bottom: 74, left: 220, width: 80, height: 34 }),
      { width: 180, height: 120 },
      { width: 640, height: 400 },
      { align: "end" }
    )).toMatchObject({ left: 120, width: 180 });
  });
});

describe("calculateAnchoredPopoverPosition beside a form row", () => {
  const anchor = rect({ top: 300, right: 990, bottom: 320, left: 970, width: 20, height: 20 });
  const row = rect({ top: 300, right: 990, bottom: 500, left: 700, width: 290, height: 200 });

  it("stands at the start side of the row, level with the anchor and inside the window", () => {
    expect(calculateAnchoredPopoverPosition(anchor, { width: 100, height: 200 }, { width: 1000, height: 600 }, { minWidth: 360 }, row))
      .toEqual({ placement: "start", top: 300, left: 334, width: 360, maxHeight: 584 });
    expect(calculateAnchoredPopoverPosition(anchor, { width: 100, height: 900 }, { width: 1000, height: 600 }, { minWidth: 360, maxHeight: 420 }, row))
      .toMatchObject({ top: 172, maxHeight: 420 });
  });

  it("goes below the anchor when the window has no room beside the row", () => {
    expect(calculateAnchoredPopoverPosition(anchor, { width: 100, height: 200 }, { width: 1000, height: 600 }, { minWidth: 700 }, row))
      .toMatchObject({ placement: "bottom", top: 326 });
  });
});

describe("AnchoredPopover", () => {
  it("portals, coalesces viewport events, and reports anchor-hidden dismissal", () => {
    vi.stubGlobal("ResizeObserver", class {
      observe() {}
      disconnect() {}
    });
    const frames: FrameRequestCallback[] = [];
    vi.stubGlobal("requestAnimationFrame", vi.fn(callback => {
      frames.push(callback);
      return frames.length;
    }));
    vi.stubGlobal("cancelAnimationFrame", vi.fn());
    const anchorRef = createRef<HTMLButtonElement>();
    const host = document.createElement("div");
    document.body.appendChild(host);
    const root = createRoot(host);
    let anchorTop = 40;
    let rectReads = 0;
    const dismissals: string[] = [];
    const onPositioned = vi.fn();

    flushSync(() => root.render(
      <>
        <button ref={anchorRef}>Anchor</button>
        <AnchoredPopover anchorRef={anchorRef} open onDismiss={reason => dismissals.push(reason)} onPositioned={onPositioned}>
          <div>Portal content</div>
        </AnchoredPopover>
      </>
    ));

    Object.defineProperty(anchorRef.current!, "getBoundingClientRect", {
      configurable: true,
      value: () => {
        rectReads++;
        return rect({
          top: anchorTop,
          right: 140,
          bottom: anchorTop + 32,
          left: 40,
          width: 100,
          height: 32
        });
      }
    });
    expect(onPositioned).not.toHaveBeenCalled();
    const popover = document.body.querySelector<HTMLElement>(".studio-anchored-popover");
    expect(popover?.hasAttribute("inert")).toBe(true);
    expect(popover?.getAttribute("aria-hidden")).toBe("true");
    expect(popover?.style.visibility).toBe("");
    expect(popover?.style.opacity).toBe("0");
    flushSync(() => {
      window.dispatchEvent(new Event("resize"));
      window.dispatchEvent(new Event("resize"));
      window.dispatchEvent(new Event("scroll"));
    });
    expect(rectReads).toBe(0);
    expect(frames).toHaveLength(1);
    flushSync(() => frames.shift()?.(0));
    expect(rectReads).toBe(1);
    expect(onPositioned).toHaveBeenCalledTimes(1);

    expect(popover).not.toBeNull();
    expect(host.contains(popover)).toBe(false);
    expect(popover?.style.top).toBe("78px");
    expect(popover?.hasAttribute("inert")).toBe(false);
    expect(popover?.getAttribute("aria-hidden")).toBe("false");
    expect(popover?.style.opacity).toBe("1");

    anchorTop = 80;
    flushSync(() => {
      window.dispatchEvent(new Event("scroll"));
      window.dispatchEvent(new Event("scroll"));
    });
    expect(frames).toHaveLength(1);
    flushSync(() => frames.shift()?.(1));
    expect(rectReads).toBe(2);
    expect(popover?.style.top).toBe("118px");
    expect(onPositioned).toHaveBeenCalledTimes(1);

    anchorTop = -100;
    flushSync(() => window.dispatchEvent(new Event("scroll")));
    flushSync(() => frames.shift()?.(2));
    expect(dismissals).toEqual(["anchor-hidden"]);
    expect(onPositioned).toHaveBeenCalledTimes(1);

    cleanup = () => {
      flushSync(() => root.unmount());
      host.remove();
    };
  });

  it("measures all its content, not the box that the previous position limited", () => {
    const content = vi.spyOn(Element.prototype, "scrollHeight", "get").mockReturnValue(500);
    const bounds = vi.spyOn(HTMLElement.prototype, "getBoundingClientRect").mockImplementation(function (this: HTMLElement) {
      return this.tagName === "BUTTON" ? rect({ top: 600, bottom: 632, right: 100, width: 100, height: 32 }) : rect({ width: 100, height: 120 });
    });
    const host = document.createElement("div");
    document.body.appendChild(host);
    const root = createRoot(host);
    cleanup = () => {
      flushSync(() => root.unmount());
      host.remove();
      bounds.mockRestore();
      content.mockRestore();
    };
    function Harness({ open }: { open: boolean }) {
      const anchorRef = useRef<HTMLButtonElement>(null);
      return <><button ref={anchorRef}>Anchor</button><AnchoredPopover anchorRef={anchorRef} open={open}>Content</AnchoredPopover></>;
    }
    flushSync(() => root.render(<Harness open={false} />));
    flushSync(() => root.render(<Harness open />));
    expect(document.querySelector<HTMLElement>(".studio-anchored-popover")!.style.top).toBe("94px");
  });

  it("keeps its height when the content gets shorter, up to the height that fits", () => {
    let nextFrame: FrameRequestCallback | undefined;
    vi.stubGlobal("requestAnimationFrame", (callback: FrameRequestCallback) => { nextFrame = callback; return 1; });
    vi.stubGlobal("cancelAnimationFrame", vi.fn());
    let contentHeight = 300;
    // As in a browser, the content is at least as high as its box.
    const content = vi.spyOn(Element.prototype, "scrollHeight", "get").mockImplementation(function (this: Element) {
      return Math.max(contentHeight, parseFloat((this as HTMLElement).style.minHeight) || 0);
    });
    const bounds = vi.spyOn(HTMLElement.prototype, "getBoundingClientRect").mockReturnValue(rect({ top: 600, bottom: 632, right: 100, width: 100, height: 32 }));
    const host = document.createElement("div");
    document.body.appendChild(host);
    const root = createRoot(host);
    cleanup = () => {
      flushSync(() => root.unmount());
      host.remove();
      bounds.mockRestore();
      content.mockRestore();
    };
    function Harness({ open }: { open: boolean }) {
      const anchorRef = useRef<HTMLButtonElement>(null);
      return <><button ref={anchorRef}>Anchor</button><AnchoredPopover anchorRef={anchorRef} open={open} keepHeight maxHeight={400}>Content</AnchoredPopover></>;
    }
    flushSync(() => root.render(<Harness open={false} />));
    flushSync(() => root.render(<Harness open />));
    const popover = document.querySelector<HTMLElement>(".studio-anchored-popover")!;
    const changeContent = (height: number) => {
      contentHeight = height;
      window.dispatchEvent(new Event("resize"));
      flushSync(() => nextFrame!(0));
    };
    expect(popover.style).toMatchObject({ top: "294px", minHeight: "300px" });
    changeContent(80);
    expect(popover.style).toMatchObject({ top: "294px", minHeight: "300px" });
    changeContent(900);
    expect(popover.style.minHeight).toBe("400px");
  });

  it("closes on Escape wherever the focus is, and returns the focus to the anchor", () => {
    const host = document.createElement("div");
    document.body.appendChild(host);
    const root = createRoot(host);
    cleanup = () => {
      flushSync(() => root.unmount());
      host.remove();
    };
    function Harness() {
      const anchorRef = useRef<HTMLButtonElement>(null);
      const [open, setOpen] = useState(false);
      return <>
        <button ref={anchorRef} onClick={() => setOpen(true)}>Anchor</button>
        <AnchoredPopover anchorRef={anchorRef} open={open} onDismiss={() => setOpen(false)}><button>Inside</button></AnchoredPopover>
      </>;
    }
    flushSync(() => root.render(<Harness />));
    const anchor = host.querySelector("button")!;
    for (const focused of [() => document.querySelector<HTMLElement>(".studio-anchored-popover button")!, () => document.body]) {
      flushSync(() => anchor.click());
      anchor.blur();
      focused().focus();
      flushSync(() => { focused().dispatchEvent(new KeyboardEvent("keydown", { key: "Escape", bubbles: true, cancelable: true })); });
      expect(document.querySelector(".studio-anchored-popover")).toBeNull();
      expect(document.activeElement).toBe(anchor);
    }
  });
});

function rect(value: Partial<DOMRect>): DOMRect {
  return {
    x: value.left ?? 0,
    y: value.top ?? 0,
    top: 0,
    right: 0,
    bottom: 0,
    left: 0,
    width: 0,
    height: 0,
    toJSON: () => ({}),
    ...value
  } as DOMRect;
}
