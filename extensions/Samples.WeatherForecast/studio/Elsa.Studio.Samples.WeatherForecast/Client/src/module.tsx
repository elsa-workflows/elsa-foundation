import React from "react";
import { CloudSun } from "lucide-react";
import { useStudioRouteLocation, type ElsaStudioModuleApi } from "@elsa-workflows/studio-sdk";
import { ForecastPage } from "./ForecastPage";
import { ForecastsPage } from "./ForecastsPage";

export function register(api: ElsaStudioModuleApi) {
  api.navigation.add({
    id: "weather-forecast-sample",
    label: "Weather",
    path: "/weather",
    placement: "operate",
    order: 120,
    icon: CloudSun
  });
  api.routes.add({
    id: "weather-forecast-sample",
    label: "Weather",
    path: "/weather",
    component: ({ navigate }) => <ForecastsPage api={api} navigate={navigate} />
  });
  api.routes.add({
    id: "weather-forecast-sample.detail",
    label: "Forecast",
    path: "/weather/:date",
    component: function ForecastRoute({ navigate }) {
      const date = decodeURIComponent(useStudioRouteLocation().pathname.split("/")[2]);
      return <ForecastPage key={date} api={api} date={date} navigate={navigate} />;
    }
  });
}
