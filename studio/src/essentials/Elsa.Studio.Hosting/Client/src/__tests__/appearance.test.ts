import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import type { AppearanceMode } from "../app/appearance";

type Appearance = typeof import("../app/appearance");

const preferences = { "(prefers-color-scheme: dark)": false, "(prefers-contrast: more)": false };
const changes = new Set<() => void>();
let appearance: Appearance;

async function load(runtime: Record<string, unknown> = {}) {
  window.__ELSA_STUDIO_RUNTIME__ = runtime as typeof window.__ELSA_STUDIO_RUNTIME__;
  vi.resetModules();
  appearance = await import("../app/appearance");
  appearance.startAppearance();
}

function prefer(next: Partial<typeof preferences>) {
  Object.assign(preferences, next);
  changes.forEach(change => change());
}

const applied = () => [document.documentElement.getAttribute("data-theme-mode"), document.documentElement.getAttribute("data-theme-appearance")];

beforeEach(() => {
  localStorage.clear();
  changes.clear();
  Object.assign(preferences, { "(prefers-color-scheme: dark)": false, "(prefers-contrast: more)": false });
  vi.stubGlobal("matchMedia", (query: keyof typeof preferences) => ({
    get matches() { return preferences[query]; },
    addEventListener: (_: string, change: () => void) => changes.add(change)
  }));
});

afterEach(() => {
  vi.restoreAllMocks();
  vi.unstubAllGlobals();
  delete window.__ELSA_STUDIO_RUNTIME__;
  localStorage.clear();
  for (const name of ["data-theme-mode", "data-theme-appearance", "data-studio-brand", "data-studio-theme", "style"]) document.documentElement.removeAttribute(name);
});

describe("appearance", () => {
  it("follows the OS while it changes, with contrast before color scheme", async () => {
    await load();
    expect(applied()).toEqual(["light", "light"]);
    prefer({ "(prefers-color-scheme: dark)": true });
    expect(applied()).toEqual(["dark", "dark"]);
    prefer({ "(prefers-contrast: more)": true });
    expect(applied()).toEqual(["dark", "high-contrast"]);
  });

  it.each<[AppearanceMode, string[]]>([
    ["light", ["light", "light"]],
    ["dark", ["dark", "dark"]],
    ["high-contrast", ["dark", "high-contrast"]]
  ])("keeps a chosen %s mode across OS changes and reloads", async (mode, expected) => {
    await load();
    appearance.setAppearanceMode(mode);
    prefer({ "(prefers-color-scheme: dark)": mode !== "dark" });
    expect(applied()).toEqual(expected);
    await load();
    expect(appearance.getAppearanceMode()).toBe(mode);
    expect(applied()).toEqual(expected);
  });

  it("uses the host's default until the user chooses", async () => {
    await load({ appearance: { mode: "dark" } });
    expect(appearance.getAppearanceMode()).toBe("dark");
    appearance.setAppearanceMode("light");
    expect(appearance.getAppearanceMode()).toBe("light");
  });

  it("ignores an unknown stored or configured mode", async () => {
    localStorage.setItem("elsa-studio-theme-mode", "sepia");
    await load({ appearance: { mode: "dim" } });
    expect(appearance.getAppearanceMode()).toBe("system");
  });

  it("keeps the choice for the session when storage is blocked", async () => {
    await load();
    vi.spyOn(Storage.prototype, "setItem").mockImplementation(() => { throw new Error("denied"); });
    appearance.setAppearanceMode("dark");
    expect(appearance.getAppearanceMode()).toBe("dark");
    expect(applied()).toEqual(["dark", "dark"]);
  });

  it("publishes a valid brand color and nothing else", async () => {
    await load({ branding: { accentColor: "#0f766e" } });
    expect(document.documentElement.hasAttribute("data-studio-brand")).toBe(true);
    expect(document.documentElement.style.getPropertyValue("--studio-brand")).toBe("#0f766e");
    await load({ branding: { accentColor: "red; background: url(x)" } });
    expect(document.documentElement.hasAttribute("data-studio-brand")).toBe(false);
  });

  it("offers a host's theme on top of a built-in one, with its stylesheet", async () => {
    await load({ branding: { accentColor: "#0f766e" }, appearance: { theme: "Northstar", themes: [{ id: "northstar", name: "Northstar", baseTheme: "Yellow", stylesheetUrl: "/northstar.css" }] } });
    const root = document.documentElement;
    expect(root.getAttribute("data-studio-theme")).toBe("rose yellow northstar");
    expect(root.style.getPropertyValue("--studio-brand")).toBe("#facc15");
    const link = document.head.querySelector('link[href="/northstar.css"]')!;
    expect(link.getAttribute("rel")).toBe("stylesheet");
    link.remove();

    appearance.setStudioTheme("workbench");
    expect(root.getAttribute("data-studio-theme")).toBe("workbench");
    expect(root.style.getPropertyValue("--studio-brand")).toBe("#0f766e");
  });

  it("falls back to an offered theme when the chosen one is gone", async () => {
    localStorage.setItem("elsa-studio-theme", "rose");
    const northstar = { id: "northstar", name: "Northstar" };
    await load({ appearance: { includeBuiltInThemes: false, themes: [northstar] } });
    expect(document.documentElement.getAttribute("data-studio-theme")).toBe("northstar");
    await load({ appearance: { includeBuiltInThemes: false, themes: [{ id: "not valid", name: "Broken" }] } });
    expect(document.documentElement.getAttribute("data-studio-theme")).toBe("rose");
  });
});
