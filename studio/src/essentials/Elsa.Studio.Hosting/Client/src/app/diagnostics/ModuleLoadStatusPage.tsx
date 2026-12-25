import React from "react";
import { StudioPage, StudioPageHeader } from "@elsa-workflows/studio-ui";
import type { ElsaStudioModuleApi } from "../../sdk";
import { FactTable } from "../FactTable";
import { ModuleStatusChip } from "../ModuleStatusChip";

const inOrder = ["available", "loaded"];

/** What happened to each module when this browser opened Studio. The modules that need attention come first. */
export function ModuleLoadStatusPage({ api }: { api: ElsaStudioModuleApi }) {
  const reports = api.diagnostics.list();
  const rows = [...reports.filter(item => !inOrder.includes(item.status)), ...reports.filter(item => inOrder.includes(item.status))];

  return <StudioPage aria-label="Module load status">
    <StudioPageHeader headingLevel={2} title="Module load status" description="What happened to each module when you opened Studio. Reload Studio to load them again." />
    <FactTable label="Module load status" headers={["Module", "Status", "Message"]} rows={rows.map(item => [item.moduleId, <ModuleStatusChip status={item.status} />, item.reason])} />
  </StudioPage>;
}
