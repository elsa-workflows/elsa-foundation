import React, { useState } from "react";
import { createRoot } from "react-dom/client";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { ModulesPage } from "../../src/essentials/Elsa.Studio.Hosting/Client/src/app/modules/ModulesPage";
import { PackageFeedsPage } from "../../src/essentials/Elsa.Studio.Hosting/Client/src/app/modules/PackageFeedsPage";
import { createEndpointContext, type ElsaStudioModuleApi } from "../../src/essentials/Elsa.Studio.Hosting/Client/src/sdk";
import "../../src/essentials/Elsa.Studio.Hosting/Client/src/app/styles.css";
import { setAppearanceMode } from "../../src/essentials/Elsa.Studio.Hosting/Client/src/app/appearance";

const query = new URLSearchParams(location.search);
setAppearanceMode(query.get("theme") === "dark" ? "dark" : "light");
history.replaceState({}, "", query.get("open"));

const context = createEndpointContext(location.origin);
const api = {
  host: { ...context, hostVersion: "1.0.0", sdkVersion: "1.0.0" }, backend: context,
  dialogs: { confirm: async (options: { message: string }) => window.confirm(options.message) }
} as ElsaStudioModuleApi;
const client = new QueryClient();

function Fixture() {
  const [path, setPath] = useState(location.pathname);
  const navigate = (next: string) => { history.pushState({}, "", next); setPath(next); };
  const Page = path.startsWith("/settings/modules") ? ModulesPage : PackageFeedsPage;
  return <main className="content" style={{ padding: 16 }}><Page api={api} navigate={navigate} /></main>;
}

createRoot(document.getElementById("root")!).render(<QueryClientProvider client={client}><Fixture /></QueryClientProvider>);
