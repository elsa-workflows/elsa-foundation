import React, { useMemo, useRef, useState } from "react";
import { createRoot } from "react-dom/client";
import type { ElsaStudioModuleApi, StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import { SecretEditorPage } from "../../../extensions/Secrets/studio/Elsa.Studio.Secrets/Client/src/SecretEditorPage";
import { SecretsPage } from "../../../extensions/Secrets/studio/Elsa.Studio.Secrets/Client/src/SecretsPage";
import type { CreateSecretRequest, SecretDescriptorsResponse, SecretMetadata } from "../../../extensions/Secrets/studio/Elsa.Studio.Secrets/Client/src/secretTypes";
import { ThemeProvider } from "../../src/essentials/Elsa.Studio.Hosting/Client/src/app/components/ThemeProvider";
import { writeAppearancePreferences } from "../../src/essentials/Elsa.Studio.Hosting/Client/src/app/themes/appearance";
import "../../src/essentials/Elsa.Studio.Hosting/Client/src/app/styles.css";
import "../../../extensions/Secrets/studio/Elsa.Studio.Secrets/Client/src/styles.css";

const fixtureQuery = new URLSearchParams(window.location.search);
const scenario = fixtureQuery.get("scenario") ?? "default";
const overlayList = fixtureQuery.get("overlay") === "list";
const requestedTheme = fixtureQuery.get("theme");
const requestedMode = fixtureQuery.get("appearance") ?? fixtureQuery.get("mode");
if (requestedTheme || requestedMode) {
  const mode = requestedMode === "dark" ? "dark" : "light";
  const themeId = requestedTheme === "porcelain" ? "builtin:porcelain" : requestedTheme === "graphite" ? "builtin:graphite" : "classic";
  writeAppearancePreferences({
    themeId,
    mode,
    ...(themeId.startsWith("builtin:") ? { workspaceStyle: "minimal" as const } : {})
  });
}

async function rejectAfterFixtureRelease(message: string): Promise<never> {
  await new Promise<void>(resolve => {
    window.addEventListener("fixture-release-mutation", () => resolve(), { once: true });
  });
  throw new Error(message);
}

const tallDescription = scenario === "tall-error"
  ? Array.from({ length: 16 }, () => "This explanatory text is intentionally long so the create dialog has enough content to test its own scrolling area.").join(" ")
  : undefined;

const suggestedScopes = [
  { name: "Integration:CRM", displayName: "CRM integration", description: "Credentials used by the CRM integration.", source: "CRM Connector" },
  { name: "Integration.Legacy-CRM", displayName: "Legacy CRM integration", description: "Existing CRM credential scope.", source: "Legacy CRM Provider" },
  { name: "Integration:Billing", displayName: "Billing integration", description: "Credentials used by the billing integration.", source: "Commerce Connector" },
  { name: "Integration:Invoicing", displayName: "Invoicing integration", description: "Credentials used by the invoicing integration.", source: "Commerce Connector" },
  { name: "Integration:Shipping", displayName: "Shipping integration", description: "Credentials used by shipping services.", source: "Logistics Connector" },
  { name: "Integration:Returns", displayName: "Returns integration", description: "Credentials used by returns services.", source: "Logistics Connector" },
  { name: "Team:Billing", displayName: "Billing team", description: "Billing integration credentials.", source: "Billing Module" },
  { name: "Team:Support", displayName: "Support team", description: "Support integration credentials.", source: "Support Module" }
];

const descriptors: SecretDescriptorsResponse = {
  types: [{ name: "text", displayName: "Text", description: tallDescription, editorHint: "text", supportedStoreNames: scenario === "configuration" ? ["configuration", "encrypted"] : ["encrypted"] }],
  stores: [
    ...(scenario === "configuration" ? [{ name: "configuration", displayName: "Configuration", isReadOnly: false }] : []),
    { name: "encrypted", displayName: "Encrypted", description: tallDescription, isReadOnly: false }
  ],
  scopes: suggestedScopes
};

const initialEditorSecret: SecretMetadata = {
  id: "fixture-integration-secret",
  name: "billing.integration-key",
  displayName: "Billing integration credentials",
  description: "Credentials used by the browser fixture integration.",
  typeName: "text",
  storeName: "encrypted",
  scope: "Integration:CRM",
  tags: ["browser-fixture", "metadata-only"],
  status: "active",
  currentVersion: 2,
  createdAt: "2026-10-01T12:00:00Z",
  updatedAt: "2026-10-17T12:00:00Z",
  expiresAt: null
};

const laterInventorySecret: SecretMetadata = {
  id: "fixture-later-inventory-secret",
  name: "knownlaterintegrationbillingcredentialsforregionalpartnernetwork",
  displayName: "Known later credentials",
  description: "Metadata for the known record beyond the initial result window.",
  typeName: "text",
  storeName: "encrypted",
  scope: "Integration:Later",
  tags: ["browser-fixture", "metadata-only"],
  status: "active",
  currentVersion: 1,
  createdAt: "2026-10-01T12:00:00Z",
  updatedAt: "2026-10-17T12:00:00Z",
  expiresAt: null
};

function inventoryResults(url: string): SecretMetadata[] {
  const query = new URLSearchParams(url.split("?")[1] ?? "");
  const search = query.get("search") ?? "";
  if (!search && query.get("page") === "1") return [laterInventorySecret];
  if (!search) {
    return Array.from({ length: 100 }, (_, index) => ({
      id: `fixture-inventory-${index + 1}`,
      name: `inventory.secret.${index + 1}`,
      displayName: `Inventory secret ${index + 1}`,
      description: "Metadata for the bounded first result window.",
      typeName: "text",
      storeName: "encrypted",
      scope: `Scope:${index + 1}`,
      tags: ["browser-fixture", "metadata-only"],
      status: "active",
      currentVersion: 1,
      createdAt: "2026-10-01T12:00:00Z",
      updatedAt: "2026-10-17T12:00:00Z",
      expiresAt: null
    }));
  }

  return search === laterInventorySecret.name || search === laterInventorySecret.displayName
    ? [laterInventorySecret]
    : [];
}

// Isolated router: production pages run here, while the address retains the fixture entrypoint.
// The composed acceptance suite owns canonical route and workspace-tab qualification.
function Fixture() {
  const [route, setRoute] = useState("/security/secrets");
  const navigate = (path: string) => {
    const destination = new URL(path, window.location.origin);
    destination.pathname = "/secret-scopes.html";
    destination.searchParams.set("scenario", scenario);
    window.history.pushState(null, "", destination);
    setRoute(path.split("?")[0]);
  };
  const [unexpectedReadCount, setUnexpectedReadCount] = useState(0);
  const [listRequestCount, setListRequestCount] = useState(0);
  const [mutationRequestCount, setMutationRequestCount] = useState(0);
  const [createdMetadata, setCreatedMetadata] = useState<Pick<SecretMetadata, "name" | "displayName" | "typeName" | "storeName" | "scope" | "tags" | "status"> | null>(null);
  const [updatedMetadata, setUpdatedMetadata] = useState<Pick<SecretMetadata, "name" | "displayName" | "description" | "typeName" | "storeName" | "scope" | "status"> | null>(null);
  const editorSecret = useRef<SecretMetadata>({ ...initialEditorSecret });
  const updateRequestCount = useRef(0);
  const descriptorRequestCount = useRef(0);
  const secretListRequestCount = useRef(0);
  const context = useMemo<StudioEndpointContext>(() => ({
    baseUrl: "http://fixture.example",
    http: {
      getJson: async <T,>(url: string) => {
        if (url === "/secrets/descriptors") {
          descriptorRequestCount.current += 1;
          const requestNumber = descriptorRequestCount.current;

          if (scenario === "focused-retry" && requestNumber === 3) {
            await new Promise<void>(resolve => window.addEventListener("fixture-scope-failure", () => resolve(), { once: true }));
            throw new Error("Fixture scope catalog refresh failed.");
          }
          if (scenario === "retry-removed" && requestNumber === 3) {
            throw new Error("Fixture scope catalog refresh failed.");
          }
          if (scenario === "loading" && requestNumber === 3) {
            await new Promise(resolve => window.setTimeout(resolve, 800));
          }

          const scopes = scenario === "retry-removed" && requestNumber >= 4 ? [] : suggestedScopes;
          return { ...descriptors, scopes } as T;
        }
        if (url.startsWith("/secrets?")) {
          const requestNumber = ++secretListRequestCount.current;
          setListRequestCount(count => count + 1);
          if (scenario === "editor-focus-refresh" && requestNumber === 2) {
            await new Promise<void>(resolve => window.addEventListener("fixture-release-editor-refresh", () => resolve(), { once: true }));
          }
          const items = scenario === "inventory"
            ? inventoryResults(url)
            : scenario.startsWith("editor") || scenario === "mutation-attempts" ? [editorSecret.current] : [];
          const totalCount = scenario === "inventory" && !new URLSearchParams(url.split("?")[1] ?? "").get("search")?.trim()
            ? 101
            : items.length;
          return { items, totalCount } as T;
        }
        if (url.startsWith("/secrets/")) {
          const name = decodeURIComponent(url.slice("/secrets/".length));
          if (name === editorSecret.current.name) return editorSecret.current as T;
          if (name === laterInventorySecret.name) return laterInventorySecret as T;
        }
        setUnexpectedReadCount(count => count + 1);
        throw new Error(`Unexpected fixture GET ${url}`);
      },
      postJson: async <T,>(url: string, body: unknown) => {
        setMutationRequestCount(count => count + 1);
        if (url !== "/secrets") throw new Error(`Unexpected fixture POST ${url}`);
        if (scenario === "mutation-attempts") return rejectAfterFixtureRelease("Fixture secret creation failed after the request was attempted.");
        if (scenario === "tall-error") {
          const details = Array.from({ length: 24 }, () => "The test service rejected this secret after validating its metadata and selected storage configuration.").join(" ");
          throw new Error(`Fixture secret creation failed. ${details}`);
        }
        const request = body as CreateSecretRequest;
        const metadata: SecretMetadata = {
          id: `fixture-${request.name}`,
          name: request.name,
          displayName: request.displayName ?? request.name,
          typeName: request.typeName,
          storeName: request.storeName,
          scope: request.scope ?? null,
          tags: request.tags ?? [],
          status: "active",
          createdAt: "2026-10-18T12:00:00Z"
        };

        // Keep the fixture response and DOM strictly metadata-only. In particular, never echo
        // request.value back into the page or into the synthetic secret record.
        setCreatedMetadata({
          name: metadata.name,
          displayName: metadata.displayName,
          typeName: metadata.typeName,
          storeName: metadata.storeName,
          scope: metadata.scope,
          tags: metadata.tags,
          status: metadata.status
        });
        return metadata as T;
      },
      putJson: async <T,>(url: string, body: unknown) => {
        setMutationRequestCount(count => count + 1);
        if (url !== `/secrets/${encodeURIComponent(initialEditorSecret.name)}`) {
          throw new Error(`Unexpected fixture PUT ${url}`);
        }
        if (scenario === "mutation-attempts") return rejectAfterFixtureRelease("Fixture metadata update failed after the request was attempted.");
        updateRequestCount.current += 1;
        if (scenario === "editor-error" && updateRequestCount.current === 1) {
          throw new Error("Fixture metadata update failed.");
        }

        const request = body as { displayName: string; description?: string };
        editorSecret.current = {
          ...editorSecret.current,
          displayName: request.displayName,
          description: request.description,
          updatedAt: "2026-10-18T12:00:00Z"
        };
        setUpdatedMetadata({
          name: editorSecret.current.name,
          displayName: editorSecret.current.displayName,
          description: editorSecret.current.description,
          typeName: editorSecret.current.typeName,
          storeName: editorSecret.current.storeName,
          scope: editorSecret.current.scope,
          status: editorSecret.current.status
        });
        return editorSecret.current as T;
      },
      requestJson: async () => { throw new Error("No raw request expected in this fixture"); },
      deleteJson: async (url: string) => {
        setMutationRequestCount(count => count + 1);
        if (scenario === "mutation-attempts" && url === `/secrets/${encodeURIComponent(initialEditorSecret.name)}`) {
          return rejectAfterFixtureRelease("Fixture secret deletion failed after the request was attempted.");
        }
        throw new Error("No delete expected in this fixture");
      },
      postForm: async () => { setMutationRequestCount(count => count + 1); throw new Error("No form request expected in this fixture"); }
    }
  }), []);

  const dialogs = { confirm: async () => true, prompt: async () => null, alert: async () => undefined };
  const api = { backend: context, dialogs } as unknown as ElsaStudioModuleApi;
  const editor = route !== "/security/secrets";
  const name = route.endsWith("/edit") ? decodeURIComponent(route.split("/").at(-2)!) : undefined;
  const list = <SecretsPage context={context} dialogs={dialogs} navigate={navigate} />;
  const editorPage = <SecretEditorPage api={api} name={name} navigate={navigate} />;
  return (
    <ThemeProvider>
      {editor && !name && overlayList ? <>{list}{editorPage}</> : editor ? editorPage : list}
      <output data-testid="unexpected-secret-reads">{unexpectedReadCount}</output>
      <output data-testid="secret-list-requests">{listRequestCount}</output>
      <output data-testid="secret-mutation-requests">{mutationRequestCount}</output>
      {createdMetadata ? <output data-testid="created-secret-metadata">{JSON.stringify(createdMetadata)}</output> : null}
      {updatedMetadata ? <output data-testid="updated-secret-metadata">{JSON.stringify(updatedMetadata)}</output> : null}
    </ThemeProvider>
  );
}

createRoot(document.getElementById("root")!).render(<Fixture />);
