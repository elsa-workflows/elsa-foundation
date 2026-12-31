import { useSyncExternalStore, type CSSProperties } from "react";
import { getStudioRuntimeConfig, safeBrandColor, safeBrandUrl, type StudioTheme } from "./runtime";
import { getStudioThemes, themeAttribute } from "./themes";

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

export const studioThemeStorageKey = "elsa-studio-theme";

const listeners = new Set<() => void>();
/** Keeps the choice for this session when browser storage is blocked. */
let sessionMode: AppearanceMode | undefined;
let sessionThemeId: string | undefined;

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

function getStudioThemeId(): string {
  const themes = getStudioThemes();
  // Ignores case, like the configuration keys the ids come from.
  const offered = (id: string | null | undefined) => themes.find(theme => theme.id.toLowerCase() === id?.toLowerCase())?.id;
  let stored: string | null | undefined = sessionThemeId;
  try {
    stored ??= window.localStorage.getItem(studioThemeStorageKey);
  } catch { /* Storage is blocked: the host's default applies. */ }
  return offered(stored) ?? offered(getStudioRuntimeConfig().appearance?.theme) ?? themes[0].id;
}

export function setStudioTheme(id: string) {
  try {
    window.localStorage.setItem(studioThemeStorageKey, id);
    sessionThemeId = undefined;
  } catch {
    sessionThemeId = id;
  }
  applyAppearance();
  listeners.forEach(notify => notify());
}

export function useStudioTheme(): StudioTheme {
  return findTheme(useSyncExternalStore(subscribe, getStudioThemeId));
}

function findTheme(id: string): StudioTheme {
  return getStudioThemes().find(theme => theme.id === id)!;
}

/** The attributes that give one element the look of a theme, whatever the current one is. */
export function themePreview(mode: "light" | "dark" | "high-contrast", theme: StudioTheme) {
  const brand = getBrandColor(theme);
  return {
    "data-studio-theme-preview": mode,
    ...(mode !== "high-contrast" && {
      "data-studio-theme": themeAttribute(theme),
      "data-studio-brand": brand && "",
      style: { "--studio-brand": brand } as CSSProperties
    })
  };
}

/** A theme's own accent color, else the host's brand color. */
function getBrandColor(theme: StudioTheme): string | undefined {
  return safeBrandColor(theme.accentColor) ?? safeBrandColor(getStudioRuntimeConfig().branding?.accentColor);
}

function subscribe(onChange: () => void) {
  listeners.add(onChange);
  return () => { listeners.delete(onChange); };
}

/**
 * Publishes the mode, the theme and its brand color on <html>, where the design tokens key on them.
 * `data-theme-mode` is the light or dark color scheme; `data-theme-appearance` is the exact mode.
 * High contrast is one shared look, so it has no `data-studio-theme`.
 */
function applyAppearance() {
  const root = document.documentElement;
  const mode = resolveMode(getAppearanceMode());
  root.setAttribute("data-theme-mode", mode === "light" ? "light" : "dark");
  root.setAttribute("data-theme-appearance", mode);
  const theme = findTheme(getStudioThemeId());
  if (mode === "high-contrast") root.removeAttribute("data-studio-theme");
  else root.setAttribute("data-studio-theme", themeAttribute(theme));

  const brand = getBrandColor(theme);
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
  // Every theme's stylesheet, because the Appearance page previews them all.
  for (const theme of getStudioThemes()) {
    const href = safeBrandUrl(theme.stylesheetUrl);
    if (href) document.head.append(Object.assign(document.createElement("link"), { rel: "stylesheet", href }));
  }
  applyAppearance();
  for (const query of ["(prefers-color-scheme: dark)", "(prefers-contrast: more)"])
    window.matchMedia(query).addEventListener("change", applyAppearance);
}
