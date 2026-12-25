import React, { useState } from "react";
import { Boxes } from "lucide-react";
import { defaultStudioHostId, useStudioRouteLocation, type ElsaStudioModuleApi, type StudioHostId } from "../../sdk";
import { StudioAlert, StudioCollectionPage } from "@elsa-workflows/studio-ui";
import { settingsPathFor } from "../settings/settingsPaths";
import { ModuleDetailPage } from "./ModuleDetailPage";
import { hostViews, notConnected } from "./moduleManagementApi";
import { ModuleStatusChip } from "../ModuleStatusChip";
import { useHostRegistry } from "./useHostRegistry";
import "./modules.css";

const modulesPath = settingsPathFor({ id: "modules" });
const builtIn = "Built in";

/** The modules of the server or of Studio itself, and at an address below the list one of them. */
export function ModulesPage({ api, navigate }: { api: ElsaStudioModuleApi; navigate(path: string): void }) {
  const { pathname, searchParams } = useStudioRouteLocation();
  const [hostSegment, moduleSegment] = pathname.startsWith(`${modulesPath}/`) ? pathname.slice(modulesPath.length + 1).split("/") : [];
  const hostId = ((hostSegment ?? searchParams.get("host")) || defaultStudioHostId) as StudioHostId;
  const { registry, notConnected: unconnected, error, loading, refresh } = useHostRegistry(api, hostId);
  const [search, setSearch] = useState("");
  const [source, setSource] = useState("");

  const modules = registry?.modules ?? [];
  if (moduleSegment) {
    const module = modules.find(item => encodeURIComponent(item.id) === moduleSegment);
    return <ModuleDetailPage key={`${hostId}/${moduleSegment}`} hostId={hostId} module={module} loading={loading} onRefresh={refresh}
      listPath={`${modulesPath}?host=${hostId}`} navigate={navigate}
      error={error ?? (unconnected ? `${notConnected.title}.` : registry && !module ? "It is no longer installed." : null)} />;
  }

  const term = search.trim().toLowerCase();
  const sourceOf = (module: typeof modules[number]) => module.source ?? builtIn;
  const sources = [...new Set(modules.map(sourceOf))].sort();
  const shown = modules.filter(module => (!source || sourceOf(module) === source) && [module.name, module.id].some(text => text.toLowerCase().includes(term)));
  const problems = registry?.diagnostics ?? [];

  return <StudioCollectionPage title="Modules" description="What is installed on the server and in Studio. New packages come in through Package feeds."
    resource={{ singular: "module", plural: "modules" }} items={shown} getKey={module => module.id} loading={loading} error={error} onRefresh={refresh}
    views={{ value: hostId, options: hostViews, onChange: next => { setSource(""); navigate(`${modulesPath}?host=${next}`); } }}
    search={{ value: search, onChange: setSearch }}
    filters={sources.length > 1 ? [{ label: "Source", value: source, onChange: setSource, options: sources.map(value => ({ value, label: value })) }] : []}
    onOpen={module => navigate(`${modulesPath}/${hostId}/${encodeURIComponent(module.id)}`)}
    notice={problems.length ? <StudioAlert tone="warning">{problems.map((item, index) => <div key={index}>{item.reason}</div>)}</StudioAlert> : undefined}
    empty={{ icon: <Boxes size={20} />, ...(unconnected ? notConnected : { description: hostId === "server" ? "The server has no modules." : "Studio has no modules." }) }}
    columns={[
      { id: "name", header: "Name", render: module => module.name },
      { id: "status", header: "Status", kind: "status", render: module => <ModuleStatusChip status={module.status} /> },
      { id: "version", header: "Version", render: module => module.version || "—" },
      { id: "source", header: "Source", priority: "low", render: sourceOf }
    ]} />;
}
