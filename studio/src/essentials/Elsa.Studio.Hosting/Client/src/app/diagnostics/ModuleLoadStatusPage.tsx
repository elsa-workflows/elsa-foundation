import React from "react";
import { StudioDetailPage, StudioShellBreadcrumbs } from "@elsa-workflows/studio-ui";
import type { ElsaStudioModuleApi } from "@elsa-workflows/studio-sdk";
import { FactTable } from "../FactTable";
import { ModuleStatusChip } from "../ModuleStatusChip";
import { NavigationLink } from "../navigation/NavigationLink";

const loaded = ["available", "loaded"];
const inOrder = [...loaded, "disabled"];

/** What happened to each module when this browser opened Studio. The modules that need attention come first. */
export function ModuleLoadStatusPage({ api, navigate }: { api: ElsaStudioModuleApi; navigate(path: string): void }) {
  const all = api.diagnostics.list();
  // Studio first reports that a module is available, and then what came of loading it.
  const reports = all.filter(item => item.status !== "available" || !all.some(other => other.moduleId === item.moduleId && other.status !== "available"));
  const rows = [...reports.filter(item => !inOrder.includes(item.status)), ...reports.filter(item => inOrder.includes(item.status))];

  return <StudioDetailPage title="Module load status" subject="module load status" description="What happened to each module when you opened Studio. Reload Studio to load them again."
    breadcrumbs={<StudioShellBreadcrumbs items={[{ href: "/diagnostics", label: "Diagnostics" }]} current="Module load status"
      renderLink={item => <NavigationLink path={item.href} onNavigate={navigate}>{item.label}</NavigationLink>} />}>
    <FactTable label="Module load status" headers={["Module", "Status", "Message"]} rows={rows.map(item => [breakable(item.moduleId), <ModuleStatusChip status={item.status} />, loaded.includes(item.status) ? null : item.reason])} />
  </StudioDetailPage>;
}

/** Lets a long ID wrap after a dot instead of inside a word. */
const breakable = (id: string) => id.split(".").map((part, index) => <React.Fragment key={index}>{index ? <>.<wbr /></> : null}{part}</React.Fragment>);
