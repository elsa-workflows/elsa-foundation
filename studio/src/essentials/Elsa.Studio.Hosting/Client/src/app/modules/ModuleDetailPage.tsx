import React from "react";
import type { StudioHostId } from "../../sdk";
import { StudioDetailPage, StudioFactList, StudioPageSection, StudioShellBreadcrumbs, TechnicalDetails } from "@elsa-workflows/studio-ui";
import { NavigationLink } from "../navigation/NavigationLink";
import { FactTable } from "../FactTable";
import { hostLabels, type InstalledModule } from "./moduleManagementApi";
import { ModuleStatusChip } from "../ModuleStatusChip";

export function ModuleDetailPage({ hostId, module, loading, error, onRefresh, listPath, navigate }: {
  hostId: StudioHostId;
  module?: InstalledModule;
  loading: boolean;
  error: string | null;
  onRefresh(): Promise<void>;
  listPath: string;
  navigate(path: string): void;
}) {
  const name = module?.name ?? "Module";
  return <StudioDetailPage title={name} subject="module" status={module ? <ModuleStatusChip status={module.status} /> : undefined}
    loading={loading} error={error} onRefresh={onRefresh}
    breadcrumbs={<StudioShellBreadcrumbs items={[{ href: listPath, label: "Modules" }]} current={name}
      renderLink={item => <NavigationLink path={item.href} onNavigate={navigate}>{item.label}</NavigationLink>} />}>
    {module ? <ModuleSections hostId={hostId} module={module} /> : null}
  </StudioDetailPage>;
}

function ModuleSections({ hostId, module }: { hostId: StudioHostId; module: InstalledModule }) {
  // Studio also reports that it accepted a module, which the status already says.
  const problems = module.diagnostics.filter(item => item.status !== "available");
  return <>
    {problems.length ? <StudioPageSection title="Problems">
      <FactTable label="Problems" headers={["Problem", "Severity", "Reported by"]}
        rows={problems.map(item => [item.reason, <ModuleStatusChip status={item.status} />, item.source])} />
    </StudioPageSection> : null}
    <StudioPageSection title="Details">
      <StudioFactList>
        <Fact label="ID" value={module.id} />
        <Fact label="Version" value={module.version} />
        <Fact label="Installed on" value={hostLabels[hostId]} />
        <Fact label="Source" value={module.source ?? "Built in"} />
        <Fact label="Folder" value={module.folder} />
        {module.compatibility === "incompatible" ? <Fact label="Compatibility" value={`Made for another version of ${hostLabels[hostId]}`} /> : null}
      </StudioFactList>
    </StudioPageSection>
    {module.contributions.length ? <StudioPageSection title="Contents" description={`What this module adds to ${hostLabels[hostId]}.`}>
      <FactTable label="Contents" headers={["Name", "Kind", "Status"]}
        rows={module.contributions.map(item => [item.label, item.type, <ModuleStatusChip status={item.status} />])} />
    </StudioPageSection> : null}
    {module.dependencies.length ? <StudioPageSection title="Dependencies">
      <FactTable label="Dependencies" headers={["Package", "Versions", "Framework"]}
        rows={module.dependencies.map(item => [item.id, item.versionRange, item.group])} />
    </StudioPageSection> : null}
    {module.manifest ? <TechnicalDetails label="Manifest">
      <pre className="module-manifest" tabIndex={0} role="region" aria-label="Manifest">{typeof module.manifest === "string" ? module.manifest : JSON.stringify(module.manifest, null, 2)}</pre>
    </TechnicalDetails> : null}
  </>;
}

function Fact({ label, value }: { label: string; value?: string }) {
  return value ? <div><dt>{label}</dt><dd>{value}</dd></div> : null;
}
