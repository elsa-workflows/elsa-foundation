import React from "react";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { createEndpointContext } from "@elsa-workflows/studio-sdk";
import { ActivityAvailabilityPage } from "../../../extensions/Workflows/studio/Elsa.Studio.Workflows/Client/src/activity-availability/ActivityAvailabilityPage";
import { activityDesignKeys } from "../../../extensions/Workflows/studio/Elsa.Studio.Workflows/Client/src/activity-definitions/activityDesignApi";
import { writeLine } from "../../../extensions/Workflows/studio/Elsa.Studio.Workflows/Client/src/__tests__/fixtures";
import type { ActivityAvailabilityDiagnosticEntry } from "../../../extensions/Workflows/studio/Elsa.Studio.Workflows/Client/src/workflow-model/workflowTypes";

const parameters = new URLSearchParams(location.search);
const items: ActivityAvailabilityDiagnosticEntry[] = Array.from({ length: parameters.has("short") ? 3 : 96 }, (_, index) => ({
  activityDefinitionId: `definition-${index + 1}`,
  activityTypeKey: `Fixture.Activity${index + 1}`,
  displayName: `Fixture activity ${String(index + 1).padStart(3, "0")}`,
  category: "Primitives",
  state: index === 0 ? "BlockedByHostBaseline" : "Available",
  layer: index === 0 ? "HostBaseline" : "Catalog",
  referenceKind: "ActivityType",
  reason: index === 0 ? "Blocked by host policy." : "Available in new workflows."
}));
// An installed activity the host does not run: the row shows its reason instead of a description, and a host set holds it.
const installedKey = "Elsa.Workbench.ActivityDataSelectionProof.WaitForApproval";
const longKey = "Elsa.Workbench.ActivityDataSelectionProof.SendApprovalReminderEmailActivity";
if (parameters.has("installed")) items.push({
  activityDefinitionId: "definition-installed",
  activityTypeKey: installedKey,
  displayName: "Wait For Approval",
  category: "Host",
  state: "BlockedByHostBaseline",
  layer: "HostBaseline",
  referenceKind: "ActivityType",
  reason: "This activity waits before it finishes, which this host does not run for installed activities yet."
}, {
  activityDefinitionId: "definition-installed-long",
  activityTypeKey: longKey,
  displayName: "Send Approval Reminder Email",
  category: "Host",
  state: "BlockedByHostBaseline",
  layer: "HostBaseline",
  referenceKind: "ActivityType",
  reason: "This activity takes child activities (a structure input), which this host does not run for installed activities yet."
});
const unresolvedKey = "Elsa.Workbench.ActivityDataSelectionProof.WaitForApprovalRemovedSince";
const extras = parameters.has("extras");
const client = new QueryClient({ defaultOptions: { queries: { retry: false, staleTime: Infinity } } });
client.setQueryData(activityDesignKeys.availabilitySettings, { scope: "host-default", mode: "AllExcept", rules: {
  activityTypes: parameters.has("installed") ? [unresolvedKey] : [], sets: extras ? ["Unknown set"] : []
} });
client.setQueryData(activityDesignKeys.availabilityDiagnostics, {
  items: [...items,
    ...(extras ? [{ state: "UnresolvedReference", layer: "ManagementSettings", referenceKind: "ActivitySet", referenceName: "Unknown set", reason: "Set not found." }] : []),
    ...(parameters.has("installed") ? [{ state: "UnresolvedReference", layer: "ManagementSettings", referenceKind: "ActivityType", referenceName: unresolvedKey,
      reason: "Referenced activity type key is not present in the activity catalog." }] : [])],
  sets: [...(extras ? [{ name: "Core", activityTypeKeys: ["Fixture.Activity2"] }] : []),
    ...(parameters.has("installed") ? [{ name: "kernel-installed-waits", activityTypeKeys: [installedKey] },
      { name: "kernel-installed-structure-input", activityTypeKeys: [longKey] }] : [])]
});
client.setQueryData([...activityDesignKeys.catalog, "All"], { activities: items.map((item, index) => ({ ...writeLine,
  activityVersionId: `${item.activityDefinitionId}-v1`, activityTypeKey: item.activityTypeKey, displayName: item.displayName,
  description: index === 1 ? "A long description of what this activity does. ".repeat(40) : "Fixture activity."
})) });
const context = createEndpointContext("https://backend.example/");

export function ActivityAvailabilityFixture() {
  return <QueryClientProvider client={client}><ActivityAvailabilityPage context={context} /></QueryClientProvider>;
}
