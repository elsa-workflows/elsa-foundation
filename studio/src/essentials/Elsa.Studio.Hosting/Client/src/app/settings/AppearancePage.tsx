import { StudioChoiceCardGroup, StudioDetailPage, StudioField, StudioPageSection } from "@elsa-workflows/studio-ui";
import React from "react";
import { formatStudioDate, resolveStudioTimeZone, setStudioTimeZonePreference, useStudioTimeZone } from "@elsa-workflows/studio-sdk";
import { appearanceModeLabels, appearanceModes, getBrandColor, setAppearanceMode, setStudioTheme, useAppearanceMode, useStudioTheme, type AppearanceMode } from "../appearance";
import type { StudioTheme } from "../runtime";
import { getStudioThemes, themeAttribute } from "../themes";
import "./settings.css";

const modeDescriptions: Record<AppearanceMode, string> = {
  system: "Follows your operating system.",
  light: "Dark text on white.",
  dark: "Light text on dark gray.",
  "high-contrast": "White on black with clear borders."
};

function ModeSwatch({ mode, theme }: { mode: "light" | "dark" | "high-contrast"; theme: StudioTheme }) {
  const brand = getBrandColor(theme);
  const look = mode === "high-contrast" ? {} : {
    "data-studio-theme": themeAttribute(theme),
    "data-studio-brand": brand && "",
    style: { "--studio-brand": brand } as React.CSSProperties
  };
  return (
    <span className="settings-theme-preview-pane" data-studio-theme-preview={mode} {...look}>
      <span className="settings-theme-preview-rail" />
      <span className="settings-theme-preview-canvas">
        <span className="settings-theme-preview-bar">
          <span className="settings-theme-preview-pill" />
        </span>
        <span className="settings-theme-preview-card">
          <span className="settings-theme-preview-line" />
          <span className="settings-theme-preview-line settings-theme-preview-line--short" />
        </span>
      </span>
    </span>
  );
}

function SplitSwatch({ theme }: { theme: StudioTheme }) {
  return (
    <span className="settings-theme-preview-split">
      <ModeSwatch mode="light" theme={theme} />
      <ModeSwatch mode="dark" theme={theme} />
    </span>
  );
}

export function AppearancePage() {
  const mode = useAppearanceMode();
  const theme = useStudioTheme();
  const themes = getStudioThemes();
  const timeZone = useStudioTimeZone();
  const zones = [...new Set(["UTC", timeZone === "browser" ? "UTC" : timeZone, ...Intl.supportedValuesOf("timeZone")])];
  const previewInstant = new Date();

  return (
    <StudioDetailPage title="Appearance" subject="appearance" description="These choices are kept in this browser.">
      {themes.length > 1 && <StudioPageSection title="Theme" description="High contrast looks the same in every theme.">
        <StudioChoiceCardGroup
          label="Theme"
          value={theme.id}
          onChange={setStudioTheme}
          columns={4}
          options={themes.map(option => ({
            value: option.id,
            title: option.name,
            description: option.description,
            preview: <span className="settings-theme-preview" aria-hidden="true"><SplitSwatch theme={option} /></span>
          }))}
        />
      </StudioPageSection>}

      <StudioPageSection title="Mode">
        <StudioChoiceCardGroup
          label="Mode"
          value={mode}
          onChange={setAppearanceMode}
          columns={4}
          options={appearanceModes.map(option => ({
            value: option,
            title: appearanceModeLabels[option],
            description: modeDescriptions[option],
            preview: <span className="settings-theme-preview" data-mode={option} aria-hidden="true">
              {option === "system" ? <SplitSwatch theme={theme} /> : <ModeSwatch mode={option} theme={theme} />}
            </span>
          }))}
        />
      </StudioPageSection>

      <StudioPageSection title="Dates and times" description="Studio shows and reads dates in this zone. Elsa stores them in UTC.">
        <StudioField label="Time zone" description={<>Now: <time dateTime={previewInstant.toISOString()}>{formatStudioDate(previewInstant, timeZone)}</time></>}>
          <select value={timeZone} onChange={event => setStudioTimeZonePreference(event.currentTarget.value)}>
            <option value="browser">Browser ({resolveStudioTimeZone("browser")})</option>
            {zones.map(zone => <option key={zone} value={zone}>{zone}</option>)}
          </select>
        </StudioField>
      </StudioPageSection>
    </StudioDetailPage>
  );
}
