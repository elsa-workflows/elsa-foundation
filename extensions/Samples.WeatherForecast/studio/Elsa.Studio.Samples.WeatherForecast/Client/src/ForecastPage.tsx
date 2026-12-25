import React, { useCallback, useEffect, useState } from "react";
import { StudioHttpError, useStudioUnsavedChanges, type ElsaStudioModuleApi } from "@elsa-workflows/studio-sdk";
import { StudioDetailPage, StudioFactList, StudioField, StudioPageSection, StudioShellBreadcrumbs } from "@elsa-workflows/studio-ui";
import { getForecast, saveForecast, type Forecast } from "./forecasts";

/** One forecast, with a field to change. Leaving with an unsaved change asks first. */
export function ForecastPage({ api, date, navigate }: { api: ElsaStudioModuleApi; date: string; navigate(path: string): void }) {
  const [forecast, setForecast] = useState<Forecast>();
  const [error, setError] = useState<string | null>(null);
  const [loading, setLoading] = useState(true);
  const [edited, setEdited] = useState<string>();
  const [saving, setSaving] = useState(false);
  const [saveError, setSaveError] = useState<string | null>(null);

  // Only what the user typed is kept apart, so a refresh can't replace it.
  const summary = edited ?? forecast?.summary ?? "";
  const dirty = forecast !== undefined && summary !== forecast.summary;

  const load = useCallback(async () => {
    setLoading(true);
    setError(null);
    try { setForecast(await getForecast(api.host, date)); }
    catch (failure) {
      setError(failure instanceof StudioHttpError && failure.status === 404 ? "There is no forecast for this date." : "Check your connection to the server.");
    }
    finally { setLoading(false); }
  }, [api, date]);
  useEffect(() => { void load(); }, [load]);

  async function save() {
    setSaving(true);
    setSaveError(null);
    try {
      setForecast(await saveForecast(api.host, date, summary));
      setEdited(undefined);
      api.notifications?.notify({ level: "success", title: "Forecast saved." });
    }
    catch { setSaveError("The forecast could not be saved. Check your connection and try again."); }
    finally { setSaving(false); }
  }
  function edit(value?: string) {
    setEdited(value);
    setSaveError(null);
  }

  useStudioUnsavedChanges({ dirty, saving, dialogs: api.dialogs, subject: "forecast" });

  return <StudioDetailPage title={`Forecast for ${date}`} subject="forecast" loading={loading} error={error} onRefresh={load}
    breadcrumbs={<StudioShellBreadcrumbs items={[{ label: "Weather", onClick: () => navigate("/weather"), disabled: saving }]} current={date} />}
    save={{ dirty, saving, error: saveError, onSave: save, onDiscard: () => edit() }}>
    {forecast ? <StudioPageSection title="Details">
      <StudioField label="Summary"><input value={summary} onChange={event => edit(event.target.value)} /></StudioField>
      <StudioFactList>
        <div><dt>Temperature</dt><dd>{forecast.temperatureC} °C ({forecast.temperatureF} °F)</dd></div>
      </StudioFactList>
    </StudioPageSection> : null}
  </StudioDetailPage>;
}
