import React, { useEffect, useState } from "react";
import { StudioAlert, StudioPage, StudioPageHeader, StudioPageSection } from "@elsa-workflows/studio-ui";
import type { ElsaStudioModuleApi, StudioDiagnosticsWidgetContribution, StudioDiagnosticsWidgetState, StudioNavigationContribution } from "../../sdk";
import { getHealthErrorMessage } from "../hooks/useHostHealth";
import { NavigationIcon } from "../navigation/NavigationIcon";
import { NavigationLink } from "../navigation/NavigationLink";
import { getDiagnosticDestinations } from "../navigation/studioNavigation";
import "./DiagnosticsPage.css";

/** Leads to the diagnostic tools that the user may open, and shows the widgets that modules add. */
export function DiagnosticsPage({ api, navigation, navigate }: { api: ElsaStudioModuleApi; navigation: StudioNavigationContribution[]; navigate(path: string): void }) {
  const tools = getDiagnosticDestinations(navigation);
  const widgets = api.diagnosticsWidgets.list().sort((a, b) => (a.order ?? 500) - (b.order ?? 500) || a.title.localeCompare(b.title));

  return <StudioPage aria-label="Diagnostics">
    <StudioPageHeader headingLevel={2} title="Diagnostics" description="Find out what the server and Studio are doing, and why something went wrong." />
    {tools.length ? <ul className="diagnostics-tools">
      {tools.map(tool => <li key={tool.id}>
        <NavigationLink path={tool.path} onNavigate={navigate}>
          {tool.icon ? <NavigationIcon item={tool} size={20} /> : null}
          <span>
            <strong>{tool.label}</strong>
            {tool.description ? <span>{tool.description}</span> : null}
          </span>
        </NavigationLink>
      </li>)}
    </ul> : <p role="status">There are no diagnostic tools that you can open.</p>}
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
