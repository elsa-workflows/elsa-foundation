import React from "react";
import { flushSync } from "react-dom";
import { createRoot } from "react-dom/client";
import { afterEach, describe, expect, it, vi } from "vitest";
import { StudioStickyActionBar } from "../layout/StickyActionBar";

let unmount: (() => void) | null = null;
afterEach(() => {
  unmount?.();
  unmount = null;
});

function mount(element: React.ReactNode) {
  const host = document.body.appendChild(document.createElement("div"));
  const root = createRoot(host);
  unmount = () => {
    flushSync(() => root.unmount());
    host.remove();
  };
  flushSync(() => root.render(element));
  return host;
}

describe("StudioStickyActionBar", () => {
  it("renders no visible bar when hidden while keeping the status live region mounted for screen readers", () => {
    const host = mount(
      <StudioStickyActionBar
        visible={false}
        onDiscard={vi.fn()}
        primaryAction={{ label: "Save changes", onClick: vi.fn() }}
      />
    );
    expect(host.querySelector(".studio-sticky-action-bar")).toBeNull();
    const live = host.querySelector('[role="status"][aria-live="polite"]');
    expect(live).not.toBeNull();
    expect(live?.textContent).toBe("");
  });

  it("renders summary, discard, and primary actions and honors busy state", () => {
    const onDiscard = vi.fn();
    const onSave = vi.fn();
    const host = mount(
      <StudioStickyActionBar
        visible
        summary="3 unsaved changes"
        onDiscard={onDiscard}
        primaryAction={{ label: "Save changes", onClick: onSave }}
      />
    );

    const bar = host.querySelector('[role="region"][aria-label="Unsaved changes"]')!;
    expect(bar.textContent).toContain("3 unsaved changes");
    const buttons = [...bar.querySelectorAll<HTMLButtonElement>("button")];
    expect(buttons.map(b => b.textContent)).toEqual(["Discard", "Save changes"]);

    flushSync(() => buttons[0].click());
    expect(onDiscard).toHaveBeenCalledOnce();
    flushSync(() => buttons[1].click());
    expect(onSave).toHaveBeenCalledOnce();

    unmount?.();
    const busyHost = mount(
      <StudioStickyActionBar
        visible
        onDiscard={onDiscard}
        primaryAction={{ label: "Saving…", busy: true, onClick: onSave }}
      />
    );
    const busyButtons = [...busyHost.querySelectorAll<HTMLButtonElement>("button")];
    expect(busyButtons[0].disabled).toBe(true);
    expect(busyButtons[1].disabled).toBe(true);
    expect(busyButtons[1].getAttribute("aria-busy")).toBe("true");
  });

  it("keeps the keyboard position on the page when discarding removes the bar", () => {
    function Page() {
      const [dirty, setDirty] = React.useState(true);
      return <StudioStickyActionBar visible={dirty} onDiscard={() => setDirty(false)} primaryAction={{ label: "Save changes" }} />;
    }
    const host = mount(<Page />);
    const discard = host.querySelector<HTMLButtonElement>("button")!;
    discard.focus();
    flushSync(() => discard.click());
    expect(host.querySelector(".studio-sticky-action-bar")).toBeNull();
    expect(document.activeElement).toBe(host.querySelector('[role="status"]'));
  });
});
