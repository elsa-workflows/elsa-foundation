import React from "react";
import { flushSync } from "react-dom";
import { createRoot } from "react-dom/client";
import { afterEach, describe, expect, it, vi } from "vitest";
import { StudioCodeChip } from "../identity/CodeChip";

let unmount: (() => void) | null = null;
afterEach(() => {
  unmount?.();
  unmount = null;
  vi.restoreAllMocks();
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

describe("StudioCodeChip", () => {
  it("renders inline monospace text without a copy button by default", () => {
    const host = mount(<StudioCodeChip>Studio:BackendModuleManagementApiKey</StudioCodeChip>);
    expect(host.querySelector("code.studio-code-chip-value")?.textContent).toBe("Studio:BackendModuleManagementApiKey");
    expect(host.querySelector("button")).toBeNull();
  });

  it("copies copyValue and announces copied status when copyValue is provided", async () => {
    const writeText = vi.fn().mockResolvedValue(undefined);
    Object.defineProperty(navigator, "clipboard", {
      value: { writeText },
      configurable: true
    });

    const host = mount(
      <StudioCodeChip copyValue="https://api.example.test/v1">
        https://api.example.test/v1
      </StudioCodeChip>
    );

    const copyButton = host.querySelector<HTMLButtonElement>(".studio-code-chip-copy")!;
    expect(copyButton.getAttribute("aria-label")).toBe("Copy https://api.example.test/v1");
    flushSync(() => copyButton.click());

    await vi.waitFor(() => {
      expect(writeText).toHaveBeenCalledWith("https://api.example.test/v1");
      expect(copyButton.getAttribute("data-copied")).toBe("true");
      expect(host.querySelector('[role="status"]')?.textContent).toBe("Copied to clipboard");
    });
  });
});
