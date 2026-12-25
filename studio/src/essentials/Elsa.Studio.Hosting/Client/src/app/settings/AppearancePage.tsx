import { StudioDetailPage, StudioField, StudioPageSection } from "@elsa-workflows/studio-ui";
import React from "react";
import { formatStudioDate, resolveStudioTimeZone, setStudioTimeZonePreference, useStudioTimeZone } from "@elsa-workflows/studio-sdk";
import { appearanceModes, setAppearanceMode, useAppearanceMode, type AppearanceMode } from "../appearance";

const modeLabels: Record<AppearanceMode, { label: string; description: string }> = {
  system: { label: "System", description: "Follows your operating system." },
  light: { label: "Light", description: "Dark text on white." },
  dark: { label: "Dark", description: "Light text on dark gray." },
  "high-contrast": { label: "High contrast", description: "White on black with clear borders." }
};

export function AppearancePage() {
  const mode = useAppearanceMode();
  const timeZone = useStudioTimeZone();
  const zones = [...new Set(["UTC", timeZone === "browser" ? "UTC" : timeZone, ...Intl.supportedValuesOf("timeZone")])];
  const previewInstant = new Date();

  return (
    <StudioDetailPage title="Appearance" subject="appearance" description="These choices are kept in this browser.">
      <StudioPageSection title="Mode">
        <div className="settings-mode-list" role="radiogroup" aria-label="Mode">
          {appearanceModes.map(option => (
            <label key={option} className="settings-mode">
              <input type="radio" name="studio-appearance-mode" value={option} checked={mode === option} onChange={() => setAppearanceMode(option)} />
              <span>
                <strong>{modeLabels[option].label}</strong>
                <small>{modeLabels[option].description}</small>
              </span>
            </label>
          ))}
        </div>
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
