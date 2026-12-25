import React, { useState } from "react";
import { createRoot } from "react-dom/client";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { DiagnosticsPage } from "../../src/essentials/Elsa.Studio.Hosting/Client/src/app/diagnostics/DiagnosticsPage";
import { getStudioNavigation } from "../../src/essentials/Elsa.Studio.Hosting/Client/src/app/navigation/studioNavigation";
import { ShellFrame } from "../../src/essentials/Elsa.Studio.Hosting/Client/src/app/shell/ShellFrame";
import { filterAccessibleNavigation } from "../../src/essentials/Elsa.Studio.Hosting/Client/src/app/navigation/placement";
import type { ElsaStudioModuleApi, StudioNavigationContribution } from "../../src/essentials/Elsa.Studio.Hosting/Client/src/sdk";
import "../../src/essentials/Elsa.Studio.Hosting/Client/src/app/styles.css";
import { setAppearanceMode } from "../../src/essentials/Elsa.Studio.Hosting/Client/src/app/appearance";

const theme = new URLSearchParams(window.location.search).get("theme") === "dark" ? "dark" : "light";
setAppearanceMode(theme);

const contributedNavigation: StudioNavigationContribution[] = [
  { id: "open-telemetry", label: "OpenTelemetry", path: "/diagnostics/open-telemetry", parentId: "diagnostics", order: 880 },
  { id: "structured-logs", label: "Structured logs", path: "/diagnostics/structured-logs", parentId: "diagnostics", order: 860 },
  { id: "console", label: "Console", description: "Follow what the server and Studio write to their consoles.", path: "/diagnostics/console", parentId: "diagnostics", order: 840 },
  { id: "custom-audit", label: "Database audit", path: "/diagnostics/audit", parentId: "diagnostics", order: 900 }
];

const hostNavigation = getStudioNavigation(contributedNavigation);
const filteredNavigation = filterAccessibleNavigation(hostNavigation, {
  enabledFeatures: new Set(["open-telemetry", "structured-logs", "console", "workflows"]),
  authenticated: true,
  roles: [],
  permissions: []
});

function FixtureWidget() {
  return <p>Host diagnostics widget remains visible.</p>;
}

const api = {
  diagnosticsWidgets: {
    list: () => [{ id: "fixture-widget", title: "Fixture widget", component: FixtureWidget }]
  }
} as unknown as ElsaStudioModuleApi;

const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });

export function DiagnosticsIndexFixture() {
  const [path, setPath] = useState("/diagnostics");
  const navigate = (nextPath: string) => {
    window.history.pushState({}, "", nextPath);
    setPath(nextPath);
  };

  return (
    <ShellFrame
      navigation={hostNavigation}
      panels={[]}
      path={path}
      title="Diagnostics"
      onNavigate={navigate}
    >
      <output data-testid="diagnostics-route" aria-live="polite">{path}</output>
      <DiagnosticsPage api={api} navigation={filteredNavigation} navigate={navigate} />
    </ShellFrame>
  );
}

createRoot(document.getElementById("root")!).render(
  <QueryClientProvider client={queryClient}>
    <DiagnosticsIndexFixture />
  </QueryClientProvider>
);
