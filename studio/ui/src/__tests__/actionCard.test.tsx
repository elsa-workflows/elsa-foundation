import React from "react";
import { flushSync } from "react-dom";
import { createRoot } from "react-dom/client";
import { afterEach, describe, expect, it, vi } from "vitest";
import { StudioActionCard, StudioActionCardGrid } from "../layout/ActionCard";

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

describe("StudioActionCard & StudioActionCardGrid", () => {
  it("renders anchor, button, and static article cards inside an equal-height grid", () => {
    const onButtonClick = vi.fn();
    const host = mount(
      <StudioActionCardGrid columns={3}>
        <StudioActionCard
          title="Structured logs"
          description="Inspect live host events"
          icon={<span data-testid="icon-logs" />}
          tone="accent"
          href="/diagnostics/logs"
        />
        <StudioActionCard
          title="New workflow"
          description="Start from a blank canvas"
          tone="success"
          onClick={onButtonClick}
        />
        <StudioActionCard
          title="Feature flag"
          description="Toggle capability"
          footer={<span data-testid="footer-control">Enabled</span>}
        />
      </StudioActionCardGrid>
    );

    const grid = host.querySelector(".studio-action-card-grid")!;
    expect(grid.getAttribute("data-columns")).toBe("3");

    const link = host.querySelector<HTMLAnchorElement>("a.studio-action-card")!;
    expect(link.getAttribute("href")).toBe("/diagnostics/logs");
    expect(link.getAttribute("data-interactive")).toBe("true");
    expect(link.querySelector(".studio-action-card-icon")?.getAttribute("data-tone")).toBe("accent");
    expect(link.querySelector('[data-testid="icon-logs"]')).not.toBeNull();

    const button = host.querySelector<HTMLButtonElement>("button.studio-action-card")!;
    expect(button.getAttribute("data-interactive")).toBe("true");
    flushSync(() => button.click());
    expect(onButtonClick).toHaveBeenCalledOnce();

    const article = host.querySelector<HTMLElement>("article.studio-action-card")!;
    expect(article.getAttribute("data-interactive")).toBeNull();
    expect(article.querySelector('[data-testid="footer-control"]')?.textContent).toBe("Enabled");
  });

  it("disables interactive button cards and renders disabled href cards as non-clickable articles", () => {
    const onClick = vi.fn();
    const host = mount(
      <StudioActionCardGrid>
        <StudioActionCard title="Disabled button" onClick={onClick} disabled />
        <StudioActionCard title="Disabled link" href="/locked" disabled />
      </StudioActionCardGrid>
    );

    const button = host.querySelector<HTMLButtonElement>("button.studio-action-card")!;
    expect(button.disabled).toBe(true);
    flushSync(() => button.click());
    expect(onClick).not.toHaveBeenCalled();

    expect(host.querySelector("a.studio-action-card")).toBeNull();
    const article = host.querySelector("article.studio-action-card")!;
    expect(article.getAttribute("data-disabled")).toBe("true");
  });
});
