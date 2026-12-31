import React, { useEffect, useState } from "react";
import { Activity, PackageCheck, ScrollText, Terminal, Wrench } from "lucide-react";
import { StudioActionCard, StudioActionCardGrid, StudioAlert, StudioPage, StudioPageHeader, StudioPageSection, type StudioActionCardProps } from "@elsa-workflows/studio-ui";
import { isStudioWorkspaceTabClick, openStudioWorkspaceTab, qualifyStudioBackendPath, type ElsaStudioModuleApi, type StudioDiagnosticsWidgetContribution, type StudioDiagnosticsWidgetState, type StudioNavigationContribution } from "@elsa-workflows/studio-sdk";
import { getHealthErrorMessage } from "../hooks/useHostHealth";
import { diagnosticsModuleLoadStatusView } from "../navigation/NavigationViews";
import { getDiagnosticDestinations } from "../navigation/studioNavigation";
import "./DiagnosticsPage.css";

const moduleLoadStatus = {
  id: diagnosticsModuleLoadStatusView.id,
  path: diagnosticsModuleLoadStatusView.path,
  label: diagnosticsModuleLoadStatusView.label,
  description: diagnosticsModuleLoadStatusView.description
};

function toolCardPresentation(tool: { id: string; path: string }): { icon: React.ReactNode; tone: StudioActionCardProps["tone"] } {
  if (tool.id === "console" || tool.path.includes("console")) return { icon: <Terminal size={18} />, tone: "accent" };
  if (tool.id === "structured-logs" || tool.path.includes("structured-logs")) return { icon: <ScrollText size={18} />, tone: "accent" };
  if (tool.id === "open-telemetry" || tool.path.includes("open-telemetry")) return { icon: <Activity size={18} />, tone: "success" };
  if (tool.id === "module-load-status" || tool.path === "/diagnostics/modules") return { icon: <PackageCheck size={18} />, tone: "neutral" };
  return { icon: <Wrench size={18} />, tone: "neutral" };
}

/** Leads to the diagnostic tools that the user may open, and shows the widgets that modules add. */
export function DiagnosticsPage({ api, navigation, navigate }: { api: ElsaStudioModuleApi; navigation: StudioNavigationContribution[]; navigate(path: string): void }) {
  const tools: Pick<StudioNavigationContribution, "id" | "path" | "label" | "description">[] = [...getDiagnosticDestinations(navigation), moduleLoadStatus];
  const widgets = api.diagnosticsWidgets.list().sort((a, b) => (a.order ?? 500) - (b.order ?? 500) || a.title.localeCompare(b.title));

  return <StudioPage aria-label="Diagnostics">
    <StudioPageHeader headingLevel={2} title="Diagnostics" description="Find out what the server and Studio are doing, and why something went wrong." />
    <StudioActionCardGrid className="diagnostics-tools" columns={2}>
      {tools.map(tool => {
        const { icon, tone } = toolCardPresentation(tool);
        const href = qualifyStudioBackendPath(tool.path);
        return (
          <StudioActionCard
            key={tool.id}
            title={tool.label}
            description={tool.description}
            icon={icon}
            tone={tone}
            href={href}
            onClick={event => {
              if (isStudioWorkspaceTabClick(event) && openStudioWorkspaceTab(tool.path)) {
                event.preventDefault();
                return;
              }
              if (event.button !== 0 || event.metaKey || event.ctrlKey || event.shiftKey || event.altKey) return;
              event.preventDefault();
              navigate(tool.path);
            }}
          />
        );
      })}
    </StudioActionCardGrid>
    {widgets.map(widget => <StudioPageSection key={widget.id} title={widget.title}>
      <WidgetBoundary><DiagnosticsWidget widget={widget} /></WidgetBoundary>
    </StudioPageSection>)}
  </StudioPage>;
}

function DiagnosticsWidget({ widget }: { widget: StudioDiagnosticsWidgetContribution }) {
  const [state, setState] = useState<StudioDiagnosticsWidgetState>({ status: widget.load || widget.subscribe ? "loading" : "idle" });

  useEffect(() => {
    let disposed = false;
    let unsubscribe: void | (() => void);
    const update = (next: StudioDiagnosticsWidgetState) => { if (!disposed) setState(next); };
    const fail = (error: unknown) => update({ status: "error", error: getHealthErrorMessage(error) });

    widget.load?.().then(snapshot => update({ status: "ready", snapshot }), fail);
    if (widget.subscribe) {
      try {
        update({ status: "streaming" });
        unsubscribe = widget.subscribe(snapshot => update({ status: "streaming", snapshot }));
      } catch (error) { fail(error); }
    }
    return () => { disposed = true; unsubscribe?.(); };
  }, [widget]);

  const Widget = widget.component;
  return <Widget state={state} />;
}

/** Keeps the page usable when the component of a module fails. */
class WidgetBoundary extends React.Component<{ children: React.ReactNode }, { failed: boolean }> {
  state = { failed: false };

  static getDerivedStateFromError() { return { failed: true }; }

  render() {
    return this.state.failed ? <StudioAlert tone="danger">This part of the page stopped working. Reload Studio to try again.</StudioAlert> : this.props.children;
  }
}
