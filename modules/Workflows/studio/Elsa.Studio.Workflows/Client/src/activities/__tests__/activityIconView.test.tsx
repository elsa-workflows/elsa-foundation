import React from "react";
import { flushSync } from "react-dom";
import { createRoot, type Root } from "react-dom/client";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";

const loadActivityIconGlyphs = vi.hoisted(() => vi.fn());
vi.mock("../activityIconLoad", () => ({ loadActivityIconGlyphs }));

let root: Root;
let container: HTMLDivElement;

beforeEach(() => {
  vi.resetModules();
  loadActivityIconGlyphs.mockReset().mockRejectedValue(new Error("Failed to fetch dynamically imported module"));
  container = document.createElement("div");
  document.body.appendChild(container);
  root = createRoot(container);
});

afterEach(() => {
  flushSync(() => root.unmount());
  container.remove();
});

describe("renderActivityIcon", () => {
  it("keeps the placeholder when the glyph chunk fails to load", async () => {
    const { renderActivityIcon } = await import("../activityIconView");

    flushSync(() => root.render(<span data-testid="icon">{renderActivityIcon("terminal")}</span>));

    await vi.waitFor(() => {
      expect(container.querySelector("[data-testid='icon'] svg")).toBeTruthy();
      expect(container.querySelectorAll("[data-testid='icon'] rect")).toHaveLength(4);
    });
    expect(container.textContent).toBe("");
  });

  it("shows the glyph when only the preload failed", async () => {
    loadActivityIconGlyphs.mockRejectedValueOnce(new Error("offline"))
      .mockResolvedValue({ ActivityIconGlyph: () => <i>glyph</i> });
    const { ActivityIconGlyph, renderActivityIcon } = await import("../activityIconView");
    await ActivityIconGlyph.preload();

    flushSync(() => root.render(renderActivityIcon("terminal")));

    await vi.waitFor(() => expect(container.textContent).toBe("glyph"));
  });
});
