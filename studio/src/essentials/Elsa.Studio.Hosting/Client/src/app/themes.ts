import { getStudioRuntimeConfig, safeBrandColor, type StudioTheme } from "./runtime";

/** The looks Studio ships. `workbench` is tokens.css itself; themes.css has the token values of the others. */
const builtInThemes: StudioTheme[] = [
  { id: "workbench", name: "Workbench", description: "Cool gray, with a dark sidebar." },
  { id: "rose", name: "Rose", description: "Rose on faint lavender." },
  { id: "orange", name: "Orange", description: "Bright orange on faint lavender.", baseTheme: "rose", accentColor: "#f97316" },
  { id: "yellow", name: "Yellow", description: "Bright yellow on faint lavender.", baseTheme: "rose", accentColor: "#facc15" },
  { id: "green", name: "Green", description: "Deep green on faint lavender.", baseTheme: "rose", accentColor: "#0f766e" },
  { id: "violet", name: "Violet", description: "Violet on faint lavender.", baseTheme: "rose", accentColor: "#6d3fd1" },
  { id: "graphite", name: "Graphite", description: "Grays only, so status colors stand out.", baseTheme: "rose", accentColor: "#404040" }
];

/** The themes the user can pick: the built-in ones, then the host's own. Never an empty list. */
export function getStudioThemes(): StudioTheme[] {
  const { themes = [], includeBuiltInThemes = true } = getStudioRuntimeConfig().appearance ?? {};
  const hostThemes = themes
    // The id goes into a space-separated attribute that stylesheets match on.
    .filter(({ id }) => /^[a-z0-9-]+$/i.test(id) && !findBuiltIn(id))
    .map(theme => ({ ...theme, accentColor: safeBrandColor(theme.accentColor) ?? findBuiltIn(theme.baseTheme)?.accentColor }));
  return hostThemes.length > 0 && !includeBuiltInThemes ? hostThemes : [...builtInThemes, ...hostThemes];
}

/** The value of `data-studio-theme`: the built-in themes it starts from, then the theme itself. */
export function themeAttribute(theme: StudioTheme): string {
  const base = findBuiltIn(theme.baseTheme);
  return [base?.baseTheme, base?.id, theme.id].filter(Boolean).join(" ");
}

function findBuiltIn(id: string | undefined): StudioTheme | undefined {
  return builtInThemes.find(theme => theme.id === id?.toLowerCase());
}
