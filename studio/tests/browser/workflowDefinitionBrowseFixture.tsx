import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import type { StudioAiContributionApi, StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import { WorkflowManagementPage } from "../../../extensions/Workflows/studio/Elsa.Studio.Workflows/Client/src/pages";
import "../../src/essentials/Elsa.Studio.Hosting/Client/src/app/styles.css";
import "../../../extensions/Workflows/studio/Elsa.Studio.Workflows/Client/src/styles.css";
import { minimalWorkflowNames, minimalWorkflowDescriptions } from "./minimalStudioData";

const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
const continuationToken = "opaque-cursor/next+002";
const longIdentifiers = new URLSearchParams(window.location.search).get("long-identities") === "1";
const visualStudy = new URLSearchParams(window.location.search).get("visual-study") === "1";
const savedVersion = new URLSearchParams(window.location.search).get("saved-version") === "1";
const folder = {
  id: "folder-operations",
  parentId: null,
  name: "Operations",
  normalizedName: "operations",
  createdAt: "2026-10-20T00:00:00Z",
  lastModifiedAt: "2026-10-20T00:00:00Z"
};

function definition(id: string, name: string, deletedAt: string | null = null) {
  return {
    id,
    name,
    description: visualStudy ? minimalWorkflowDescriptions[minimalWorkflowNames.indexOf(name)] ?? "Browser workflow fixture" : "Browser workflow fixture",
    createdAt: "2026-10-20T00:00:00Z",
    lastModifiedAt: "2026-10-20T00:00:00Z",
    deletedAt,
    draftId: longIdentifiers ? `draft-${"immutable-identifier-".repeat(7)}` : `draft-${id}`,
    draftSourceVersionId: longIdentifiers ? `source-${"published-version-".repeat(6)}` : null,
    latestVersionId: longIdentifiers ? `latest-${"immutable-version-".repeat(6)}` : savedVersion ? `version-${id}` : null,
    latestVersion: savedVersion ? "1.0.0" : null,
    publishedVersionId: longIdentifiers ? `published-${"release-reference-".repeat(6)}` : null,
    publishedVersion: null,
    versionCount: savedVersion ? 1 : 0,
    folderId: folder.id,
    folderBreadcrumb: [{ id: folder.id, name: folder.name }]
  };
}

function recordDefinitionPageRequest(url: string) {
  const request = new URL(url, window.location.origin);
  const requests = (window as Window & { workflowDefinitionPageRequests?: Record<string, string>[] })
    .workflowDefinitionPageRequests ?? [];
  requests.push(Object.fromEntries(request.searchParams.entries()));
  (window as Window & { workflowDefinitionPageRequests?: Record<string, string>[] })
    .workflowDefinitionPageRequests = requests;
}

type DefinitionPage = { items: ReturnType<typeof definition>[]; nextContinuationToken: string | null };
type DeferredPageRequest = {
  searchTerm: string;
  resolve(): void;
  reject(error: Error): void;
};

const deferredSearchTerms = new Set<string>();
const deferredPageRequests: DeferredPageRequest[] = [];
function takeDeferredRequest(searchTerm: string) {
  const index = deferredPageRequests.findIndex(request => request.searchTerm === searchTerm);
  if (index < 0) throw new Error(`No deferred workflow-definition request for "${searchTerm}"`);
  return deferredPageRequests.splice(index, 1)[0];
}

const browseTestControl = {
  deferNext(searchTerm: string) {
    deferredSearchTerms.add(searchTerm);
  },
  resolvePending(searchTerm: string) {
    takeDeferredRequest(searchTerm).resolve();
  },
  rejectPending(searchTerm: string, message: string) {
    takeDeferredRequest(searchTerm).reject(new Error(message));
  }
};

(window as Window & { workflowBrowseTestControl?: typeof browseTestControl }).workflowBrowseTestControl = browseTestControl;

const ai = {
  promptActions: { list: () => [] },
  dispatchPrompt: () => undefined,
  providerAvailability: { get: () => true, subscribe: () => () => undefined }
} as unknown as StudioAiContributionApi;

const context = {
  baseUrl: `${window.location.origin}/`,
  http: {
    getJson: async (url: string) => {
      if (url === "/capabilities") return {
        capabilities: [
          {
            id: "elsa.api.workflow-design",
            contractVersion: "1",
            links: [
              { rel: "workflow-definitions-page", href: "browser/definition-pages" },
              { rel: "workflow-definitions", href: "browser/definitions" },
              { rel: "workflow-folders", href: "browser/folders" }
            ]
          },
          {
            id: "elsa.api.activity-design",
            contractVersion: "1",
            links: [{ rel: "activity-catalog", href: "browser/activity-catalog" }]
          }
        ]
      };
      if (url.startsWith("/browser/definition-pages")) {
        recordDefinitionPageRequest(url);
        const query = new URL(url, window.location.origin).searchParams;
        const searchTerm = query.get("searchTerm") ?? "";
        const response: DefinitionPage = query.get("state") === "deleted"
          ? { items: [definition("workflow-deleted", "Deleted workflow", "2026-10-19T00:00:00Z")], nextContinuationToken: null }
          : visualStudy && !searchTerm ? { items: minimalWorkflowNames.map((name, index) => definition(`wf-study-${index + 1}`, name)), nextContinuationToken: null } : searchTerm === "renewal"
          ? query.get("continuationToken") === continuationToken
            ? { items: [definition("workflow-page-two", "Second page renewal")], nextContinuationToken: null }
            : { items: [definition("workflow-page-one", "First page renewal")], nextContinuationToken: continuationToken }
          : searchTerm === "empty"
            ? { items: [], nextContinuationToken: null }
            : searchTerm
              ? { items: [definition(`workflow-search-${searchTerm}`, "Latest workflow result")], nextContinuationToken: null }
              : { items: [definition("workflow-page-one", "First page renewal")], nextContinuationToken: continuationToken };

        if (deferredSearchTerms.delete(searchTerm)) {
          return await new Promise<DefinitionPage>((resolve, reject) => {
            deferredPageRequests.push({ searchTerm, resolve: () => resolve(response), reject });
          });
        }
        return response;
      }
      if (url === "/browser/folders?pageSize=100") return { items: [folder], nextContinuationToken: null };
      if (url === "/browser/folders/folder-operations") return { folder, ancestors: [] };
      if (url === "/browser/activity-catalog") return { activities: [] };
      if (url.startsWith("/browser/definitions/")) {
        const id = decodeURIComponent(url.slice("/browser/definitions/".length));
        const selected = id === "workflow-page-two"
          ? definition(id, "Second page renewal")
          : definition(id, "First page renewal");
        return {
          definition: selected,
          draft: {
            id: `draft-${id}`,
            definitionId: id,
            state: { rootActivity: null },
            layout: [],
            validationErrors: []
          },
          versions: []
        };
      }
      throw new Error(`Unexpected workflow-definition browse fixture request: ${url}`);
    }
  }
} as unknown as StudioEndpointContext;

export function WorkflowDefinitionBrowseFixture() {
  const page = <QueryClientProvider client={queryClient}>
    <WorkflowManagementPage
      context={context}
      ai={ai}
      propertyEditors={[]}
      expressionEditors={[]}
      runInputEditors={[]}
      workflowDesignerPanels={[]}
    />
  </QueryClientProvider>;

  return new URLSearchParams(window.location.search).get("workbench-shell") === "1"
    ? <div className="content">{page}</div>
    : <div style={{ display: "flex", flexDirection: "column", height: "100vh" }}>{page}</div>;
}
