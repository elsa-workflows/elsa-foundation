import type { ElsaStudioModuleApi, StudioBackendRequirement } from "@elsa-workflows/studio-sdk";
import { FileInput } from "lucide-react";
import { Elsa3ReusableImportPage } from "./Elsa3ReusableImportPage";

const id = "elsa3-import";
const title = "Import from Elsa 3";
const path = "/workflows/activity-definitions/import-elsa3";
const requiresBackend: readonly StudioBackendRequirement[] = [
  { id: "elsa.api.elsa3-import", contractVersion: "1", relations: ["import-collections", "apply-drafts"] }
];

export function register(api: ElsaStudioModuleApi) {
  if (!api.backendSession) return;

  api.featureAreas.add({
    id, title, description: "Import Elsa 3 workflow exports.",
    ownedPaths: [path], required: false, defaultEnabled: true, order: 35,
    nav: { title, path, icon: FileInput, placement: "library", order: 35, requiresBackend },
    routes: [{ id, path, label: title, requiresBackend, component: ({ navigate }) => <Elsa3ReusableImportPage context={api.backend} navigate={navigate} /> }]
  });
  api.activityDefinitionCollectionActions?.add({ id, routeId: id, order: 35 });
}