import React, { useState } from "react";
import { createRoot } from "react-dom/client";
import { ShellFrame } from "../../src/essentials/Elsa.Studio.Hosting/Client/src/app/shell/ShellFrame";
import { getStudioNavigation } from "../../src/essentials/Elsa.Studio.Hosting/Client/src/app/navigation/studioNavigation";
import { SettingsRoute } from "../../src/essentials/Elsa.Studio.Hosting/Client/src/app/settings/SettingsRoute";
import { AppearancePage } from "../../src/essentials/Elsa.Studio.Hosting/Client/src/app/settings/AppearancePage";
import { ActivityDuplicateEditorFixture } from "./activityDuplicateEditorFixture";
import { ActivityAvailabilityFixture } from "./activityAvailabilityFixture";
import { WorkflowDefinitionBrowseFixture } from "./workflowDefinitionBrowseFixture";
import { WorkflowPublishChoiceFixture } from "./workflowPublishChoiceFixture";
import { DialogHost } from "../../src/essentials/Elsa.Studio.Hosting/Client/src/app/feedback/DialogHost";
import { dialogs } from "../../src/essentials/Elsa.Studio.Hosting/Client/src/app/dialogs";
import "./studioShellFixture.css";
import { startAppearance } from "../../src/essentials/Elsa.Studio.Hosting/Client/src/app/appearance";

startAppearance();

// The retained run owns a normal run URL, so product selection writes use the same route guard as Studio.
if (new URLSearchParams(window.location.search).get("host") === "instance") {
  const runUrl = new URL(window.location.href);
  runUrl.pathname = "/workflows/instances/editor-execution";
  window.history.replaceState(window.history.state, "", runUrl);
}

const navigation = getStudioNavigation([
  { id: "home", label: "Home", path: "/dashboard", placement: "home", order: 10 },
  { id: "workflows", label: "Workflows", path: "/workflows/definitions", placement: "build", order: 20 },
  { id: "workflows-runs", label: "Runs", path: "/workflows/instances", placement: "operate", order: 30 },
  { id: "executables", label: "Executables", path: "/workflows/executables", placement: "build" }
]);

const panels = new URLSearchParams(location.search).has("bottom-panel")
  ? [{ id: "fixture-logs", title: "Structured Logs", component: () => <p>Structured log stream connected.</p> }]
  : [];

function Fixture() {
  const [view, setView] = useState(new URLSearchParams(location.search).get("screen") ?? "editor");
  const path = view === "appearance" ? "/settings/appearance" : view === "availability" ? "/workflows/activity-availability"
    : new URLSearchParams(location.search).get("host") === "instance" ? "/workflows/instances/editor-execution" : "/workflows/definitions";
  return <ShellFrame navigation={navigation} panels={panels} path={path} title={view === "appearance" ? "Appearance" : "Workflows"}
    onNavigate={next => setView(next.startsWith("/settings") ? "appearance" : "list")}>
    {view === "availability" ? <SettingsRoute path={path} navigation={[{ id: "activity-availability", label: "Activity availability", path, placement: "authoring" }]} renderSection={() => <ActivityAvailabilityFixture />} /> : view === "appearance" ? <AppearancePage /> : view === "list" ? <WorkflowDefinitionBrowseFixture /> : view === "publication" ? <WorkflowPublishChoiceFixture /> : view === "dialogs" ? <>
      <button onClick={() => void dialogs.confirm({ title: "Delete workflow", message: "Delete this workflow?", tone: "danger" })}>Delete workflow</button>
      <button onClick={() => void dialogs.confirm({ title: "Publish workflow", message: "Publish this workflow?" })}>Publish workflow</button>
      <button onClick={() => void dialogs.confirm({
        title: "Remove external link",
        message: `Remove the external sign-in link for external-${"a".repeat(64)}?\nIssuer: https://identity.example/${"tenant".repeat(24)}\nSubject: ${"subject".repeat(24)}`,
        confirmLabel: "Remove link",
        tone: "danger"
      })}>Remove external link</button>
      <DialogHost />
    </> : <ActivityDuplicateEditorFixture />}
  </ShellFrame>;
}

createRoot(document.getElementById("root")!).render(<Fixture />);
