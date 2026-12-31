import React from "react";
import type { StudioHostId } from "@elsa-workflows/studio-sdk";
import { StudioDetailPage, StudioFactList, StudioPageSection, StudioResultState, StudioShellBreadcrumbs, TechnicalDetails } from "@elsa-workflows/studio-ui";
import { NavigationLink } from "../navigation/NavigationLink";
import { FactTable } from "../FactTable";
import { hostLabels, hostNames, problemsOf, type InstalledModule } from "./moduleManagementApi";
import { ModuleStatusChip } from "../ModuleStatusChip";

export function ModuleDetailPage({ hostId, module, missing, loading, error, onRefresh, listPath, navigate }: {
  hostId: StudioHostId;
  module?: InstalledModule;
  /** Why there is no module, once that is known. */
  missing?: { title: string; description: string };
  loading: boolean;
  error: string | null;
  onRefresh(): Promise<void>;
  listPath: string;
  navigate(path: string): void;
}) {
  const name = module?.name ?? "Module";
  return <StudioDetailPage title={name} subject="module" status={module ? <ModuleStatusChip status={module.status} problems={problemsOf(module).length > 0} /> : undefined}
    loading={loading} error={error} onRefresh={onRefresh}
    breadcrumbs={<StudioShellBreadcrumbs items={[{ href: listPath, label: "Modules" }]} current={name}
      renderLink={item => <NavigationLink path={item.href} onNavigate={navigate}>{item.label}</NavigationLink>} />}>
    {module ? <ModuleSections hostId={hostId} module={module} /> : missing ? <StudioResultState headingLevel={3} {...missing} /> : null}
  </StudioDetailPage>;
}

function ModuleSections({ hostId, module }: { hostId: StudioHostId; module: InstalledModule }) {
  const problems = problemsOf(module);
  const disabled = module.diagnostics.find(item => item.status === "disabled");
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
        <Fact label="Why it is disabled" value={disabled?.reason} />
        <Fact label="Folder" value={module.folder} />
        {module.compatibility === "incompatible" ? <Fact label="Compatibility" value={`Made for another version of ${hostNames[hostId]}`} /> : null}
      </StudioFactList>
    </StudioPageSection>
    {module.contributions.length ? <StudioPageSection title="Contents" description={`What this module adds to ${hostNames[hostId]}.`}>
      <FactTable label="Contents" headers={["Name", "Status"]}
        rows={module.contributions.map(item => [item.label, <ModuleStatusChip status={item.status} />])} />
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
