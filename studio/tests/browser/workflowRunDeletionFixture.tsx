import { useMemo, useState } from "react";
import { createRoot } from "react-dom/client";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import type { StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import { DialogHost } from "../../src/essentials/Elsa.Studio.Hosting/Client/src/app/feedback/DialogHost";
import { dialogs } from "../../src/essentials/Elsa.Studio.Hosting/Client/src/app/dialogs";
import { setDialogs } from "../../../extensions/Workflows/studio/Elsa.Studio.Workflows/Client/src/shared/dialogs";
import { WorkflowRuns } from "../../../extensions/Workflows/studio/Elsa.Studio.Workflows/Client/src/runs/WorkflowRuns";
import "../../src/essentials/Elsa.Studio.Hosting/Client/src/app/styles.css";
import "../../../extensions/Workflows/studio/Elsa.Studio.Workflows/Client/src/styles.css";
import { isAppearanceMode, setAppearanceMode } from "../../src/essentials/Elsa.Studio.Hosting/Client/src/app/appearance";

setDialogs(dialogs);

const deletionRequests: string[] = [];
(window as Window & { workflowRunDeletionRequests?: string[] }).workflowRunDeletionRequests = deletionRequests;

function Fixture() {
  const parameters = new URLSearchParams(window.location.search);
  const theme = parameters.get("theme");
  if (isAppearanceMode(theme)) setAppearanceMode(theme);
  const [opened, setOpened] = useState("");
  const context = useMemo(() => {
    const statuses = new URLSearchParams(window.location.search).get("statuses") === "all"
      ? ["Pending", "Running", "Suspended", "Completed", "Faulted", "Cancelled", "Unknown"]
      : undefined;
    let runs = statuses?.map(status => `status-${status.toLowerCase()}`) ?? ["quote-completed", "quote-active", "quote-retry"];
    const statusByRunId = new Map((statuses ?? []).map(status => [`status-${status.toLowerCase()}`, status] as const));
    let failedOnce = false;
    const delayDeletion = new URLSearchParams(window.location.search).get("delete") === "delayed";
    return {
      baseUrl: "run-deletion-fixture",
      http: {
        getJson: async (path: string) => {
          if (path === "/capabilities") return { capabilities: [{ id: "elsa.api.runtime", contractVersion: "1", links: [
            { rel: "workflow-instances-page", href: "runtime/workflows/instances/page" },
            { rel: "workflow-instance-delete", href: "runtime/workflows/instances/{workflowExecutionId}", templated: true }
          ] }] };
          if (path.startsWith("/runtime/workflows/instances/page")) return {
            items: runs.map((id, index) => ({
              workflowExecutionId: id, artifactId: "customer-quote", definitionId: "quote-definition", definitionVersionId: "quote-v3",
              status: statusByRunId.get(id) ?? (id === "quote-active" ? "Running" : "Completed"), subStatus: null, runKind: "PublishedRun",
              createdAt: "2026-10-18T10:00:00Z", startedAt: "2026-10-18T10:00:00Z",
              completedAt: id === "quote-active" || statusByRunId.get(id) === "Running" ? null : "2026-10-18T10:00:02Z", elapsedMilliseconds: 2000,
              activityCount: 4, incidentCount: !statuses && index === 2 ? 1 : 0, activeIncidentCount: 0, blockingIncidentCount: 0
            })), nextCursor: null
          };
          throw new Error(`Unexpected fixture read ${path}`);
        },
        deleteJson: async (path: string) => {
          const id = decodeURIComponent(path.split("/").at(-1)!);
          deletionRequests.push(id);
          if (delayDeletion) await new Promise(resolve => window.setTimeout(resolve, 1_500));
          if (id === "quote-retry" && !failedOnce) { failedOnce = true; throw new Error("The run is still stopping. Wait for it to stop, then retry deletion."); }
          runs = runs.filter(run => run !== id);
          return { workflowExecutionId: id, status: "Deleted" };
        }
      }
    } as unknown as StudioEndpointContext;
  }, []);
  return <><main style={{ padding: "1rem" }}>
    <h1>Elsa Studio</h1><WorkflowRuns context={context} navigate={path => {
      if (/\/instances\/[^?]+$/.test(path)) setOpened(path);
      else window.history.replaceState({}, "", path);
    }} />
    {opened ? <output>Opened {opened}</output> : null}
  </main><DialogHost /></>;
}
createRoot(document.getElementById("root")!).render(<QueryClientProvider client={new QueryClient()}><Fixture /></QueryClientProvider>);
