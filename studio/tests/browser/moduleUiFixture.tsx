import { CopyableIdentifier, StudioDataGrid } from "@elsa-workflows/studio-ui";
import { useState } from "react";
import { createRoot } from "react-dom/client";
import type { ElsaStudioModuleApi } from "@elsa-workflows/studio-sdk";
import { ForecastPage } from "../../../extensions/Samples.WeatherForecast/studio/Elsa.Studio.Samples.WeatherForecast/Client/src/ForecastPage";
import { ForecastsPage } from "../../../extensions/Samples.WeatherForecast/studio/Elsa.Studio.Samples.WeatherForecast/Client/src/ForecastsPage";
// Deliberately no host stylesheet: exercise the public primitive rules.
import "../../ui/src/styles.css";

async function send(path: string, init?: RequestInit) {
  const response = await fetch(path, init);
  if (!response.ok) throw new Error("Forecast request failed.");
  return response.json();
}
const api = {
  dialogs: { confirm: async () => false },
  host: { http: { getJson: send, putJson: (path: string, body: unknown) => send(path, { method: "PUT", body: JSON.stringify(body) }) } }
} as unknown as ElsaStudioModuleApi;

function ModuleUiFixture() {
  const [selected, setSelected] = useState<string>();
  const [path, navigate] = useState("/weather");
  return <main style={{ padding: 12, minWidth: 0 }}>
    {path === "/weather" ? <ForecastsPage api={api} navigate={navigate} /> : <ForecastPage api={api} date={path.split("/").at(-1)!} navigate={navigate} />}
    <section aria-label="Public identifier" style={{ maxWidth: 300 }}><CopyableIdentifier label="Example ID" value="module-example-0123456789abcdef0123456789abcdef" /></section>
    <section aria-label="Selectable public collection">
      <StudioDataGrid items={[{ id: "first-row" }, { id: "second-row" }]} getKey={item => item.id}
        selectedKey={selected} onSelect={item => setSelected(item.id)}
        columns={[{ id: "identifier", header: "Identifier", render: item => <CopyableIdentifier label="Row ID" value={item.id} /> }]} />
    </section>
  </main>;
}

createRoot(document.getElementById("root")!).render(<ModuleUiFixture />);
