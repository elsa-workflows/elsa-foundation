import { StudioChoiceCardGroup, StudioDetailPage, StudioField, StudioPageSection } from "@elsa-workflows/studio-ui";
import React from "react";
import { formatStudioDate, resolveStudioTimeZone, setStudioTimeZonePreference, useStudioTimeZone } from "@elsa-workflows/studio-sdk";
import { appearanceModeLabels, appearanceModes, setAppearanceMode, useAppearanceMode, type AppearanceMode } from "../appearance";
import "./settings.css";

const modeDescriptions: Record<AppearanceMode, string> = {
  system: "Follows your operating system.",
  light: "Dark text on white.",
  dark: "Light text on dark gray.",
  "high-contrast": "White on black with clear borders."
};

function ThemePreviewSwatch({ theme }: { theme: "light" | "dark" | "high-contrast" }) {
  return (
    <span className="settings-theme-preview-pane" data-studio-theme-preview={theme}>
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

function ThemeModePreview({ mode }: { mode: AppearanceMode }) {
  return (
    <span className="settings-theme-preview" data-mode={mode} aria-hidden="true">
      {mode === "system" ? (
        <span className="settings-theme-preview-split">
          <ThemePreviewSwatch theme="light" />
          <ThemePreviewSwatch theme="dark" />
        </span>
      ) : (
        <ThemePreviewSwatch theme={mode} />
      )}
    </span>
  );
}

export function AppearancePage() {
  const mode = useAppearanceMode();
  const timeZone = useStudioTimeZone();
  const zones = [...new Set(["UTC", timeZone === "browser" ? "UTC" : timeZone, ...Intl.supportedValuesOf("timeZone")])];
  const previewInstant = new Date();

  return (
    <StudioDetailPage title="Appearance" subject="appearance" description="These choices are kept in this browser.">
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
            preview: <ThemeModePreview mode={option} />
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
