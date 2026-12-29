import { useSyncExternalStore } from "react";
import { getStudioRuntimeConfig, safeBrandColor } from "./runtime";

/**
 * The mode the user picked. `system` follows the OS contrast and color-scheme preferences while
 * they change; the other three stay put.
 */
export const appearanceModes = ["system", "light", "dark", "high-contrast"] as const;
export type AppearanceMode = typeof appearanceModes[number];

export const appearanceModeLabels: Record<AppearanceMode, string> = {
  system: "System",
  light: "Light",
  dark: "Dark",
  "high-contrast": "High contrast"
};

export const appearanceModeStorageKey = "elsa-studio-theme-mode";

/** The built-in looks: `workbench` is tokens.css itself, the others are in themes.css. */
export const studioThemes = ["workbench", "rose"] as const;
export type StudioTheme = typeof studioThemes[number];

export const studioThemeLabels: Record<StudioTheme, string> = { workbench: "Workbench", rose: "Rose" };

export const studioThemeStorageKey = "elsa-studio-theme";

const listeners = new Set<() => void>();
/** Keeps the choice for this session when browser storage is blocked. */
let sessionMode: AppearanceMode | undefined;
let sessionTheme: StudioTheme | undefined;

export function isAppearanceMode(value: unknown): value is AppearanceMode {
  return (appearanceModes as readonly unknown[]).includes(value);
}

/** The mode a user without a stored choice gets: the host's default, else the OS preference. */
export function getDefaultAppearanceMode(): AppearanceMode {
  const configured = getStudioRuntimeConfig().appearance?.mode;
  return isAppearanceMode(configured) ? configured : "system";
}

export function getAppearanceMode(): AppearanceMode {
  if (sessionMode) return sessionMode;
  try {
    const stored = window.localStorage.getItem(appearanceModeStorageKey);
    return isAppearanceMode(stored) ? stored : getDefaultAppearanceMode();
  } catch {
    return getDefaultAppearanceMode();
  }
}

export function setAppearanceMode(mode: AppearanceMode) {
  try {
    window.localStorage.setItem(appearanceModeStorageKey, mode);
    sessionMode = undefined;
  } catch {
    sessionMode = mode;
  }
  applyAppearance();
  listeners.forEach(notify => notify());
}

export function useAppearanceMode(): AppearanceMode {
  return useSyncExternalStore(subscribe, getAppearanceMode);
}

export function getStudioTheme(): StudioTheme {
  if (sessionTheme) return sessionTheme;
  try {
    const stored = window.localStorage.getItem(studioThemeStorageKey);
    return studioThemes.find(theme => theme === stored) ?? "workbench";
  } catch {
    return "workbench";
  }
}

export function setStudioTheme(theme: StudioTheme) {
  try {
    window.localStorage.setItem(studioThemeStorageKey, theme);
    sessionTheme = undefined;
  } catch {
    sessionTheme = theme;
  }
  applyAppearance();
  listeners.forEach(notify => notify());
}

export function useStudioTheme(): StudioTheme {
  return useSyncExternalStore(subscribe, getStudioTheme);
}

function subscribe(onChange: () => void) {
  listeners.add(onChange);
  return () => { listeners.delete(onChange); };
}

/**
 * Publishes the mode, the theme and the host's brand color on <html>, where the design tokens key on them.
 * `data-theme-mode` is the light or dark color scheme; `data-theme-appearance` is the exact mode.
 * High contrast is one shared look, so it has no `data-studio-theme`.
 */
function applyAppearance() {
  const root = document.documentElement;
  const mode = resolveMode(getAppearanceMode());
  root.setAttribute("data-theme-mode", mode === "light" ? "light" : "dark");
  root.setAttribute("data-theme-appearance", mode);
  if (mode === "high-contrast") root.removeAttribute("data-studio-theme");
  else root.setAttribute("data-studio-theme", getStudioTheme());

  const brand = safeBrandColor(getStudioRuntimeConfig().branding?.accentColor);
  root.toggleAttribute("data-studio-brand", brand !== undefined);
  if (brand) root.style.setProperty("--studio-brand", brand);
}

function resolveMode(mode: AppearanceMode): Exclude<AppearanceMode, "system"> {
  if (mode !== "system") return mode;
  if (window.matchMedia("(prefers-contrast: more)").matches) return "high-contrast";
  return window.matchMedia("(prefers-color-scheme: dark)").matches ? "dark" : "light";
}

/** Applies the appearance and keeps it in step with the OS. Call once, before the first render. */
export function startAppearance() {
  applyAppearance();
  for (const query of ["(prefers-color-scheme: dark)", "(prefers-contrast: more)"])
    window.matchMedia(query).addEventListener("change", applyAppearance);
}
