import React, { useCallback, useEffect, useState } from "react";
import type { ElsaStudioModuleApi } from "@elsa-workflows/studio-sdk";
import { StudioCollectionPage } from "@elsa-workflows/studio-ui";
import { CloudSun } from "lucide-react";
import { listForecasts, type Forecast } from "./forecasts";

/** The list. The template words and lays out its states, the page only loads the data. */
export function ForecastsPage({ api, navigate }: { api: ElsaStudioModuleApi; navigate(path: string): void }) {
  const [forecasts, setForecasts] = useState<Forecast[]>([]);
  const [error, setError] = useState<string | null>(null);
  const [loading, setLoading] = useState(true);

  const load = useCallback(async () => {
    setLoading(true);
    setError(null);
    try { setForecasts(await listForecasts(api.host)); }
    catch { setError("Check your connection to the server."); }
    finally { setLoading(false); }
  }, [api]);
  useEffect(() => { void load(); }, [load]);

  return <StudioCollectionPage title="Weather forecast" description="A sample module with its own server endpoints and Studio pages."
    resource={{ singular: "forecast", plural: "forecasts" }} items={forecasts} getKey={forecast => forecast.date}
    loading={loading} error={error} onRefresh={load} onOpen={forecast => navigate(`/weather/${forecast.date}`)}
    empty={{ icon: <CloudSun size={20} />, description: "The sample server has no forecasts." }}
    columns={[
      { id: "date", header: "Date", render: forecast => forecast.date },
      { id: "summary", header: "Summary", render: forecast => forecast.summary },
      { id: "celsius", header: "°C", kind: "number", render: forecast => `${forecast.temperatureC} °C` },
      { id: "fahrenheit", header: "°F", kind: "number", render: forecast => `${forecast.temperatureF} °F` }
    ]} />;
}
