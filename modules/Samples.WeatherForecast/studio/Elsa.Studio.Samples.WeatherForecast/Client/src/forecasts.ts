import type { StudioEndpointContext } from "@elsa-workflows/studio-sdk";

export interface Forecast {
  /** The day, such as "2026-06-15". It identifies the forecast. */
  date: string;
  temperatureC: number;
  temperatureF: number;
  summary: string;
}

const url = "/_elsa/studio/samples/weather-forecast";

export const listForecasts = (host: StudioEndpointContext) => host.http.getJson<Forecast[]>(url);
export const getForecast = (host: StudioEndpointContext, date: string) => host.http.getJson<Forecast>(`${url}/${encodeURIComponent(date)}`);
export const saveForecast = (host: StudioEndpointContext, date: string, summary: string) => host.http.putJson<Forecast>(`${url}/${encodeURIComponent(date)}`, { summary });
