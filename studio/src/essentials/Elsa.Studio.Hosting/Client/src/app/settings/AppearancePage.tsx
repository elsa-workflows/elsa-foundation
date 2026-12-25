import { StudioPageHeader } from "@elsa-workflows/studio-ui";
import React from "react";
import { formatStudioDate, resolveStudioTimeZone, setStudioTimeZonePreference, useStudioTimeZone } from "../../sdk/timeZone";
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
    <section className="studio-page settings-page" aria-labelledby="settings-appearance-title">
      <StudioPageHeader headingLevel={2} title="Appearance" titleId="settings-appearance-title" description="These choices are kept in this browser." />

      <section className="settings-card">
        <h3 id="settings-mode-title">Mode</h3>
        <div className="settings-mode-list" role="radiogroup" aria-labelledby="settings-mode-title">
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
      </section>

      <section className="settings-card">
        <h3 id="settings-time-zone-title">Time zone</h3>
        <p>Studio shows and reads dates in this zone. Elsa stores them in UTC.</p>
        <select aria-labelledby="settings-time-zone-title" value={timeZone} onChange={event => setStudioTimeZonePreference(event.currentTarget.value)}>
          <option value="browser">Browser ({resolveStudioTimeZone("browser")})</option>
          {zones.map(zone => <option key={zone} value={zone}>{zone}</option>)}
        </select>
        <p>Now: <time dateTime={previewInstant.toISOString()}>{formatStudioDate(previewInstant, timeZone)}</time></p>
      </section>
    </section>
  );
}
