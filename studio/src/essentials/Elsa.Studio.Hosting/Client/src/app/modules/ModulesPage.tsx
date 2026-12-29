import React, { useState } from "react";
import { Boxes } from "lucide-react";
import { useStudioRouteLocation, type ElsaStudioModuleApi } from "@elsa-workflows/studio-sdk";
import { StudioCodeChip, StudioCollectionPage, useStudioListSearch } from "@elsa-workflows/studio-ui";
import { settingsPathFor } from "../settings/settingsPaths";
import { ModuleDetailPage } from "./ModuleDetailPage";
import { backendManagementApiKeySetting, hostIdOf, hostViews, notConnected, problemsOf } from "./moduleManagementApi";
import { ModuleStatusChip } from "../ModuleStatusChip";
import { useHostRegistry } from "./useHostRegistry";
import "./modules.css";

const modulesPath = settingsPathFor({ id: "modules" });
const builtIn = "Built in";

/** The modules of the server or of Studio itself, and at an address below the list one of them. */
export function ModulesPage({ api, navigate }: { api: ElsaStudioModuleApi; navigate(path: string): void }) {
  const { pathname, searchParams } = useStudioRouteLocation();
  const [hostSegment, moduleSegment] = pathname.startsWith(`${modulesPath}/`) ? pathname.slice(modulesPath.length + 1).split("/") : [];
  const hostId = hostIdOf(hostSegment ?? searchParams.get("host"));
  const { registry, notConnected: unconnected, error, loading, refresh } = useHostRegistry(api, hostId);
  const [search, setSearch] = useStudioListSearch();
  const [source, setSource] = useState("");

  const modules = registry?.modules ?? [];
  if (moduleSegment) {
    const module = modules.find(item => encodeURIComponent(item.id) === moduleSegment);
    return <ModuleDetailPage key={`${hostId}/${moduleSegment}`} hostId={hostId} module={module} loading={loading} onRefresh={refresh}
      listPath={`${modulesPath}?host=${hostId}`} navigate={navigate}
      error={error} missing={unconnected ? notConnected : registry ? { title: "This module is no longer installed", description: "Go back to Modules to see what is." } : undefined} />;
  }

  const term = search.trim().toLowerCase();
  const sourceOf = (module: typeof modules[number]) => module.source ?? builtIn;
  const sources = [...new Set(modules.map(sourceOf))].sort();
  const shown = modules.filter(module => (!source || sourceOf(module) === source) && [module.name, module.id].some(text => text.toLowerCase().includes(term)));

  const notConnectedDescription = (
    <>Studio can show the server&apos;s modules and packages once an administrator sets <StudioCodeChip copyValue={backendManagementApiKeySetting}>{backendManagementApiKeySetting}</StudioCodeChip> on the Studio host.</>
  );
  const viewsOptions = hostViews.map(view => view.id === "server" && unconnected
    ? { ...view, emptyTitle: notConnected.title, empty: notConnectedDescription }
    : { ...view, emptyTitle: "No modules yet", empty: view.id === "server" ? "The server has no modules." : "Studio has no modules." });

  return <StudioCollectionPage title="Modules" description="What is installed on the server and in Studio. New packages come in through Package feeds."
    resource={{ singular: "module", plural: "modules" }} items={shown} getKey={module => module.id} loading={loading} error={error} onRefresh={refresh}
    views={{ value: hostId, variant: "underline", options: viewsOptions, onChange: next => { setSource(""); navigate(`${modulesPath}?${new URLSearchParams({ host: next, ...(search && { search }) })}`); } }}
    search={{ value: search, onChange: setSearch }}
    filters={sources.length > 1 ? [{ label: "Source", value: source, onChange: setSource, options: sources.map(value => ({ value, label: value })) }] : []}
    onOpen={module => navigate(`${modulesPath}/${hostId}/${encodeURIComponent(module.id)}`)}
    empty={{ icon: <Boxes size={20} />, ...(unconnected ? { title: notConnected.title, description: notConnectedDescription } : { description: hostId === "server" ? "The server has no modules." : "Studio has no modules." }) }}
    columns={[
      { id: "name", header: "Name", render: module => module.name },
      { id: "status", header: "Status", kind: "status", render: module => <ModuleStatusChip status={module.status} problems={problemsOf(module).length > 0} /> },
      { id: "version", header: "Version", render: module => module.version || "—" },
      { id: "source", header: "Source", priority: "low", render: sourceOf }
    ]} />;
}
