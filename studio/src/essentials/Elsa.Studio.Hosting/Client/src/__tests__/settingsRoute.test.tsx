import React from "react";
import { flushSync } from "react-dom";
import { createRoot, type Root } from "react-dom/client";
import { afterEach, beforeEach, describe, expect, it } from "vitest";
import { AuthContext } from "../auth/AuthContext";
import type { AuthContextValue } from "../auth/types";
import { getStudioNavigation } from "../app/navigation/studioNavigation";
import { AppearancePage } from "../app/settings/AppearancePage";
import { SettingsRoute } from "../app/settings/SettingsRoute";
import { isSettingsSurfacePath, settingsAccessDeniedMessage } from "../app/settings/settingsSections";
import type { StudioNavigationContribution } from "../sdk";

describe("settings and appearance", () => {
  let container: HTMLDivElement;
  let root: Root;

  async function act(update: () => void) {
    flushSync(update);
    for (let tick = 0; tick < 3; tick++) {
      await new Promise(resolve => setTimeout(resolve, 0));
    }
  }

  beforeEach(() => {
    localStorage.clear();
    container = document.createElement("div");
    document.body.append(container);
    root = createRoot(container);
  });

  afterEach(async () => {
    await act(() => root.unmount());
    container.remove();
  });

  const navigation: StudioNavigationContribution[] = [
    { id: "home", label: "Home", path: "/dashboard", placement: "home" },
    { id: "modules", label: "Modules", path: "/modules", placement: "admin" }
  ];

  it("owns legacy admin paths on getStudioNavigation items, including sub-paths", () => {
    const items = getStudioNavigation(navigation);
    expect(items.find(item => item.id === "modules")?.activePathPrefix).toBe("/modules");
    expect(items.find(item => item.id === "package-feeds")?.activePathPrefix).toBe("/package-feeds");
    expect(items.find(item => item.id === "appearance")?.activePathPrefix).toBe("/settings/appearance");
    expect(isSettingsSurfacePath("/modules", items)).toBe(true);
    expect(isSettingsSurfacePath("/modules/logs", items)).toBe(true);
    expect(isSettingsSurfacePath("/package-feeds", items)).toBe(true);
  });

  it("offers the four modes, applies the choice and stays in step with the stored mode", async () => {
    await act(() => root.render(<AppearancePage />));
    const modes = Array.from(container.querySelectorAll<HTMLButtonElement>('[role="radiogroup"][aria-label="Mode"] [role="radio"]'));
    expect(modes.map(option => option.querySelector<HTMLElement>(".settings-theme-preview")?.dataset.mode)).toEqual(["system", "light", "dark", "high-contrast"]);
    expect(modes[0].getAttribute("aria-checked")).toBe("true");

    await act(() => modes[2].click());
    expect(modes[2].getAttribute("aria-checked")).toBe("true");
    expect(document.documentElement.getAttribute("data-theme-appearance")).toBe("dark");
    expect(localStorage.getItem("elsa-studio-theme-mode")).toBe("dark");
  });

  it("applies the chosen theme, and leaves high contrast alone", async () => {
    await act(() => root.render(<AppearancePage />));
    const option = (group: string, name: string) => Array.from(container.querySelectorAll<HTMLButtonElement>(`[role="radiogroup"][aria-label="${group}"] [role="radio"]`))
      .find(radio => radio.textContent?.startsWith(name))!;

    await act(() => option("Mode", "Light").click());
    await act(() => option("Theme", "Rose").click());
    expect(document.documentElement.getAttribute("data-studio-theme")).toBe("rose");
    expect(localStorage.getItem("elsa-studio-theme")).toBe("rose");

    await act(() => option("Mode", "High contrast").click());
    expect(document.documentElement.hasAttribute("data-studio-theme")).toBe(false);
  });

  it("gates legacy admin URLs for an authenticated user without module-management:read", async () => {
    const rendered: string[] = [];
    await act(() => root.render(
      <AuthContext.Provider value={authenticatedWithoutHostControl()}>
        <SettingsRoute
          path="/modules"
          navigation={getStudioNavigation(navigation)}
          renderSection={section => {
            rendered.push(section.id);
            return <div>Host {section.label}</div>;
          }}
        />
      </AuthContext.Provider>
    ));

    expect(container.textContent).toContain(settingsAccessDeniedMessage);
    expect(container.textContent).not.toContain("Host Modules");
    expect(rendered).toEqual([]);

    await act(() => root.render(
      <AuthContext.Provider value={authenticatedWithoutHostControl()}>
        <SettingsRoute
          path="/package-feeds"
          navigation={getStudioNavigation(navigation)}
          renderSection={section => {
            rendered.push(section.id);
            return <div>Host {section.label}</div>;
          }}
        />
      </AuthContext.Provider>
    ));
    expect(container.textContent).toContain(settingsAccessDeniedMessage);
    expect(rendered).toEqual([]);
  });
});

function authenticatedWithoutHostControl(): AuthContextValue {
  return {
    session: { status: "authenticated", subject: "designer", roles: ["designer"], permissions: [] },
    capabilities: null,
    login: async () => undefined,
    logout: async () => undefined,
    refresh: async () => ({ status: "authenticated", roles: [], permissions: [] })
  };
}
