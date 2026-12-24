import React, { useCallback, useEffect, useState } from "react";
import type { ElsaStudioModuleApi } from "@elsa-workflows/studio-sdk";
import { StudioCollectionPage } from "@elsa-workflows/studio-ui";
import { CloudSun } from "lucide-react";

interface Forecast {
  date: string;
  temperatureC: number;
  temperatureF: number;
  summary: string;
}

let moduleApi: ElsaStudioModuleApi;

export function register(api: ElsaStudioModuleApi) {
  moduleApi = api;

  api.navigation.add({
    id: "weather-forecast-sample",
    label: "Weather",
    path: "/weather",
    placement: "operate",
    order: 120,
    iconColor: "var(--studio-nav-icon-teal)"
  });

  api.routes.add({
    id: "weather-forecast-sample",
    label: "Weather",
    path: "/weather",
    component: WeatherPage
  });
}

export function WeatherPage() {
  const [forecasts, setForecasts] = useState<Forecast[]>([]);
  const [error, setError] = useState<string | null>(null);
  const [loading, setLoading] = useState(true);

  const load = useCallback(async () => {
    setLoading(true);
    setError(null);
    try {
      setForecasts(await moduleApi.host.http.getJson<Forecast[]>("/_elsa/studio/samples/weather-forecast"));
    } catch (cause) {
      setError(cause instanceof Error ? cause.message : String(cause));
    } finally {
      setLoading(false);
    }
  }, []);
  useEffect(() => { void load(); }, [load]);

  return <StudioCollectionPage title="Weather forecast" description="A sample module with its own server endpoint and Studio page."
    resource={{ singular: "forecast", plural: "forecasts" }} items={forecasts} getKey={forecast => forecast.date}
    loading={loading} error={error} onRefresh={load}
    empty={{ icon: <CloudSun size={20} />, description: "The sample server has no forecasts." }}
    columns={[
      { id: "date", header: "Date", render: forecast => forecast.date },
      { id: "summary", header: "Summary", render: forecast => forecast.summary },
      { id: "celsius", header: "°C", kind: "number", render: forecast => `${forecast.temperatureC} °C` },
      { id: "fahrenheit", header: "°F", kind: "number", priority: "low", render: forecast => `${forecast.temperatureF} °F` }
    ]} />;
}
