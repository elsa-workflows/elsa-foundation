import { describe, expect, it } from "vitest";
import { createEndpointContext, type StudioBackendSession } from "../sdk";
import { createStudioRegistry } from "../app/registry";
import { filterAccessibleNavigation, getTopLevelNavigationItemsByPlacement } from "../app/navigation/placement";
import { register as registerConnections } from "../../../../../../../extensions/Connections/studio/Elsa.Studio.Connections/Client/src/module";
import { register as registerSecrets } from "../../../../../../../extensions/Secrets/studio/Elsa.Studio.Secrets/Client/src/module";
import { register as registerExternalAuthentication } from "../../../../../../../extensions/Identity/studio/Elsa.Studio.Identity.ExternalAuthentication/Client/src/module";
import { register as registerUserTasks } from "../../../../../../../extensions/UserTasks/studio/Elsa.Studio.UserTasks/Client/src/module";
import { register as registerElsa3Import } from "../../../../../../../extensions/Elsa3/studio/Elsa.Studio.Elsa3Import/Client/src/module";

import { register as registerDashboard } from "../../../../../../../extensions/Dashboard/studio/Elsa.Studio.Dashboard/Client/src/module";
import { registerHome } from "../app/home/registerHome";

describe("registered integration navigation", () => {
  it("only exposes the optional Elsa 3 import navigation and live route with a compatible backend", () => {
    const host = { hostVersion: "1", sdkVersion: "1", ...createEndpointContext("https://studio.example") };
    const backend = createEndpointContext("https://backend.example");
    const capability = { id: "elsa.api.elsa3-import", contractVersion: "1", links: [
      { rel: "import-collections", href: "migration/elsa3/reusable-activities/collections" }
    ] };
    const capabilities = { capabilities: [capability] };
    const backendSession: StudioBackendSession = {
      key: "test", context: backend, identity: { status: "anonymous", roles: [], permissions: [] }, capabilities,
      profile: { id: "test", name: "Test", baseUrl: backend.baseUrl, environment: "Test", source: "configuration" },
      pendingWrites: 0, disposed: false, refreshCapabilities: async () => capabilities
    };
    const api = createStudioRegistry(host, { backendSession });
    const path = "/workflows/activity-definitions/import-elsa3";
    expect(api.routes.compose({ includeUnavailable: true })).toEqual([]);
    expect(api.navigation.list()).toEqual([]);
    expect(api.activityDefinitionCollectionActions?.list()).toEqual([]);

    registerElsa3Import(api);
    expect(api.featureAreas.list()).toEqual([expect.objectContaining({ id: "elsa3-import", ownedPaths: [path] })]);
    expect(api.navigation.list()).toEqual([]);
    expect(api.routes.list()).toEqual([]);
    expect(api.routes.compose({ includeUnavailable: true })).toEqual([expect.objectContaining({
      contribution: expect.objectContaining({ path }), availability: expect.objectContaining({ state: "unavailable" })
    })]);

    capability.links.push({ rel: "apply-drafts", href: "migration/elsa3/reusable-activities/collections/{collectionHandle}/apply-drafts" });
    expect(api.navigation.list()).toEqual([expect.objectContaining({ path, placement: "library" })]);
    const [route] = api.routes.list();
    expect(route.path).toBe(path);
    expect(api.activityDefinitionCollectionActions?.list()).toEqual([expect.objectContaining({ routeId: route.id })]);
  });

  it("keeps the shell's Home first and saved analytics discoverable in Operate", () => {
    const api = createStudioRegistry({ hostVersion: "1", sdkVersion: "1", ...createEndpointContext("https://studio.example") });
    registerDashboard(api);
    registerHome(api);
    const visible = filterAccessibleNavigation(api.navigation.list());
    expect(getTopLevelNavigationItemsByPlacement(visible, "home").map(item => item.path)).toEqual(["/dashboard"]);
    const analytics = getTopLevelNavigationItemsByPlacement(visible, "operate");
    expect(analytics.map(item => ({ label: item.label, path: item.path }))).toEqual([
      { label: "Dashboards", path: "/dashboards" },
      { label: "Questions", path: "/questions" }
    ]);
    for (const item of analytics) expect(item.requiresBackend).toEqual([{ id: "elsa.api.studio-dashboard", contractVersion: "1" }]);
  });

  it("places Connections before Secrets using actual module contributions", () => {
    const api = createStudioRegistry({ hostVersion: "1", sdkVersion: "1", ...createEndpointContext("https://studio.example") });
    registerSecrets(api);
    registerConnections(api);
    const visible = filterAccessibleNavigation(api.navigation.list());
    expect(getTopLevelNavigationItemsByPlacement(visible, "library").map(item => item.label)).toEqual(["Connections", "Secrets"]);
  });

  it("keeps the real User Tasks inbox and Forms discoverable in Operate", () => {
    const api = createStudioRegistry({ hostVersion: "1", sdkVersion: "1", ...createEndpointContext("https://studio.example") });
    registerUserTasks(api);
    const access = { authenticated: true, permissions: ["user-tasks:read", "user-tasks:manage", "user-task-forms:read", "user-task-forms:manage"] };
    const visible = filterAccessibleNavigation(api.navigation.list(), access);
    const operate = getTopLevelNavigationItemsByPlacement(visible, "operate");
    expect(operate.map(item => ({ label: item.label, path: item.path }))).toEqual([
      { label: "User tasks", path: "/user-tasks" },
      { label: "Task forms", path: "/user-tasks/forms" }
    ]);
    expect(getTopLevelNavigationItemsByPlacement(filterAccessibleNavigation(api.navigation.list(), { authenticated: true, permissions: [] }), "operate")).toEqual([]);
    const inboxOnly = filterAccessibleNavigation(api.navigation.list(), { authenticated: true, permissions: ["user-tasks:read"] });
    expect(getTopLevelNavigationItemsByPlacement(inboxOnly, "operate").map(item => item.label)).toEqual(["User tasks"]);
  });

  it("keeps external sign-in and user access discoverable under their own permissions", () => {
    const api = createStudioRegistry({ hostVersion: "1", sdkVersion: "1", ...createEndpointContext("https://studio.example") });
    registerExternalAuthentication(api);
    const access = { authenticated: true, canReadAdmin: false,
      permissions: ["identity/providers:read", "identity/providers:manage", "identity/users:read"] };
    const visible = filterAccessibleNavigation(api.navigation.list(), access);
    expect(getTopLevelNavigationItemsByPlacement(visible, "operate").map(item => item.path)).toContain("/security/external-sign-in");
    expect(getTopLevelNavigationItemsByPlacement(visible, "operate").map(item => item.path)).toContain("/security/user-access");
    const usersOnly = filterAccessibleNavigation(api.navigation.list(), { ...access, permissions: ["identity/users:read"] });
    expect(usersOnly.map(item => item.path)).toContain("/security/user-access");
    expect(usersOnly.map(item => item.path)).not.toContain("/security/external-sign-in");
    expect(filterAccessibleNavigation(api.navigation.list(), { ...access, permissions: [] })).toEqual([]);
    for (const item of visible) expect(item.requiresBackend).toEqual([{ id: "elsa.api.identity.external-authentication", contractVersion: "1" }]);
  });
});
