// @vitest-environment node

import { describe, expect, it } from "vitest";
import { read } from "./themeTestUtils";

describe("Studio dialog isolation from collection empty-states", () => {
  it("keeps overlay and content in a stacking layer and the empty-state inert while open", () => {
    expect(read("../app/ui/overlay/StudioDialog.tsx")).not.toContain("studio-dialog-layer");
    expect(read("../app/ui/overlay/StudioDialog.tsx")).toContain('className="studio-dialog-overlay"');
    const dialogCss = read("../app/ui/overlay/StudioDialog.css");
    expect(dialogCss).toMatch(/\.studio-dialog-overlay \{[\s\S]*isolation:\s*isolate/);
    expect(dialogCss).toMatch(/\.studio-dialog \{[\s\S]*isolation:\s*isolate/);
    expect(dialogCss).toMatch(/\.studio-dialog \{[\s\S]*background:\s*var\(--studio-surface\)/);
    expect(read("../app/ui/layout/page.css")).toContain("body:has(.studio-dialog-overlay) .studio-collection-empty");
    expect(read("../app/ui/layout/page.css")).toMatch(/body:has\(\.studio-dialog-overlay\) \.studio-collection-empty \{\s*pointer-events:\s*none;/);
    const components = read("../app/ui/components.css");
    const start = components.indexOf("@keyframes studio-dialog-in");
    expect(start).toBeGreaterThan(-1);
    const from = components.indexOf("from {", start);
    const fromBlock = components.slice(from, components.indexOf("}", from));
    expect(fromBlock).not.toMatch(/opacity:\s*0/);
  });
});
