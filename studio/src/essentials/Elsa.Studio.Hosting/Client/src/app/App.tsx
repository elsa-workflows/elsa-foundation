import { StudioShellBreadcrumbTarget } from "@elsa-workflows/studio-ui";
import { TechnicalDetails, StudioAlert, StudioButton, StudioIconButton, StudioPageHeader, StudioResultState } from "./ui";
import { getStudioBranding } from "./runtime";
import React, { lazy, Suspense, useCallback, useEffect, useId, useLayoutEffect, useMemo, useRef, useState, useSyncExternalStore } from "react";
import {
  Activity,
  Blocks,
  ChevronDown,
  ChevronRight,
  ChevronUp,
  CircleHelp,
  ExternalLink,
  FileText,
  Gauge,
  GitBranch,
  Github,
  House,
  ListChecks,
  Maximize2,
  Minimize2,
  Paintbrush,
  PackageCheck,
  PackagePlus,
  PackageSearch,
  PanelLeftClose,
  PanelLeftOpen,
  PlayCircle,
  Search,
  Server,
  Shield,
  Settings,
  SlidersHorizontal
} from "lucide-react";
import type {
  ElsaStudioModuleApi,
  StudioDiagnosticsWidgetContribution,
  StudioDiagnosticsWidgetProps,
  StudioDiagnosticsWidgetState,
  StudioModulesResponse,
  StudioNavigationContribution,
  StudioNavigationPlacement,
  StudioNavigationSection,
  StudioWeaverPromptRequest,
  StudioPanelContribution,
  StudioFeatureAreaContribution,
  StudioContributionAvailability
} from "../sdk";
import { AuthProvider, AnonymousAuthProvider, evaluateBackendRequirements, isStudioWorkspaceTabClick, openStudioWorkspaceTab, qualifyStudioBackendPath, reviewStudioNavigation, settleStudioNavigationReview, studioBackendCapabilitiesChangedEvent, useAuthContext } from "@elsa-workflows/studio-sdk";
import { createStudioRegistry, findFeatureAreaForPath } from "./registry";
import type { AuthProviderManager } from "../sdk";
import { getStudioRuntimeConfig, getStudioRuntimeSettings } from "./runtime";
import { StudioAuthBoundary, createStudioAuthManager, createStudioEndpointContext } from "./auth/studioAuth";
import { disposeStudioModuleInstance, initializeStudioModules, registerStudioModuleInstances, type StudioLoadedModule } from "./loader";
import type {StudioConnectionController, StudioManagedBackendSession, StudioShellContribution} from "../sdk";
import {watchStudioModuleChanges} from "./moduleReset";
import {ConfiguredBackendConnection,reloadConnectionOnPageRestore} from "./connection";
import { ThemeProvider, useNavMode, useWorkspaceStyle } from "./components/ThemeProvider";
import { ThemeSwitcher } from "./components/ThemeSwitcher";
import { UserMenu } from "./components/UserMenu";
import { defaultThemeStoreCapabilities, getThemeStoreCapabilities, type ThemeStoreCapabilities } from "./themes/themeStoreApi";
import { QueryProvider } from "./providers/QueryProvider";
import { useStudioManifest } from "./hooks/useStudioManifest";
import { getHealthErrorMessage } from "./hooks/useHostHealth";
import { dialogs } from "./dialogs";
import { DialogHost } from "./ui/dialog/DialogHost";
import { NotificationCenter } from "./ui/feedback/NotificationCenter";
import { ToastHost } from "./ui/feedback/ToastHost";
import { notificationController, notificationStorage } from "./notifications";
import { readToastDurationPreference, saveToastDurationPreference, type ToastDurationPreference } from "./toastDurationPreference";
import { useNotificationScope } from "./useNotificationScope";
import { SkeletonRows } from "./ui/feedback/FeedbackStates";
import { registerBuiltInSettingEditors } from "./ui/shared";
import { StudioTabs, StudioTabPanel, tabElementIds } from "./ui/layout/Tabs";
import { ModuleManagementPage } from "./modules/ModuleManagementPage";
import { PackageFeedsPage } from "./modules/PackageFeedsPage";
import { ThemeBuilderPage } from "./modules/ThemeBuilderPage";
import { registerBuiltInPropertyEditors } from "./propertyEditors";
import { registerHome } from "./home/registerHome";
import {
  compareNavigationItems,
  filterAccessibleNavigation,
  getChildNavigationItems,
  getNavigationPlacement,
  getNavigationSection as resolveNavigationSection,
  getTopLevelNavigationItems as resolveTopLevelNavigationItems,
  getTopLevelNavigationItemsByPlacement,
  navigationGroups,
  resolveNavigationPlacement,
  readNavigationGroups,
  writeNavigationGroups,
  type NavigationAccess
} from "./navigation/placement";
import { NavigationSearch } from "./navigation/NavigationSearch";
import { NavigationGroup } from "./navigation/NavigationGroup";
import { NavigationContextLink, NavigationViews, findNavigationViews } from "./navigation/NavigationViews";
import { useShellNavigationAccess } from "./navigation/useShellNavigationAccess";
import {
  appearanceChromeStorageKeys,
  appearanceResetEventName
} from "./themes/appearance";
import {
  getSettingsSectionGroups,
  hasSettingsSections,
  isSettingsSurfacePath,
  resolveSettingsSection
} from "./settings/settingsSections";
import { isNavigationItemActive } from "./navigation/active";
import elsaLogo from "../assets/images/icon.png";
import { WeaverSurface } from "./weaver";
import "./styles.css";
import "./themes/workspaceStyles.css";
import "./navigation/navigation.css";
import { WeaverLauncher, createWeaverClient, type WeaverSessionIndicatorSession } from "./weaver";
import "./weaver/weaverControls.css";
import "./weaver/weaver.css";
import { HostAuthContext } from "./auth/HostAuthContext";
import { useWorkspaceTabs } from "./workspace/useWorkspaceTabs";
import { WorkspaceTabStrip, type WorkspaceTabView } from "./workspace/WorkspaceTabStrip";
import { WorkspaceTabPanels } from "./workspace/WorkspaceTabPanels";
import { useWorkspaceShortcuts } from "./workspace/useWorkspaceShortcuts";
import { locationPathname, resolveTabTitle, type WorkspaceTab } from "./workspace/model";

const DevDisclosurePage = import.meta.env.DEV
  ? lazy(() => import("./ui/disclosure/DisclosureFixturePage").then(module => ({ default: module.DisclosureFixturePage })))
  : null;
const SettingsRoute = lazy(() => import("./settings/SettingsRoute").then(module => ({ default: module.SettingsRoute })));


type LoadState = "loading" | "ready" | "failed";
type NavigationSection = StudioNavigationSection;
type NavIconTileStyle = React.CSSProperties & { "--nav-icon-color": string };
type DiagnosticsWidgetBoundaryProps = {
  children: React.ReactNode;
  title: string;
};
type DiagnosticsWidgetBoundaryState = {
  error: string | null;
};

// Single source of truth for the categorical nav-icon accent colours. Both the built-in
// navigation entries and getDefaultNavIconColor() (which matches contributed modules by id
// substring) resolve against this map so the palette is defined exactly once.
// (The HostHealthRegistry/HostHealthEntry types that #192 added here alongside this map now live in
// hooks/useHostHealth.ts after the #189 Query migration, so they are intentionally not re-added.)
const navIconColors = {
  dashboard: "var(--studio-nav-icon-blue)",
  weather: "var(--studio-nav-icon-teal)",
  diagnostics: "var(--studio-success-fg)",
  modules: "var(--studio-nav-icon-violet)",
  feeds: "var(--studio-nav-icon-amber)",
  themes: "var(--studio-nav-icon-teal)"
} as const;

const builtInNavigation: StudioNavigationContribution[] = [
  { id: "modules", label: "Modules", path: "/modules", activePathPrefix: "/modules", order: 10, iconColor: navIconColors.modules, placement: "admin" },
  { id: "package-feeds", label: "Package feeds", path: "/package-feeds", activePathPrefix: "/package-feeds", order: 30, iconColor: navIconColors.feeds, placement: "admin" },
  { id: "diagnostics", label: "Diagnostics", path: "/diagnostics", activePathPrefix: "/diagnostics", order: 60, iconColor: navIconColors.diagnostics, placement: "operate", childDisplay: "views", viewLabel: "Overview" }
];

const themeBuilderNavigation: StudioNavigationContribution = {
  id: "theme-builder",
  label: "Theme builder",
  path: "/theme-builder",
  activePathPrefix: "/theme-builder",
  order: 20,
  iconColor: navIconColors.themes,
  placement: "admin"
};

const appearanceNavigation: StudioNavigationContribution = {
  id: "appearance",
  label: "Appearance",
  path: "/settings/appearance",
  activePathPrefix: "/settings/appearance",
  order: 10,
  iconColor: navIconColors.themes,
  placement: "settings"
};

const ModulesChangedEventName = "elsa-studio:modules-changed";
const sidebarCollapsedStorageKey = appearanceChromeStorageKeys.sidebarCollapsed;
const bottomPanelHeightStorageKey = appearanceChromeStorageKeys.bottomPanelHeight;
const activeBottomPanelStorageKey = appearanceChromeStorageKeys.activeBottomPanel;
const bottomPanelCollapsedStorageKey = appearanceChromeStorageKeys.bottomPanelCollapsed;
const bottomPanelMaximizedStorageKey = appearanceChromeStorageKeys.bottomPanelMaximized;
const defaultBottomPanelHeight = 260;
const minBottomPanelHeight = 140;
const maxBottomPanelHeight = 560;
const minWorkspaceHeight = 280;

type ConnectionApplicationProps = {authManager:AuthProviderManager|null;backendSession:StudioManagedBackendSession;connections:StudioConnectionController;modules:readonly StudioLoadedModule[];manifest:StudioModulesResponse};

function ShellContributions({modules,api,placement,navigate}:{modules:readonly StudioLoadedModule[];api?:ElsaStudioModuleApi|null;placement:StudioShellContribution["placement"];navigate:(path:string)=>void}) {
 const slots=api?.shell ? api.shell.compose().filter(item=>item.availability.state==="available").map(item=>item.contribution) : modules.flatMap(item=>item.instance.shell??[]).filter(item=>!item.requiresBackend?.length && (!item.availability || item.availability.state==="available"));
 return <>{slots.filter(item=>item.placement===placement).sort((a,b)=>(a.order??500)-(b.order??500)).map(item=>{const Component=item.component;return <Component key={item.id} navigate={navigate}/>;})}</>;
}

function AppContent({ authManager,backendSession,connections,modules,manifest }: ConnectionApplicationProps) {
  const [state, setState] = useState<LoadState>("loading");
  const [error, setError] = useState<string | null>(null);
  const [api, setApi] = useState<ElsaStudioModuleApi | null>(null);
  const [registryGeneration,setRegistryGeneration]=useState(0);
  const [moduleRegistryRevision, setModuleRegistryRevision] = useState(0);
  const [themeCapabilities, setThemeCapabilities] = useState<ThemeStoreCapabilities>(defaultThemeStoreCapabilities);
  const [assistantOpen, setAssistantOpen] = useState(false);
  const [toastDurationPreference, setToastDurationPreference] = useState<ToastDurationPreference>(() => readToastDurationPreference());
  useNotificationScope(backendSession, notificationController, notificationStorage);
  const [weaverSessions, setWeaverSessions] = useState<WeaverSessionIndicatorSession[]>([]);
  const [incomingPrompt, setIncomingPrompt] = useState<(StudioWeaverPromptRequest & { id: string }) | null>(null);
  const incomingPromptRef = useRef<(StudioWeaverPromptRequest & { id: string }) | null>(null);
  const contentRef = useRef<HTMLElement>(null);
  const workspaceBaseId = useId();
  const runtimeConfig = getStudioRuntimeConfig();
  const shellBaseUrl = window.location.origin;
  const backendBaseUrl = backendSession.profile.baseUrl;
  // The shell endpoint context (host origin) routed through the authenticated HTTP client: the manifest
  // query fetches `/_elsa/studio/modules` through this, so the boot document carries the bearer token
  // (when a user provider is configured). Anonymous boot — no provider — falls back to the plain SDK client.
  // No management-key header rides any request: after ADR 0037 / #248 the browser holds no host management key.
  const shellContext = useMemo(
    () => createStudioEndpointContext(shellBaseUrl, authManager),
    [authManager, shellBaseUrl]
  );

  // Cross-surface prompt dispatch (e.g. an "Explain this workflow" action) opens the Weaver dock and forwards the prompt.
  useEffect(() => {
    if (!api) return;
    const unsubscribe = api.weaver.onPrompt(prompt => {
      const pending = incomingPromptRef.current;
      // React may batch synchronous dispatches before the dock consumes either. Explicitly
      // settle the displaced intent; this transport slot is not a durable prompt queue.
      const incoming = { ...prompt, id: `prompt-${Date.now()}-${Math.random()}` };
      incomingPromptRef.current = incoming;
      setAssistantOpen(true);
      setIncomingPrompt(incoming);
      if (pending?.requestId && pending.requestId !== prompt.requestId) api.weaver.publishPromptResult({ requestId: pending.requestId, status: "cancelled", text: "" });
    });
    return () => {
      unsubscribe();
      const pending = incomingPromptRef.current;
      incomingPromptRef.current = null;
      setIncomingPrompt(null);
      if (pending?.requestId) api.weaver.publishPromptResult({ requestId: pending.requestId, status: "cancelled", text: "" });
    };
  }, [api]);

  const consumeIncomingPrompt = useCallback((id: string) => {
    // The shell outlives dock and registry remounts. Retaining an attempted request here
    // would submit it again as fresh intent when a new assistant lifetime becomes ready.
    if (incomingPromptRef.current?.id === id) incomingPromptRef.current = null;
    setIncomingPrompt(current => current?.id === id ? null : current);
  }, []);

  const updateToastDurationPreference = (preference: ToastDurationPreference) => {
    setToastDurationPreference(preference);
    saveToastDurationPreference(preference);
  };

  // Probe the Weaver provider once so provider-gated affordances (e.g. the workflow "Risks" action) can be
  // disabled before the user opens the Weaver dock. "unavailable"/"disabled" mean the provider can deliver
  // nothing; a failed probe is treated the same. The Weaver dock refreshes this on its own bootstrap.
  useEffect(() => {
    if (!api) return;
    let disposed = false;
    if (evaluateBackendRequirements(api.backendSession,[{id:"elsa.api.weaver",contractVersion:"1"}]).state !== "available") {
      api.weaver.providerAvailability.set(false);
      return;
    }
    void createWeaverClient(api.backend).bootstrap()
      .then(result => {
        if (!disposed) api.weaver.providerAvailability.set(result.enabled && result.providerStatus !== "unavailable" && result.providerStatus !== "disabled");
      })
      .catch(() => {
        if (!disposed) api.weaver.providerAvailability.set(false);
      });
    return () => { disposed = true; };
  }, [api]);

  // The boot manifest is fetched through TanStack Query, using the authenticated shell HTTP client so
  // the manifest request carries auth + management-key headers; the effect below turns manifest data
  // into a loaded registry (module loading + contribution registration are side effects, not cacheable data).
  const manifestQuery = {data:manifest,isPending:false,isError:false,error:null as Error|null};
  useEffect(() => {
    const refresh = (event:Event) => {
      const detail = (event as CustomEvent<{key:string;refreshed?:boolean}>).detail;
      if (detail?.key !== backendSession.key) return;
      if (detail.refreshed) {setModuleRegistryRevision(value => value+1);return;}
      void backendSession.refreshCapabilities().catch(() => undefined).finally(() => setModuleRegistryRevision(value => value+1));
    };
    window.addEventListener(studioBackendCapabilitiesChangedEvent,refresh);
    return () => window.removeEventListener(studioBackendCapabilitiesChangedEvent,refresh);
  },[backendSession]);

  useEffect(() => {
    let disposed = false;

    async function loadThemeCapabilities() {
      const capabilities = await getThemeStoreCapabilities(shellContext);
      if (!disposed) {
        setThemeCapabilities(capabilities);
      }
    }

    void loadThemeCapabilities();
    window.addEventListener(ModulesChangedEventName, loadThemeCapabilities);
    return () => {
      disposed = true;
      window.removeEventListener(ModulesChangedEventName, loadThemeCapabilities);
    };
  }, [shellContext]);

  useEffect(() => {
    if (manifestQuery.isPending) {
      setState("loading");
      return;
    }

    if (manifestQuery.isError) {
      setError(manifestQuery.error instanceof Error ? manifestQuery.error.message : String(manifestQuery.error));
      setState("failed");
      return;
    }

    const manifestResponse = manifestQuery.data;
    if (!manifestResponse) return;

    let disposed = false;

    async function loadRegistry(manifest: StudioModulesResponse) {
      try {
        setState("loading");
        // Route both endpoint contexts through the authenticated HTTP client when a user provider is
        // configured, so backend/host requests attach a bearer token and refresh-retry on 401. When no
        // provider is configured this yields the plain SDK client (anonymous path). No management-key
        // header rides any request (ADR 0037 / #248). The manifest document itself was already fetched
        // (through the same authenticated shell context) by useStudioManifest; here we only turn it into
        // a loaded registry.
        const backendContext = backendSession.context;
        const enabledFeatures = [...new Set((manifest.modules ?? []).flatMap(module => [module.id, ...(module.capabilities ?? [])]))];
        const registry = createStudioRegistry({
          hostVersion: manifest.hostVersion,
          sdkVersion: manifest.sdkVersion,
          // The Studio host serves its own gated management surface (module management, feature management,
          // console-stream); those requests carry the user bearer via the authenticated host context. The
          // hub credential is the user-JWT factory (see createStudioEndpointContext).
          ...createStudioEndpointContext(shellBaseUrl, authManager)
        }, {
          backendBaseUrl,
          backendHttp: backendContext.http,
          backendContext,
          backendSession,
          connection: connections,
          hostSession: connections.hostIdentity,
          runtime: {
            ...getStudioRuntimeSettings(runtimeConfig, backendSession.identity),
            enabledFeatures
          }
        });
        registerBuiltInSettingEditors(registry);

        for (const diagnostic of manifest.diagnostics) {
          registry.diagnostics.add(diagnostic);
        }

        await registerStudioModuleInstances(modules,registry);
        registerBuiltInContributions(registry);

        if (!disposed) {
          setApi(registry);
          setRegistryGeneration(value=>value+1);
          setState("ready");
        }
      } catch (e) {
        if (!disposed) {
          setError(e instanceof Error ? e.message : String(e));
          setState("failed");
        }
      }
    }

    void loadRegistry(manifestResponse);

    return () => {
      disposed = true;
    };
    // runtimeConfig reads the stable window.__ELSA_STUDIO_RUNTIME__ global (constant for the page lifetime), so it is
    // intentionally not a dependency — listing it would re-run boot on every render for a value that never changes.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [authManager, backendBaseUrl, backendSession, connections, manifestQuery.data, manifestQuery.isError, manifestQuery.error, manifestQuery.isPending, moduleRegistryRevision, shellBaseUrl, modules]);

  const routes = useMemo(() => api?.routes.compose({includeUnavailable:true}).map(({contribution,availability}) => ({...contribution,availability})) ?? [], [api]);
  const enabledFeatures = useMemo(() => {
    const features = new Set<string>();
    for (const module of manifestQuery.data?.modules ?? []) {
      features.add(module.id);
      for (const capability of module.capabilities ?? []) {
        features.add(capability);
      }
    }
    return features;
  }, [manifestQuery.data]);
  const access = useShellNavigationAccess(enabledFeatures);
  const navigation = useMemo(
    () => getStudioNavigation(api?.navigation.list() ?? [], {
      includeThemeBuilder: themeCapabilities.managementEnabled,
      hasDiagnosticWidgets: (api?.diagnosticsWidgets.list().length ?? 0) > 0,
      access
    }),
    [api, themeCapabilities.managementEnabled, access]
  );
  const panels = useMemo(
    () => (api?.panels.list() ?? []).sort((a, b) => (a.order ?? 500) - (b.order ?? 500)),
    [api]
  );
  const featureAreas = useMemo(
    () => (api?.featureAreas.list() ?? []).sort((a, b) => (a.order ?? 500) - (b.order ?? 500)),
    [api]
  );
  const settingsGroups = getSettingsSectionGroups(navigation, access);
  const workspaceScope = useMemo(() => ({
    origin: window.location.origin,
    backendId: backendSession.profile.id,
    backendBaseUrl: backendSession.profile.baseUrl,
    subject: backendSession.identity.subject,
    tenantId: backendSession.identity.tenantId
  }), [backendSession]);
  const resourceKeyOf = useCallback((location: string) => {
    const route = findRouteForPath(routes, locationPathname(location));
    try {
      return route?.workspace?.resourceKey?.(new URL(location, window.location.origin)) ?? null;
    } catch {
      return null;
    }
  }, [routes]);
  const defaultTitleOf = useCallback((location: string) => describeScreen(locationPathname(location), routes, navigation, featureAreas, settingsGroups), [featureAreas, navigation, routes, settingsGroups]);
  const titleOfRef = useRef<(tab: WorkspaceTab) => string>(() => "Studio");
  const workspace = useWorkspaceTabs({
    scope: workspaceScope,
    qualifyPath: path => connections.qualifyPath(path),
    resourceKeyOf,
    titleOf: tab => titleOfRef.current(tab),
    contentRef
  });
  const { path, navigate: navigateTo } = workspace;
  const tabTitleOf = useCallback((tab: WorkspaceTab) => {
    const fallback = defaultTitleOf(tab.location);
    return resolveTabTitle(tab, workspace.screenKeyOf(tab.location), fallback.title).title;
  }, [defaultTitleOf, workspace]);
  titleOfRef.current = tabTitleOf;
  useWorkspaceShortcuts(state === "ready" ? workspace : null);
  const settingsSurface = isSettingsSurfacePath(path, navigation);

  const renderScreen = useCallback((location: string) => {
    const screenPath = locationPathname(location);
    const screenSettingsSurface = isSettingsSurfacePath(screenPath, navigation);
    const route = findRouteForPath(routes, screenPath);
    const RouteComponent = route?.component;
    const area = findFeatureAreaForPath(featureAreas, screenPath);
    const accessibleNavigation = filterAccessibleNavigation(navigation, access);
    const viewNavigation = findNavigationViews(screenPath, accessibleNavigation);
    const builtIn = screenPath === "/diagnostics" || screenPath === "/diagnostics/modules" || Boolean(DevDisclosurePage && screenPath === "/dev/disclosure");
    return (
      <>
        {viewNavigation && !screenSettingsSurface ? <>
          {viewNavigation.parent.id === "library" ? (
            <StudioPageHeader className="studio-library-header" headingLevel={2} title="Library" description="Reusable building blocks for your workflows."
              actions={accessibleNavigation.some(item => item.id === "workflows-activity-availability") ? (
                <NavigationContextLink path="/settings/workflows-activity-availability" onNavigate={navigateTo}>Activity availability</NavigationContextLink>
              ) : undefined} />
          ) : null}
          <NavigationViews {...viewNavigation} path={screenPath} onNavigate={navigateTo} />
        </> : null}
        {screenSettingsSurface ? (
          <Suspense fallback={<SkeletonRows rows={8} label="Loading settings" />}>
            {/* Legacy /modules, /package-feeds and /theme-builder URLs must stay on this surface so the host-control gate applies. */}
            <SettingsRoute
              path={screenPath}
              navigation={navigation}
              enabledFeatures={enabledFeatures}
              onNavigate={navigateTo}
              renderSection={section => renderHostSettingsSection(section, api!, routes, navigateTo, themeCapabilities.managementEnabled)}
            />
          </Suspense>
        ) : null}
        {screenPath === "/diagnostics" ? <Diagnostics api={api!} navigation={filterAccessibleNavigation(navigation, access)} onNavigate={navigateTo} /> : null}
        {screenPath === "/diagnostics/modules" ? <ModuleDiagnostics api={api!} /> : null}
        {DevDisclosurePage && screenPath === "/dev/disclosure" ? (
          <Suspense fallback={null}>
            <DevDisclosurePage />
          </Suspense>
        ) : null}
        {!screenSettingsSurface && RouteComponent ? route.availability.state === "available" ? <RouteComponent navigate={navigateTo} /> : <section className="studio-page">
          <StudioPageHeader headingLevel={2} title={route.label} />
          <StudioResultState title="Page unavailable" description={route.availability.source === "runtime"
            ? "This page is unavailable on the selected backend." : route.availability.reason}>
            {route.availability.source === "runtime" && route.availability.reason ? <TechnicalDetails>{route.availability.reason}</TechnicalDetails> : null}
          </StudioResultState>
        </section> : null}
        {!screenSettingsSurface && !RouteComponent && !builtIn ? (
          <div className="empty-state" role="status">
            {area
              ? `${area.title} owns ${screenPath}, but no route component is registered for it.`
              : `No Studio route is registered for ${screenPath}. Its module may be disabled or no longer installed; close this tab or navigate elsewhere.`}
          </div>
        ) : null}
      </>
    );
  }, [access, api, enabledFeatures, featureAreas, navigateTo, navigation, routes, themeCapabilities.managementEnabled]);

  if (state === "loading") {
    return (
      <ThemeProvider storeContext={shellContext}>
        <ShellFrame navigation={navigation} panels={[]} path={path} title="Loading modules" onNavigate={navigateTo} backendBaseUrl={backendBaseUrl} backendAction={(api?.shell?.list().some(slot=>slot.placement==="connection") ?? modules.some(item=>item.instance.shell?.some(slot=>slot.placement==="connection"))) ? <ShellContributions api={api} modules={modules} placement="connection" navigate={navigateTo}/> : undefined} enabledFeatures={enabledFeatures} accountAction={<UserMenu />}>
          <ShellContributions api={api} modules={modules} placement="notice" navigate={navigateTo}/>
          <SkeletonRows rows={8} label="Loading Studio modules" />
        </ShellFrame>
      </ThemeProvider>
    );
  }

  if (state === "failed") {
    return (
      <ThemeProvider storeContext={shellContext}>
        <ShellFrame navigation={navigation} panels={[]} path={path} title="Startup failed" onNavigate={navigateTo} backendBaseUrl={backendBaseUrl} backendAction={(api?.shell?.list().some(slot=>slot.placement==="connection") ?? modules.some(item=>item.instance.shell?.some(slot=>slot.placement==="connection"))) ? <ShellContributions api={api} modules={modules} placement="connection" navigate={navigateTo}/> : undefined} enabledFeatures={enabledFeatures} accountAction={<UserMenu />}>
          <div className="error-state">{error}</div>
          <ShellContributions api={api} modules={modules} placement="notice" navigate={navigateTo}/>
          <ShellContributions api={api} modules={modules} placement="recovery" navigate={navigateTo}/>
        </ShellFrame>
      </ThemeProvider>
    );
  }

  const activeRoute = findRouteForPath(routes, path);
  const owningFeatureArea = findFeatureAreaForPath(featureAreas, path);
  const settingsSection = settingsSurface ? resolveSettingsSection(path, settingsGroups) : undefined;
  const pageTitle = settingsSection?.label
    ?? screenLabel(path, activeRoute, navigation)
    ?? owningFeatureArea?.title
    ?? (settingsSurface ? "Settings" : "Studio");
  const tabViews: WorkspaceTabView[] = workspace.state.tabs.map(tab => {
    const fallback = defaultTitleOf(tab.location);
    const title = resolveTabTitle(tab, workspace.screenKeyOf(tab.location), fallback.title);
    return {
      id: tab.id,
      title: title.title,
      detail: title.detail ?? (title.title === fallback.title ? fallback.detail : undefined),
      icon: <ScreenIcon path={locationPathname(tab.location)} navigation={navigation} />,
      pinned: tab.pinned,
      guarded: Boolean(tab.guarded) && tab.id !== workspace.state.activeId
    };
  });

  return (
    <ThemeProvider storeContext={shellContext}>
      <ShellFrame
        navigation={navigation}
        panels={panels}
        path={path}
        title={pageTitle}
        onNavigate={navigateTo}
        backendBaseUrl={backendBaseUrl}
        backendAction={(api?.shell?.list().some(slot=>slot.placement==="connection") ?? modules.some(item=>item.instance.shell?.some(slot=>slot.placement==="connection"))) ? <ShellContributions api={api} modules={modules} placement="connection" navigate={navigateTo}/> : undefined}
        enabledFeatures={enabledFeatures}
        assistantAction={evaluateBackendRequirements(backendSession,[{id:"elsa.api.weaver",contractVersion:"1"}]).state === "available" ? <WeaverLauncher open={assistantOpen} sessions={weaverSessions} onClick={() => setAssistantOpen(current => !current)} /> : null}
        notificationAction={<NotificationCenter navigate={navigateTo} toastDurationPreference={toastDurationPreference} onToastDurationPreferenceChange={updateToastDurationPreference} />}
        themeAction={themeCapabilities.pickerEnabled ? <ThemeSwitcher /> : null}
        accountAction={<UserMenu />}
        contentRef={contentRef}
        toastHost={<ToastHost navigate={navigateTo} durationPreference={toastDurationPreference} />}
        tabStrip={
          <WorkspaceTabStrip
            baseId={workspaceBaseId}
            tabs={tabViews}
            activeId={workspace.state.activeId}
            notice={workspace.notice}
            onDismissNotice={workspace.dismissNotice}
            onActivate={workspace.activate}
            onClose={workspace.close}
            onCloseOthers={workspace.closeOthers}
            onCloseAll={workspace.closeAll}
            onNewTab={() => workspace.open("/", { newTab: true })}
            onPin={workspace.setPinned}
            onMove={workspace.move}
          />
        }
      >
        <ShellContributions api={api} modules={modules} placement="notice" navigate={navigateTo}/>
        <WorkspaceTabPanels
          baseId={workspaceBaseId}
          tabs={workspace.state.tabs}
          activeId={workspace.state.activeId}
          renderScreen={renderScreen}
          titleOf={tabTitleOf}
          setTitle={workspace.setTitle}
          isActive={workspace.isActive}
          markPendingWork={workspace.markPendingWork}
          onCloseTab={workspace.close}
        />
      </ShellFrame>
      {assistantOpen ? (
        <WeaverSurface key={registryGeneration} api={api!} surface={{ route: path }} variant="dock" onClose={() => setAssistantOpen(false)} onSessionIndicatorChange={setWeaverSessions} incomingPrompt={incomingPrompt} onPromptConsumed={consumeIncomingPrompt} />
      ) : null}
    </ThemeProvider>
  );
}

/** The shell's default identity for a screen: its settings section, navigation entry or route, with a short id for resource routes. */
export function describeScreen(
  path: string,
  routes: ReadonlyArray<{ path: string; label: string }>,
  navigation: StudioNavigationContribution[],
  featureAreas: StudioFeatureAreaContribution[],
  settingsGroups: ReturnType<typeof getSettingsSectionGroups>
): { title: string; detail?: string } {
  if (isSettingsSurfacePath(path, navigation)) return { title: resolveSettingsSection(path, settingsGroups)?.label ?? "Settings" };
  const route = findRouteForPath([...routes], path);
  if (route && route.path.includes(":")) {
    const segments = path.split("/").filter(Boolean);
    const parameter = route.path.split("/").filter(Boolean).map((segment, index) => segment.startsWith(":") ? segments[index] : null).filter(Boolean).pop();
    const value = parameter ? safeDecodeSegment(parameter) : undefined;
    return { title: route.label, detail: value ? value.length > 10 ? `${value.slice(0, 8)}…` : value : undefined };
  }
  return {
    title: screenLabel(path, route, navigation)
      ?? findFeatureAreaForPath(featureAreas, path)?.title
      ?? (path === "/" ? "Home" : "Studio")
  };
}

function screenLabel(path: string, route: { path: string; label: string } | undefined, navigation: StudioNavigationContribution[]) {
  const active = navigation.find(item => isNavigationItemActive(item, path, navigation));
  if (route?.path === path && active?.path !== path) return route.label;
  return active?.label ?? route?.label;
}

/** Shell rendering must survive a malformed restored address; fall back to the raw segment. */
function safeDecodeSegment(segment: string) {
  try {
    return decodeURIComponent(segment);
  } catch {
    return segment;
  }
}

function ScreenIcon({ path, navigation }: { path: string; navigation: StudioNavigationContribution[] }) {
  if (isSettingsSurfacePath(path, navigation)) return <Settings size={14} style={{ color: navIconColors.themes }} />;
  const item = [...navigation].reverse().find(candidate => isNavigationItemActive(candidate, path, navigation));
  if (!item) return <FileText size={14} />;
  return <span style={{ display: "inline-flex", color: item.iconColor ?? getDefaultNavIconColor(item.id) }}><NavIcon id={item.id} icon={item.icon} /></span>;
}

export function findRouteForPath<TRoute extends { path: string }>(routes: TRoute[], path: string) {
  return routes.find(route => route.path === path) ?? routes.find(route => routeMatchesPath(route.path, path));
}

function routeMatchesPath(routePath: string, path: string) {
  const routeSegments = routePath.split("/").filter(Boolean);
  const pathSegments = path.split("/").filter(Boolean);
  if (routeSegments.length !== pathSegments.length) return false;

  return routeSegments.every((segment, index) =>
    segment.startsWith(":") || segment === pathSegments[index]);
}

/**
 * Publishes the top bar's bottom edge as `--studio-shell-header-bottom` on the document root, so host
 * overlays bounded by the header (toasts, the Notification Center) follow theme layouts and the
 * stacked narrow-viewport layout instead of assuming a fixed header height. The shell itself never
 * scrolls, so the edge only moves when the header or the main frame around it resizes.
 */
function useShellHeaderBottom(headerRef: React.RefObject<HTMLElement | null>) {
  useLayoutEffect(() => {
    const header = headerRef.current;
    if (!header) return;
    const root = document.documentElement;
    const publish = () => {
      root.style.setProperty("--studio-shell-header-bottom", `${Math.max(0, Math.round(header.getBoundingClientRect().bottom))}px`);
    };
    publish();
    const observer = typeof ResizeObserver === "undefined" ? null : new ResizeObserver(publish);
    observer?.observe(header);
    if (header.parentElement) observer?.observe(header.parentElement);
    window.addEventListener("resize", publish);
    return () => {
      observer?.disconnect();
      window.removeEventListener("resize", publish);
      root.style.removeProperty("--studio-shell-header-bottom");
    };
  }, [headerRef]);
}

/** Keep bottom-anchored overlays above the dock, including floating layouts and dock resizing. */
function useShellBottomInset(panelRef: React.RefObject<HTMLElement | null>) {
  const [panelHeight, setPanelHeight] = useState<number>();
  useLayoutEffect(() => {
    const panel = panelRef.current;
    if (!panel) return;
    const root = document.documentElement;
    const publish = () => {
      const bounds = panel.getBoundingClientRect();
      root.style.setProperty("--studio-shell-bottom-inset", `${Math.max(0, Math.round(window.innerHeight - bounds.top))}px`);
      if (bounds.height > 0) setPanelHeight(Math.round(bounds.height));
    };
    publish();
    const observer = typeof ResizeObserver === "undefined" ? null : new ResizeObserver(publish);
    observer?.observe(panel);
    if (panel.parentElement) observer?.observe(panel.parentElement);
    window.addEventListener("resize", publish);
    return () => {
      observer?.disconnect();
      window.removeEventListener("resize", publish);
      root.style.removeProperty("--studio-shell-bottom-inset");
    };
  }, [panelRef]);
  return panelHeight;
}

export function ShellFrame({
  navigation,
  panels,
  path,
  title,
  backendBaseUrl,
  assistantAction,
  notificationAction,
  themeAction,
  accountAction,
  backendAction,
  enabledFeatures,
  onNavigate,
  tabStrip,
  contentRef,
  toastHost,
  children
}: {
  navigation: StudioNavigationContribution[];
  panels: StudioPanelContribution[];
  path: string;
  title: string;
  backendBaseUrl: string;
  assistantAction?: React.ReactNode;
  notificationAction?: React.ReactNode;
  themeAction?: React.ReactNode;
  accountAction?: React.ReactNode;
  backendAction?: React.ReactNode;
  enabledFeatures?: ReadonlySet<string> | readonly string[];
  onNavigate: (path: string) => void;
  /** The workspace tab strip, shown between the top bar and the content area once Studio is ready. */
  tabStrip?: React.ReactNode;
  contentRef?: React.Ref<HTMLElement>;
  /** Fixed host feedback remains available when the dock hides the workspace. */
  toastHost?: React.ReactNode;
  children: React.ReactNode;
}) {
  const [navQuery, setNavQuery] = useState("");
  const searchInput = useRef<HTMLInputElement>(null);
  const workspaceStyle = useWorkspaceStyle();
  const [navCollapsedChoice, setNavCollapsedChoice] = useState<boolean | null>(() => {
    try {
      const saved = window.localStorage.getItem(sidebarCollapsedStorageKey);
      return saved === "true" ? true : saved === "false" ? false : null;
    } catch { return null; }
  });
  const navCollapsed = navCollapsedChoice ?? workspaceStyle === "focus";
  const [desktopNavigation, setDesktopNavigation] = useState(() => typeof window.matchMedia !== "function" || window.matchMedia("(min-width: 1025px)").matches);
  useEffect(() => {
    if (typeof window.matchMedia !== "function") return;
    const media = window.matchMedia("(min-width: 1025px)");
    const update = () => setDesktopNavigation(media.matches);
    media.addEventListener("change", update);
    return () => media.removeEventListener("change", update);
  }, []);
  const [groupChoices, setGroupChoices] = useState(() => readNavigationGroups());
  const [breadcrumbTarget, setBreadcrumbTarget] = useState<HTMLDivElement | null>(null);
  const topbarRef = useRef<HTMLElement>(null);
  useShellHeaderBottom(topbarRef);
  // The top navigation mode turns the sidebar into a menubar and moves backend status into a
  // status bar; the icon-rail collapse has no meaning there, so it is ignored (not forgotten).
  const topNav = useNavMode() === "top";
  const backendHost = new URL(backendBaseUrl).host;
  const access = useShellNavigationAccess(enabledFeatures);
  const visibleNavigation = filterAccessibleNavigation(navigation, access);

  useEffect(() => {
    if (navCollapsedChoice === null) window.localStorage.removeItem(sidebarCollapsedStorageKey);
    else window.localStorage.setItem(sidebarCollapsedStorageKey, String(navCollapsedChoice));
  }, [navCollapsedChoice]);

  useEffect(() => {
    if (navCollapsed) setNavQuery("");
  }, [navCollapsed]);

  useEffect(() => {
    writeNavigationGroups(groupChoices);
  }, [groupChoices]);

  useEffect(() => {
    const onAppearanceReset = () => { setNavCollapsedChoice(null); setGroupChoices({}); };
    window.addEventListener(appearanceResetEventName, onAppearanceReset);
    return () => window.removeEventListener(appearanceResetEventName, onAppearanceReset);
  }, []);

  function toggleNavCollapsed() {
    setNavCollapsedChoice(() => {
      const next = !navCollapsed;
      if (next) {
        // The search box is hidden while collapsed, so drop any active filter rather than
        // leaving the nav invisibly filtered.
        setNavQuery("");
      }
      return next;
    });
  }

  const childrenByParentId = new Map<string, StudioNavigationContribution[]>();
  for (const item of visibleNavigation) {
    if (!item.parentId) {
      continue;
    }

    const children = childrenByParentId.get(item.parentId) ?? [];
    children.push(item);
    childrenByParentId.set(item.parentId, children);
  }

  const query = navQuery.trim().toLowerCase();
  const topSearch = topNav && Boolean(query);
  const navigateFromMainNavigation = (destination: string) => {
    if (topNav) setNavQuery("");
    onNavigate(destination);
  };
  const matchesQuery = (item: StudioNavigationContribution) => item.label.toLowerCase().includes(query);
  // A parent stays visible when it matches directly or when any of its children match, so a filtered
  // child never becomes orphaned. Children are filtered independently in the render below.
  const itemVisible = (item: StudioNavigationContribution) =>
    !query || matchesQuery(item) || (childrenByParentId.get(item.id) ?? []).some(matchesQuery);

  const mainItems = getTopLevelNavigationItemsByPlacement(visibleNavigation, "main").filter(itemVisible);
  const groupedItems = navigationGroups.map(group => ({ ...group,
    items: getTopLevelNavigationItemsByPlacement(visibleNavigation, group.id).filter(itemVisible)
  })).filter(group => group.items.length > 0);
  const settingsGroups = getSettingsSectionGroups(visibleNavigation);
  const searchableSettingsItems = settingsGroups.flatMap(group => group.sections).filter(itemVisible);
  const showSettingsEntry = hasSettingsSections(settingsGroups) && (!query || "settings".includes(query));
  const settingsActive = isSettingsSurfacePath(path, navigation);
  const topSearchItems: StudioNavigationContribution[] = [
    ...visibleNavigation.filter(item => matchesQuery(item) && resolveNavigationPlacement(item, visibleNavigation)),
    ...(showSettingsEntry ? [{ id: "studio-settings", label: "Settings", path: "/settings", placement: "main" as const, icon: Settings }] : [])
  ].sort(compareNavigationItems);
  const hasNavResults = topSearch ? topSearchItems.length > 0
    : mainItems.length + groupedItems.reduce((count, group) => count + group.items.length, 0) + searchableSettingsItems.length + (showSettingsEntry ? 1 : 0) > 0;

  const branding = getStudioBranding();
  return (
    <div className={navCollapsed && !topNav ? "studio-shell sidebar-collapsed" : "studio-shell"}>
      <aside className="sidebar">
        <div className="sidebar-top">
          <a className="brand" href={qualifyStudioBackendPath("/")} onClick={event => { event.preventDefault(); navigateFromMainNavigation("/"); }}>
            <span className="brand-mark" aria-hidden="true">
              <img src={branding.logoUrl ?? elsaLogo} alt="" onError={event => { event.currentTarget.onerror = null; event.currentTarget.src = elsaLogo; }} />
            </span>
            <span className="nav-label">
              <strong>{branding.productName}</strong>
              <small>{branding.subtitle}</small>
            </span>
          </a>
          <StudioIconButton
            type="button"
            className="sidebar-collapse-toggle"
            aria-label={navCollapsed ? "Expand navigation" : "Collapse navigation"}
            aria-expanded={!navCollapsed}
            title={navCollapsed ? "Expand navigation" : "Collapse navigation"}
            onClick={toggleNavCollapsed}
          >
            {navCollapsed ? <PanelLeftOpen size={16} /> : <PanelLeftClose size={16} />}
          </StudioIconButton>
        </div>

        <label className="sidebar-search">
          <Search size={16} aria-hidden="true" />
          <input
            ref={searchInput}
            type="search"
            aria-label="Search Studio"
            placeholder="Search Studio"
            value={navQuery}
            onChange={event => {
              setNavQuery(event.target.value);
            }}
            onKeyDown={event => {
              if (event.key !== "Escape") return;
              if (navQuery && !topNav) {
                event.preventDefault();
                setNavQuery("");
              }
            }}
          />
        </label>

        {query && !hasNavResults && !topSearch ? (
          <p className="sidebar-search-empty" role="status">No destinations match "{navQuery.trim()}".</p>
        ) : null}

        {mainItems.length > 0 && !topSearch ? (
          <nav className="nav-section" aria-label="Main">
            {mainItems.map(item => (
              <NavItemGroup
                key={item.id}
                item={item}
                showViewLinks={Boolean(query)} childItems={childItemsFor(item, visibleNavigation, query, matchesQuery)}
                items={visibleNavigation}
                path={path}
                collapsed={navCollapsed}
                onNavigate={navigateFromMainNavigation}
              />
            ))}
          </nav>
        ) : null}

        {topSearch ? <NavigationSearch query={navQuery} path={path} searchInput={searchInput}>
          {!hasNavResults ? <p className="sidebar-search-empty" role="status">No destinations match "{navQuery.trim()}".</p> : null}
          {topSearchItems.map(item =>
            <NavItemGroup key={item.id} item={item} childItems={[]} items={visibleNavigation} path={path} collapsed={false} onNavigate={navigateFromMainNavigation} />)}
        </NavigationSearch> : groupedItems.map(group => (
          <NavigationGroup key={group.id} label={group.label} top={topNav} rail={navCollapsed && !topNav && desktopNavigation}
            path={path} query={query} open={groupChoices[group.id] !== false}
            active={group.items.some(item => isNavigationItemActive(item, path, visibleNavigation) || getChildNavigationItems(visibleNavigation, item).some(child => isNavigationItemActive(child, path, visibleNavigation)))}
            onToggle={open => setGroupChoices(current => ({ ...current, [group.id]: open }))}>
            {group.items.map(item => <NavItemGroup key={item.id} item={item}
              showViewLinks={Boolean(query)} childItems={childItemsFor(item, visibleNavigation, query, matchesQuery)} items={visibleNavigation}
              path={path} collapsed={navCollapsed} onNavigate={navigateFromMainNavigation} />)}
          </NavigationGroup>
        ))}

        <div className="sidebar-settings">
        {!topSearch && query && searchableSettingsItems.length > 0 ? (
          <nav className="nav-section" aria-label="Settings">
            <span className="nav-heading">Settings</span>
            {searchableSettingsItems.map(item => (
              <NavItemGroup
                key={item.id}
                item={item}
                showViewLinks={Boolean(query)} childItems={childItemsFor(item, visibleNavigation, query, matchesQuery)}
                items={visibleNavigation}
                path={path}
                collapsed={navCollapsed}
                onNavigate={navigateFromMainNavigation}
              />
            ))}
          </nav>
        ) : !topSearch && showSettingsEntry ? (
          <nav className="nav-section" aria-label="Settings">
            <a
              className={settingsActive ? "active" : ""}
              href={qualifyStudioBackendPath("/settings")}
              aria-current={settingsActive ? "page" : undefined}
              aria-label="Settings"
              title={navCollapsed ? "Settings" : undefined}
              onClick={event => {
                if (isStudioWorkspaceTabClick(event) && openStudioWorkspaceTab("/settings")) {
                  event.preventDefault();
                  return;
                }
                if (event.button !== 0 || event.metaKey || event.ctrlKey || event.shiftKey || event.altKey) return;
                event.preventDefault();
                navigateFromMainNavigation("/settings");
              }}
            >
              <span className="nav-icon-tile" style={{ "--nav-icon-color": navIconColors.themes } as NavIconTileStyle} aria-hidden="true">
                <Settings size={18} />
              </span>
              <span className="nav-label">Settings</span>
            </a>
          </nav>
        ) : null}

        </div>
        <div className="sidebar-footer" role="group" aria-label="Environment and account">
          {backendAction ?? <div className="sidebar-environment" role="group" aria-label={`Configured backend endpoint: ${backendHost}`} title="Configured backend endpoint; connectivity is not measured">
            <span className="sidebar-environment-icon" aria-hidden="true"><Server size={16} /></span>
            <span className="sidebar-environment-copy">
              <strong>Backend API</strong>
              <small>{backendHost}</small>
            </span>
          </div>}
          <div className="sidebar-account">{topNav ? null : accountAction}</div>
        </div>
      </aside>

      <div className="main-frame">
        <header ref={topbarRef} className="topbar">
          <div>
            <div ref={setBreadcrumbTarget} className="studio-shell-breadcrumb-outlet" />
            <span className="breadcrumb">Studio / {title}</span>
            <h1>{title}</h1>
          </div>
          <div className="topbar-actions">
            {notificationAction}
            {assistantAction}
            {branding.showHelpLink ? <a href={branding.helpUrl ?? "https://github.com/elsa-workflows/elsa-foundation"} aria-label={branding.helpUrl ? "Help" : "GitHub"}>
              {branding.helpUrl ? <CircleHelp size={18} /> : <Github size={18} />}
            </a> : null}
            {branding.showPrivacyLink ? <a href={branding.privacyUrl ?? "https://docs.elsaworkflows.io"} aria-label={branding.privacyUrl ? "Privacy" : "Documentation"}>
              {branding.privacyUrl ? <Shield size={18} /> : <ExternalLink size={18} />}
            </a> : null}
            {themeAction}
            {accountAction}
          </div>
        </header>
        {tabStrip}
        <main className="content" ref={contentRef}>
          <StudioShellBreadcrumbTarget.Provider value={breadcrumbTarget}>{children}</StudioShellBreadcrumbTarget.Provider>
        </main>
      </div>
      {panels.length > 0 ? <BottomPanel panels={panels} /> : null}
      {toastHost}
      {topNav ? (
        <footer className="studio-statusbar" aria-label="Environment status">
          {backendAction ?? <span title="Configured backend endpoint; connectivity is not measured"><span className="sidebar-status-dot" aria-hidden="true" />Backend API · {backendHost}</span>}
          <span>Studio / {title}</span>
        </footer>
      ) : null}
    </div>
  );
}

function registerBuiltInContributions(api: ElsaStudioModuleApi) {
  registerBuiltInPropertyEditors(api);
  registerHome(api);
}

function BottomPanel({ panels }: { panels: StudioPanelContribution[] }) {
  const panelRef = useRef<HTMLElement>(null);
  const panelHeight = useShellBottomInset(panelRef);
  const initialMaximized = getInitialBoolean(bottomPanelMaximizedStorageKey, false);
  const [height, setHeight] = useState(getInitialBottomPanelHeight);
  const [activePanelId, setActivePanelId] = useState(getInitialActiveBottomPanelId);
  const [collapsed, setCollapsed] = useState(() => !initialMaximized && getInitialBoolean(bottomPanelCollapsedStorageKey, true));
  const [maximized, setMaximized] = useState(() => initialMaximized);
  const activePanel = panels.find(panel => panel.id === activePanelId) ?? panels[0];
  // `activePanel` is `panels.find(...) ?? panels[0]`, so it is always a member of `panels`.
  const activePanelIndex = panels.indexOf(activePanel);
  const ActivePanelComponent = activePanel.component;
  const tabsBaseId = useId();

  useEffect(() => {
    if (activePanelId && !panels.some(panel => panel.id === activePanelId)) {
      setActivePanelId("");
    }
  }, [activePanelId, panels]);

  useEffect(() => {
    if (height === null || height === defaultBottomPanelHeight) window.localStorage.removeItem(bottomPanelHeightStorageKey);
    else window.localStorage.setItem(bottomPanelHeightStorageKey, String(height));
  }, [height]);

  useEffect(() => {
    if (activePanelId && activePanel?.id) {
      window.localStorage.setItem(activeBottomPanelStorageKey, activePanel.id);
    } else window.localStorage.removeItem(activeBottomPanelStorageKey);
  }, [activePanelId, activePanel?.id]);

  useEffect(() => {
    if (collapsed) window.localStorage.removeItem(bottomPanelCollapsedStorageKey);
    else window.localStorage.setItem(bottomPanelCollapsedStorageKey, "false");
  }, [collapsed]);

  useEffect(() => {
    if (maximized) window.localStorage.setItem(bottomPanelMaximizedStorageKey, "true");
    else window.localStorage.removeItem(bottomPanelMaximizedStorageKey);
  }, [maximized]);

  useEffect(() => {
    const onAppearanceReset = () => {
      setCollapsed(true);
      setMaximized(false);
      setHeight(null);
      setActivePanelId("");
    };
    window.addEventListener(appearanceResetEventName, onAppearanceReset);
    return () => window.removeEventListener(appearanceResetEventName, onAppearanceReset);
  }, []);

  useEffect(() => {
    document.body.classList.toggle("bottom-panel-maximized", maximized);
    return () => document.body.classList.remove("bottom-panel-maximized");
  }, [maximized]);

  useEffect(() => {
    if (!maximized) {
      return;
    }

    const handleKeyDown = (event: KeyboardEvent) => {
      if (event.key === "Escape") {
        setMaximized(false);
      }
    };

    window.addEventListener("keydown", handleKeyDown);
    return () => window.removeEventListener("keydown", handleKeyDown);
  }, [maximized]);

  useEffect(() => {
    if (maximized) {
      return;
    }

    const handleResize = () => setHeight(current => current === null ? null : clampBottomPanelHeight(current));
    window.addEventListener("resize", handleResize);
    return () => window.removeEventListener("resize", handleResize);
  }, [maximized]);

  function startResize(event: React.PointerEvent<HTMLDivElement>) {
    event.preventDefault();
    setCollapsed(false);
    setMaximized(false);

    const startY = event.clientY;
    const startHeight = panelHeight ?? height ?? defaultBottomPanelHeight;

    document.body.classList.add("bottom-panel-resizing");

    const handlePointerMove = (moveEvent: PointerEvent) => {
      setHeight(clampBottomPanelHeight(startHeight + startY - moveEvent.clientY));
    };

    const stopResize = () => {
      document.body.classList.remove("bottom-panel-resizing");
      window.removeEventListener("pointermove", handlePointerMove);
      window.removeEventListener("pointerup", stopResize);
      window.removeEventListener("pointercancel", stopResize);
    };

    window.addEventListener("pointermove", handlePointerMove);
    window.addEventListener("pointerup", stopResize);
    window.addEventListener("pointercancel", stopResize);
  }

  function handleResizeKeyDown(event: React.KeyboardEvent<HTMLDivElement>) {
    const currentHeight = panelHeight ?? height ?? defaultBottomPanelHeight;
    if (event.key === "ArrowUp") {
      event.preventDefault();
      setCollapsed(false);
      setHeight(current => clampBottomPanelHeight((current ?? currentHeight) + 16));
    } else if (event.key === "ArrowDown") {
      event.preventDefault();
      setHeight(current => clampBottomPanelHeight((current ?? currentHeight) - 16));
    } else if (event.key === "Home") {
      event.preventDefault();
      setHeight(minBottomPanelHeight);
    } else if (event.key === "End") {
      event.preventDefault();
      setHeight(clampBottomPanelHeight(maxBottomPanelHeight));
    }
  }

  function toggleCollapsed() {
    setCollapsed(current => {
      const next = !current;
      if (next) {
        setMaximized(false);
      }
      return next;
    });
  }

  function toggleMaximized() {
    setMaximized(current => {
      const next = !current;
      if (next) {
        setCollapsed(false);
      }
      return next;
    });
  }

  return (
    <section
      ref={panelRef}
      className={`bottom-panel ${collapsed ? "collapsed" : ""} ${maximized ? "maximized" : ""}`}
      style={height === null ? undefined : { "--bottom-panel-height": `${height}px` } as React.CSSProperties}
      aria-label="Bottom panel"
    >
      {!collapsed && !maximized ? (
        <div
          className="bottom-panel-resize-handle"
          role="separator"
          aria-label="Resize bottom panel"
          aria-orientation="horizontal"
          aria-valuemin={minBottomPanelHeight}
          aria-valuemax={getMaxBottomPanelHeight()}
          aria-valuenow={panelHeight ?? height ?? defaultBottomPanelHeight}
          tabIndex={0}
          onPointerDown={startResize}
          onKeyDown={handleResizeKeyDown}
        />
      ) : null}
      <div className="bottom-panel-tabs">
        <StudioTabs
          className="bottom-panel-tab-list"
          ariaLabel="Bottom panels"
          baseId={tabsBaseId}
          compact
          tabs={panels.map(panel => ({ id: panel.id, label: panel.title }))}
          activeTab={activePanel.id}
          onSelect={id => {
            setActivePanelId(id);
            setCollapsed(false);
          }}
        />
        <div className="bottom-panel-actions" aria-label="Bottom panel controls">
          <StudioIconButton
            type="button"
            className="bottom-panel-action-button"
            aria-label={collapsed ? "Expand bottom panel" : "Collapse bottom panel"}
            title={collapsed ? "Expand" : "Collapse"}
            onClick={toggleCollapsed}
          >
            {collapsed ? <ChevronUp size={15} /> : <ChevronDown size={15} />}
          </StudioIconButton>
          <StudioIconButton
            type="button"
            className="bottom-panel-action-button"
            aria-label={maximized ? "Restore bottom panel" : "Maximize bottom panel"}
            title={maximized ? "Restore" : "Maximize"}
            onClick={toggleMaximized}
          >
            {maximized ? <Minimize2 size={15} /> : <Maximize2 size={15} />}
          </StudioIconButton>
        </div>
      </div>
      {panels.map((panel, index) => panel.id === activePanel.id ? null : (
        <StudioTabPanel key={panel.id} baseId={tabsBaseId} index={index} hidden>{null}</StudioTabPanel>
      ))}
      <div
        className="bottom-panel-content"
        role="tabpanel"
        id={tabElementIds(tabsBaseId, activePanelIndex).panelId}
        aria-labelledby={tabElementIds(tabsBaseId, activePanelIndex).tabId}
        // When collapsed the content is visually hidden; `inert` also removes it from the tab order and
        // the accessibility tree so keyboard/AT users don't land on off-screen controls (React 19).
        inert={collapsed}
      >
        <ActivePanelComponent />
      </div>
    </section>
  );
}

export function Diagnostics({
  api,
  navigation,
  onNavigate
}: {
  api: ElsaStudioModuleApi;
  navigation: StudioNavigationContribution[];
  onNavigate: (path: string) => void;
}) {
  const widgets = api.diagnosticsWidgets.list().sort(compareOrderedContributions);
  const destinations = getDiagnosticDestinations(navigation);

  return (
    <section className="studio-page diagnostics-view">
      <section className="diagnostics-index" aria-labelledby="diagnostics-index-heading">
        <StudioPageHeader headingLevel={2} title="Diagnostic tasks" titleId="diagnostics-index-heading"
          description="Choose a tool for the task you need to complete." />
        {destinations.length === 0 ? (
          <p className="diagnostics-index-empty" role="status">No diagnostic tool links are available to you in this app.</p>
        ) : (
          <ul className="diagnostics-task-list">
            {destinations.map(destination => (
              <li key={destination.id}>
                <a
                  className="diagnostics-task-link"
                  href={qualifyStudioBackendPath(destination.path)}
                  onClick={event => {
                    if (event.defaultPrevented) return;
                    if (isStudioWorkspaceTabClick(event) && openStudioWorkspaceTab(destination.path)) {
                      event.preventDefault();
                      return;
                    }
                    if (event.button !== 0 || event.metaKey || event.ctrlKey || event.shiftKey || event.altKey) return;
                    event.preventDefault();
                    onNavigate(destination.path);
                  }}
                >
                  <DiagnosticPreview kind={getDiagnosticPreviewKind(destination)} />
                  <span className="diagnostics-task-content">
                    <span className="diagnostics-task-title">{destination.label}</span>
                    <span className="diagnostics-task-description">{describeDiagnosticDestination(destination)}</span>
                    <span className="diagnostics-task-action">
                      Open tool
                      <ChevronRight size={15} aria-hidden="true" />
                    </span>
                  </span>
                </a>
              </li>
            ))}
          </ul>
        )}
      </section>

      <section className="diagnostics-widgets" aria-labelledby="diagnostics-widgets-heading">
        <header className="diagnostics-section-heading">
          <h2 id="diagnostics-widgets-heading">Diagnostics widgets</h2>
          <p>Runtime and operational widgets contributed through the Studio SDK.</p>
        </header>
        <div className="widget-grid">
          {widgets.length === 0 ? (
            <div className="empty-state">
              <FileText size={22} />
              <span>No diagnostics widgets are registered.</span>
            </div>
          ) : null}
          {widgets.map(widget => (
            <DiagnosticsWidgetHost widget={widget} key={widget.id} />
          ))}
        </div>
      </section>
    </section>
  );
}

function getDiagnosticDestinations(navigation: StudioNavigationContribution[]) {
  const navigationById = new Map(navigation.map(item => [item.id, item]));
  const diagnosticsRegistered = navigationById.has("diagnostics");

  function isDiagnosticsDescendant(item: StudioNavigationContribution) {
    if (!diagnosticsRegistered) return false;

    const visited = new Set([item.id]);
    let parentId = item.parentId;
    while (parentId) {
      if (parentId === "diagnostics") return true;
      if (visited.has(parentId)) return false;
      visited.add(parentId);
      parentId = navigationById.get(parentId)?.parentId;
    }
    return false;
  }

  return navigation.filter(item => {
    if (item.id === "diagnostics" || item.path === "/diagnostics") return false;
    const isRuntimeEvidenceSettings = item.id === "workflows-runtime-diagnostics" && item.path === "/workflows/runtime-diagnostics";
    return isRuntimeEvidenceSettings || isDiagnosticsDescendant(item);
  });
}

function describeDiagnosticDestination(item: StudioNavigationContribution) {
  if (item.id === "open-telemetry" && item.path === "/diagnostics/open-telemetry") {
    return "Inspect distributed traces. Metrics and OpenTelemetry Logs are not available in this experience.";
  }
  if (item.id === "structured-logs" && item.path === "/diagnostics/structured-logs") {
    return "Inspect application logs and follow the live structured log stream.";
  }
  if (item.id === "console" && item.path === "/diagnostics/console") {
    return "Inspect live console output.";
  }
  if (item.id === "workflows-runtime-diagnostics" && item.path === "/workflows/runtime-diagnostics") {
    return "Review runtime evidence capture policy settings.";
  }
  return "Open this destination.";
}

type DiagnosticPreviewKind = "telemetry" | "logs" | "console" | "runtime-evidence" | "generic";

function getDiagnosticPreviewKind(item: StudioNavigationContribution): DiagnosticPreviewKind {
  if (item.id === "open-telemetry" && item.path === "/diagnostics/open-telemetry") return "telemetry";
  if (item.id === "structured-logs" && item.path === "/diagnostics/structured-logs") return "logs";
  if (item.id === "console" && item.path === "/diagnostics/console") return "console";
  if (item.id === "workflows-runtime-diagnostics" && item.path === "/workflows/runtime-diagnostics") return "runtime-evidence";
  return "generic";
}

function DiagnosticPreview({ kind }: { kind: DiagnosticPreviewKind }) {
  return (
    <span className="diagnostics-task-preview" data-preview={kind} aria-hidden="true">
      <svg viewBox="0 0 320 144" focusable="false">
        <rect className="diagnostics-preview-canvas" width="320" height="144" rx="8" />
        <rect className="diagnostics-preview-toolbar" width="320" height="28" rx="8" />
        <path className="diagnostics-preview-toolbar-edge" d="M0 27.5h320" />
        <circle className="diagnostics-preview-dot" cx="14" cy="14" r="3" />
        <circle className="diagnostics-preview-dot" cx="25" cy="14" r="3" />
        <circle className="diagnostics-preview-dot" cx="36" cy="14" r="3" />
        {kind === "telemetry" ? (
          <>
            <rect className="diagnostics-preview-panel" x="14" y="40" width="181" height="88" rx="6" />
            <path className="diagnostics-preview-grid-line" d="M27 63h155M27 84h155M27 105h155" />
            <path className="diagnostics-preview-accent-line" d="m28 96 24-19 22 9 23-26 20 18 24-9 22 12 20-21" />
            <circle className="diagnostics-preview-accent" cx="97" cy="60" r="3" />
            <rect className="diagnostics-preview-panel" x="207" y="40" width="99" height="39" rx="6" />
            <rect className="diagnostics-preview-muted" x="219" y="51" width="34" height="5" rx="2.5" />
            <rect className="diagnostics-preview-accent" x="219" y="63" width="55" height="7" rx="3.5" />
            <rect className="diagnostics-preview-panel" x="207" y="87" width="99" height="41" rx="6" />
            <rect className="diagnostics-preview-muted" x="219" y="98" width="46" height="5" rx="2.5" />
            <rect className="diagnostics-preview-soft" x="219" y="110" width="71" height="7" rx="3.5" />
          </>
        ) : null}
        {kind === "logs" ? (
          <>
            <rect className="diagnostics-preview-panel" x="14" y="40" width="292" height="88" rx="6" />
            <rect className="diagnostics-preview-accent" x="26" y="52" width="34" height="8" rx="4" />
            <rect className="diagnostics-preview-muted" x="67" y="54" width="54" height="4" rx="2" />
            <rect className="diagnostics-preview-muted" x="132" y="54" width="149" height="4" rx="2" />
            <rect className="diagnostics-preview-soft" x="26" y="70" width="34" height="8" rx="4" />
            <rect className="diagnostics-preview-muted" x="67" y="72" width="42" height="4" rx="2" />
            <rect className="diagnostics-preview-muted" x="120" y="72" width="161" height="4" rx="2" />
            <rect className="diagnostics-preview-positive" x="26" y="88" width="34" height="8" rx="4" />
            <rect className="diagnostics-preview-muted" x="67" y="90" width="49" height="4" rx="2" />
            <rect className="diagnostics-preview-muted" x="127" y="90" width="154" height="4" rx="2" />
            <rect className="diagnostics-preview-muted" x="26" y="108" width="34" height="8" rx="4" />
            <rect className="diagnostics-preview-muted" x="67" y="110" width="59" height="4" rx="2" />
            <rect className="diagnostics-preview-muted" x="137" y="110" width="144" height="4" rx="2" />
          </>
        ) : null}
        {kind === "console" ? (
          <>
            <rect className="diagnostics-preview-panel" x="14" y="40" width="292" height="88" rx="6" />
            <text className="diagnostics-preview-prompt" x="27" y="63">$</text>
            <rect className="diagnostics-preview-accent" x="43" y="55" width="102" height="6" rx="3" />
            <rect className="diagnostics-preview-muted" x="27" y="72" width="169" height="5" rx="2.5" />
            <rect className="diagnostics-preview-muted" x="27" y="83" width="221" height="5" rx="2.5" />
            <text className="diagnostics-preview-prompt" x="27" y="108">$</text>
            <rect className="diagnostics-preview-accent" x="43" y="100" width="126" height="6" rx="3" />
            <rect className="diagnostics-preview-muted" x="27" y="116" width="193" height="5" rx="2.5" />
          </>
        ) : null}
        {kind === "runtime-evidence" ? (
          <>
            <rect className="diagnostics-preview-panel" x="14" y="40" width="292" height="88" rx="6" />
            <path className="diagnostics-preview-accent-line" d="M53 59 74 67v18c0 12-9 20-21 25-12-5-21-13-21-25V67z" />
            <path className="diagnostics-preview-check" d="m43 82 7 7 13-15" />
            <rect className="diagnostics-preview-muted" x="91" y="56" width="94" height="5" rx="2.5" />
            <rect className="diagnostics-preview-accent" x="91" y="67" width="153" height="7" rx="3.5" />
            <rect className="diagnostics-preview-muted" x="91" y="84" width="119" height="5" rx="2.5" />
            <rect className="diagnostics-preview-soft" x="91" y="95" width="185" height="7" rx="3.5" />
            <rect className="diagnostics-preview-muted" x="91" y="112" width="82" height="5" rx="2.5" />
          </>
        ) : null}
        {kind === "generic" ? (
          <>
            <rect className="diagnostics-preview-panel" x="14" y="40" width="184" height="88" rx="6" />
            <rect className="diagnostics-preview-muted" x="27" y="52" width="72" height="5" rx="2.5" />
            <rect className="diagnostics-preview-accent" x="27" y="65" width="88" height="7" rx="3.5" />
            <rect className="diagnostics-preview-soft" x="27" y="81" width="157" height="7" rx="3.5" />
            <rect className="diagnostics-preview-muted" x="27" y="97" width="141" height="5" rx="2.5" />
            <rect className="diagnostics-preview-muted" x="27" y="110" width="113" height="5" rx="2.5" />
            <rect className="diagnostics-preview-panel" x="210" y="40" width="96" height="88" rx="6" />
            <circle className="diagnostics-preview-soft" cx="258" cy="77" r="23" />
            <path className="diagnostics-preview-accent-line" d="M246 77h24m-12-12v24" />
            <rect className="diagnostics-preview-muted" x="229" y="111" width="58" height="5" rx="2.5" />
          </>
        ) : null}
      </svg>
    </span>
  );
}

function DiagnosticsWidgetHost({ widget }: { widget: StudioDiagnosticsWidgetContribution }) {
  const [state, setState] = useState<StudioDiagnosticsWidgetState>({ status: widget.load || widget.subscribe ? "loading" : "idle" });
  const Widget = widget.component as React.ComponentType<StudioDiagnosticsWidgetProps>;

  useEffect(() => {
    let disposed = false;
    let cleanup: void | (() => void);

    async function loadSnapshot() {
      if (!widget.load) {
        return;
      }

      try {
        setState(current => ({ ...current, status: "loading", error: undefined }));
        const snapshot = await widget.load();
        if (!disposed) {
          setState({ status: "ready", snapshot });
        }
      } catch (e) {
        if (!disposed) {
          setState({ status: "error", error: getHealthErrorMessage(e) });
        }
      }
    }

    void loadSnapshot();

    if (widget.subscribe) {
      try {
        setState(current => ({ ...current, status: "streaming", error: undefined }));
        cleanup = widget.subscribe(snapshot => {
          if (!disposed) {
            setState({ status: "streaming", snapshot });
          }
        });
      } catch (e) {
        setState({ status: "error", error: getHealthErrorMessage(e) });
      }
    }

    return () => {
      disposed = true;
      if (typeof cleanup === "function") {
        cleanup();
      }
    };
  }, [widget]);

  return (
    <DiagnosticsWidgetBoundary title={widget.title}>
      <Widget state={state} />
    </DiagnosticsWidgetBoundary>
  );
}

class DiagnosticsWidgetBoundary extends React.Component<DiagnosticsWidgetBoundaryProps, DiagnosticsWidgetBoundaryState> {
  state: DiagnosticsWidgetBoundaryState = { error: null };

  static getDerivedStateFromError(error: unknown): DiagnosticsWidgetBoundaryState {
    return { error: getHealthErrorMessage(error) };
  }

  render() {
    if (this.state.error) {
      return (
        <div className="error-state">
          <strong>{this.props.title}</strong>
          <span>{this.state.error}</span>
        </div>
      );
    }

    return this.props.children;
  }
}

function ModuleDiagnostics({ api }: { api: ElsaStudioModuleApi }) {
  return (
    <section>
      <div className="section-header">
        <div>
          <h2>Module load status</h2>
          <p>Server-discovered module activation diagnostics for administration.</p>
        </div>
      </div>
      <div className="diagnostics-list">
        {api.diagnostics.list().map((diagnostic, index) => (
          <div className="diagnostic-row" key={`${diagnostic.moduleId}-${diagnostic.status}-${index}`}>
            <strong>{diagnostic.moduleId}</strong>
            <span data-status={diagnostic.status}>{diagnostic.status}</span>
            <p>{diagnostic.reason}</p>
          </div>
        ))}
      </div>
    </section>
  );
}

function compareOrderedContributions(a: { id: string; title?: string; order?: number }, b: { id: string; title?: string; order?: number }) {
  const orderComparison = (a.order ?? 500) - (b.order ?? 500);
  if (orderComparison !== 0) {
    return orderComparison;
  }

  return (a.title ?? a.id).localeCompare(b.title ?? b.id) || a.id.localeCompare(b.id);
}

function childItemsFor(
  item: StudioNavigationContribution,
  navigation: StudioNavigationContribution[],
  query: string,
  matchesQuery: (item: StudioNavigationContribution) => boolean
) {
  return getChildNavigationItems(navigation, item)
    .filter(child => !query || matchesQuery(item) || matchesQuery(child));
}

function NavItemGroup({
  item,
  childItems,
  items,
  path,
  collapsed,
  showViewLinks = false,
  onNavigate
}: {
  item: StudioNavigationContribution;
  childItems: StudioNavigationContribution[];
  showViewLinks?: boolean;
  items: readonly StudioNavigationContribution[];
  path: string;
  collapsed: boolean;
  onNavigate: (path: string) => void;
}) {
  const hasActiveChild = childItems.some(child => isNavigationItemActive(child, path, items));
  const itemActive = isNavigationItemActive(item, path, items) || (item.childDisplay === "views" && hasActiveChild);
  return (
    <div className="nav-item-group">
      <a
        className={[itemActive ? "active" : "", hasActiveChild ? "has-active-child" : ""].filter(Boolean).join(" ")}
        href={qualifyStudioBackendPath(item.path)}
        aria-current={itemActive ? "page" : undefined}
        aria-label={item.label}
        title={collapsed ? item.label : undefined}
        onClick={event => {
          if (isStudioWorkspaceTabClick(event) && openStudioWorkspaceTab(item.path)) {
            event.preventDefault();
            return;
          }
          if (event.button !== 0 || event.metaKey || event.ctrlKey || event.shiftKey || event.altKey) return;
          event.preventDefault();
          onNavigate(item.path);
        }}
      >
        <NavIconTile item={item} />
        <span className="nav-label">{item.label}</span>
      </a>
      {childItems.length > 0 && (item.childDisplay !== "views" || showViewLinks) ? (
        <div className="nav-children">
          {childItems.map(child => {
            const childActive = isNavigationItemActive(child, path, items);
            return (
              <a
                key={child.id}
                className={childActive ? "active nav-child" : "nav-child"}
                href={qualifyStudioBackendPath(child.path)}
                aria-current={childActive ? "page" : undefined}
                onClick={event => {
                  if (isStudioWorkspaceTabClick(event) && openStudioWorkspaceTab(child.path)) {
                    event.preventDefault();
                    return;
                  }
                  if (event.button !== 0 || event.metaKey || event.ctrlKey || event.shiftKey || event.altKey) return;
                  event.preventDefault();
                  onNavigate(child.path);
                }}
              >
                {child.label}
              </a>
            );
          })}
        </div>
      ) : null}
    </div>
  );
}

function NavIcon({ id, icon: Icon }: Pick<StudioNavigationContribution, "id" | "icon">) {
  // A contribution that names its own icon wins; the id-substring matches below are the host's defaults.
  if (Icon) {
    return <Icon size={18} />;
  }
  if (id === "library") return <Blocks size={18} />;

  if (id === "home" || id.includes("dashboard")) {
    return <House size={18} />;
  }

  if (id.includes("weather")) {
    return <Activity size={18} />;
  }

  if (id.includes("diagnostics")) {
    return <FileText size={18} />;
  }

  if (id.includes("run") || id.includes("instance")) {
    return <PlayCircle size={18} />;
  }

  if (id.includes("task")) {
    return <ListChecks size={18} />;
  }

  if (id === "workflows-executables") {
    return <PackageCheck size={18} />;
  }

  if (id === "workflows-activity-definitions") {
    return <Blocks size={18} />;
  }

  if (id === "workflows-activity-availability") {
    return <SlidersHorizontal size={18} />;
  }

  if (id.includes("workflow")) {
    return <GitBranch size={18} />;
  }

  if (id.includes("theme") || id.includes("appearance")) {
    return <Paintbrush size={18} />;
  }

  if (id.includes("modules")) {
    return <PackageSearch size={18} />;
  }

  if (id.includes("feeds")) {
    return <PackagePlus size={18} />;
  }

  return <Gauge size={18} />;
}

function NavIconTile({ item }: { item: StudioNavigationContribution }) {
  return (
    <span
      className="nav-icon-tile"
      style={{ "--nav-icon-color": item.iconColor ?? getDefaultNavIconColor(item.id) } as NavIconTileStyle}
      aria-hidden="true"
    >
      <NavIcon id={item.id} icon={item.icon} />
    </span>
  );
}

function getDefaultNavIconColor(id: string) {
  if (id.includes("dashboard") || id === "home") return navIconColors.dashboard;
  if (id.includes("weather")) return navIconColors.weather;
  if (id.includes("diagnostics")) return navIconColors.diagnostics;
  if (id.includes("modules")) return navIconColors.modules;
  if (id.includes("theme")) return navIconColors.themes;
  if (id.includes("feeds")) return navIconColors.feeds;
  return "var(--studio-accent)";
}

export { isDashboardPath, isExactSegmentPrefix, isNavigationItemActive } from "./navigation/active";

export function getStudioNavigation(
  moduleNavigation: StudioNavigationContribution[],
  options: { includeThemeBuilder?: boolean; hasDiagnosticWidgets?: boolean; access?: NavigationAccess } = {}
) {
  const hostNavigation = [
    appearanceNavigation,
    ...(options.includeThemeBuilder ? [themeBuilderNavigation] : []),
    ...builtInNavigation,
    ...(moduleNavigation.some(item => item.parentId === "library") ? [{ id: "library", label: "Library", path: "/library", placement: "build" as const, childDisplay: "links" as const, order: 35 }] : [])
  ];
  const navigation = [...hostNavigation, ...moduleNavigation]
    .filter((item, index, items) => items.findIndex(candidate => candidate.id === item.id) === index)
    .sort(compareNavigationItems);
  if (options.hasDiagnosticWidgets || getDiagnosticDestinations(filterAccessibleNavigation(navigation, options.access)).length > 0) {
    return navigation;
  }
  return navigation.filter(item => item.id !== "diagnostics");
}

function renderHostSettingsSection(
  section: StudioNavigationContribution,
  api: ElsaStudioModuleApi,
  routes: Array<{ path: string; component: React.ComponentType<{ navigate: (path: string) => void }>; availability: StudioContributionAvailability }>,
  navigate: (path: string) => void,
  themeBuilderEnabled: boolean
) {
  const route = findRouteForPath(routes, section.path);
  if (route && route.availability.state !== "available") {
    return <div className="empty-state" role="status">{route.availability.reason ?? "This route is unavailable."}</div>;
  }
  if (section.id === "modules" || section.path === "/modules") {
    return <ModuleManagementPage api={api} />;
  }
  if ((section.id === "theme-builder" || section.path === "/theme-builder") && themeBuilderEnabled) {
    return <ThemeBuilderPage api={api} />;
  }
  if (section.id === "package-feeds" || section.path === "/package-feeds") {
    return <PackageFeedsPage api={api} />;
  }
  if (route?.component) {
    const Component = route.component;
    return <Component navigate={navigate} />;
  }
  return null;
}

export function getNavigationSection(item: Pick<StudioNavigationContribution, "id" | "path" | "section">): NavigationSection {
  return resolveNavigationSection(item);
}

export function getNavigationPlacementForItem(item: Pick<StudioNavigationContribution, "id" | "path" | "section" | "placement">): StudioNavigationPlacement | undefined {
  return getNavigationPlacement(item);
}

export function getTopLevelNavigationItems(navigation: StudioNavigationContribution[], section: NavigationSection) {
  return resolveTopLevelNavigationItems(navigation, section);
}

function currentRelativeLocation() {
  return `${window.location.pathname}${window.location.search}${window.location.hash}`;
}

function resolveRuntimeBaseUrl(value: string | undefined, fallbackBaseUrl: string) {
  return value ? new URL(value, fallbackBaseUrl).toString() : fallbackBaseUrl;
}

function getMaxBottomPanelHeight() {
  if (typeof window === "undefined") {
    return maxBottomPanelHeight;
  }

  return Math.max(minBottomPanelHeight, Math.min(maxBottomPanelHeight, window.innerHeight - minWorkspaceHeight));
}

function clampBottomPanelHeight(value: unknown) {
  const number = Number(value);
  if (!Number.isFinite(number)) {
    return defaultBottomPanelHeight;
  }

  return Math.min(getMaxBottomPanelHeight(), Math.max(minBottomPanelHeight, Math.round(number)));
}

function getInitialBottomPanelHeight() {
  if (typeof window === "undefined") return null;
  const savedHeight = window.localStorage.getItem(bottomPanelHeightStorageKey);
  return savedHeight === null ? null : clampBottomPanelHeight(savedHeight);
}

function getInitialActiveBottomPanelId() {
  if (typeof window === "undefined") {
    return "";
  }

  return window.localStorage.getItem(activeBottomPanelStorageKey) ?? "";
}

function getInitialBoolean(storageKey: string, fallback: boolean) {
  if (typeof window === "undefined") {
    return fallback;
  }

  const value = window.localStorage.getItem(storageKey);
  return value === null ? fallback : value === "true";
}

export function App() {
  useEffect(() => {
    const branding = getStudioBranding();
    document.title = branding.productName;
    if (branding.faviconUrl) {
      const icon = document.querySelector<HTMLLinkElement>('link[rel="icon"]') ?? document.createElement("link");
      icon.rel = "icon";
      icon.href = branding.faviconUrl;
      document.head.append(icon);
    }
  }, []);
  // Create the auth manager once per shell instance: null means no provider is configured, so the shell
  // boots anonymously (no login, no bearer token). When configured, the same manager instance backs both
  // the session provider (via StudioAuthBoundary) and the authenticated HTTP client passed to AppContent.
  // The identity endpoints (`/_elsa/identity/*`) live on the backend, not the Studio host, so the manager
  // must resolve them against the backend base URL — using the Studio origin makes bootstrap hit the SPA
  // fallback (index.html) and the login flow stalls at "Signing in…".
  const authManager = useMemo(() => {
    const config = getStudioRuntimeConfig();
    const backendBaseUrl = resolveRuntimeBaseUrl(config.backendBaseUrl, window.location.origin);
    return createStudioAuthManager(config, backendBaseUrl);
  }, []);

  // AuthProvider is mounted outermost so the login/redirect gate wraps the entire shell — including theming,
  // data fetching, and dialogs — and so an unauthenticated session never renders backend-bound UI.
  return (
    <StudioAuthBoundary manager={authManager}>
      <StableHostApplication authManager={authManager} />
    </StudioAuthBoundary>
  );
}

function StableHostApplication({authManager}:{authManager:AuthProviderManager|null}) {
  const {session} = useAuthContext();
  const scope = JSON.stringify([session.status,session.subject,session.tenantId]);
  const initial = useRef(scope);
  useEffect(() => {if (initial.current !== scope) window.location.reload();},[scope]);
  if (initial.current !== scope) return <p role="status">Your Studio identity changed. Reloading connections…</p>;
  return <QueryProvider><BackendApplication authManager={authManager} /><DialogHost /></QueryProvider>;
}

function BackendApplication({authManager}:{authManager:AuthProviderManager|null}) {
 const hostAuth=useAuthContext();
 const [hostContext]=useState(()=>createStudioEndpointContext(window.location.origin,authManager));
 const manifestQuery=useStudioManifest(hostContext.http);
 const [boot,setBoot]=useState<{modules:StudioLoadedModule[];connection:StudioConnectionController;manifest:StudioModulesResponse}|null>(null);
 const [error,setError]=useState<string|null>(null);
 const [resetPending,setResetPending]=useState(false);
 const [hostIdentity]=useState(hostAuth.session);
 useEffect(()=>{
  if(!manifestQuery.data)return;
  let owned:typeof boot=null;
  const abort=new AbortController();
  const configuration=getStudioRuntimeConfig();
  void initializeStudioModules(manifestQuery.data.modules,{host:hostContext,identity:hostIdentity,dialogs,authManager,configuration:configuration as Readonly<Record<string,unknown>>,signal:abort.signal},manifestQuery.data)
   .then(result=>{
    if(abort.signal.aborted){for(const {instance} of [...result.instances].reverse())disposeStudioModuleInstance(instance);return;}
    const connection=result.instances.find(item=>item.instance.connection)?.instance.connection
     ?? new ConfiguredBackendConnection(hostContext,hostIdentity,authManager,resolveRuntimeBaseUrl(configuration.backendBaseUrl,window.location.origin),configuration.backendId);
    owned={modules:result.instances,connection,manifest:{...manifestQuery.data!,diagnostics:[...manifestQuery.data!.diagnostics,...result.diagnostics]}};
    setBoot(owned);
   }).catch(e=>{if(!abort.signal.aborted)setError(e instanceof Error?e.message:String(e));});
  return ()=>{
   abort.abort();
   if(owned){
    if(!owned.modules.some(item=>item.instance.connection===owned!.connection))owned.connection.dispose?.();
    for(const {instance} of [...owned.modules].reverse())disposeStudioModuleInstance(instance);
   }
  };
 },[manifestQuery.data,hostContext,hostIdentity,authManager]);
 useEffect(()=>{
  const reset=watchStudioModuleChanges({canReload:()=>!boot?.connection.getSnapshot().active?.pendingWrites,resetDocument:path=>window.location.assign(path),onPending:()=>setResetPending(true)});
  return ()=>reset.dispose();
 },[boot]);
 function reloadAfterDraft() {
   const origin = currentRelativeLocation();
   if (boot?.connection.getSnapshot().active?.pendingWrites) return;
   settleStudioNavigationReview(reviewStudioNavigation(origin, "/"), allowed => {
     if (allowed && currentRelativeLocation() === origin && !boot?.connection.getSnapshot().active?.pendingWrites) window.location.assign("/");
   });
 }

 const startupError = error ?? (manifestQuery.isError ? String(manifestQuery.error) : null);
 return <>
   {resetPending ? <StudioAlert tone="info">
     Studio modules changed. Finish or reset the current draft, then reload Studio.
     <StudioButton onClick={reloadAfterDraft}>Reload Studio</StudioButton>
   </StudioAlert> : null}
   {boot ? <ConnectionApplication authManager={authManager} connections={boot.connection} modules={boot.modules} manifest={boot.manifest} /> :
     <ThemeProvider storeContext={hostContext}>
       {startupError ? <StudioResultState tone="danger" title="Studio modules could not load" description={startupError}
         actions={<StudioButton onClick={() => window.location.reload()}>Reload Studio</StudioButton>} /> :
         <SkeletonRows rows={3} label="Loading Studio modules" />}
     </ThemeProvider>}
 </>;
}

function ConnectionApplication({authManager,connections,modules,manifest}:{authManager:AuthProviderManager|null;connections:StudioConnectionController;modules:StudioLoadedModule[];manifest:StudioModulesResponse}) {
 const hostAuth=useAuthContext();
 const snapshot=useSyncExternalStore(connections.subscribe,connections.getSnapshot);
 const [initializationError,setInitializationError]=useState<string|null>(null);
 const [initialized,setInitialized]=useState(false);
 useEffect(()=>{
  let mounted=true;
  void connections.initialize().then(()=>{if(mounted)setInitialized(true);}).catch(error=>{if(mounted)setInitializationError(error instanceof Error?error.message:String(error));});
  const stopRestore=reloadConnectionOnPageRestore(connections);
  return()=>{mounted=false;stopRestore();};
 },[connections]);
 const navigate=async(path:string)=>{
  const from=currentRelativeLocation();
  const session=connections.getSnapshot().active;
  if(await reviewStudioNavigation(from,path) && from===currentRelativeLocation() && session===connections.getSnapshot().active && !session?.pendingWrites)window.location.assign(path);
 };
 if(!snapshot.active || !initialized || snapshot.loading || initializationError)return <ThemeProvider storeContext={connections.hostContext}><ShellFrame navigation={[]} panels={[]} path="/" title="Connection" backendBaseUrl={resolveRuntimeBaseUrl(getStudioRuntimeConfig().backendBaseUrl,window.location.origin)} onNavigate={navigate} accountAction={<UserMenu/>} backendAction={<ShellContributions modules={modules} placement="connection" navigate={navigate}/>}>
 {(!initialized || snapshot.loading) && !initializationError ? <SkeletonRows rows={3} label="Connecting to backend" /> : <>
   <StudioResultState
     tone={initializationError || snapshot.error ? "danger" : "neutral"}
     title={initializationError || snapshot.error ? "Backend connection failed" : "Choose a backend connection"}
     description={initializationError ?? snapshot.error}
     actions={<StudioButton onClick={() => window.location.assign("/")}>Return Home</StudioButton>}
   />
   <ShellContributions modules={modules} placement="notice" navigate={navigate} />
   <ShellContributions modules={modules} placement="recovery" navigate={navigate} />
 </>}
 </ShellFrame></ThemeProvider>;
 const content=<SelectedBackendApplication authManager={authManager} backendSession={snapshot.active} connections={connections} modules={modules} manifest={manifest}/>;
 return <HostAuthContext.Provider value={hostAuth}>{snapshot.active.manager===authManager ? content : snapshot.active.manager?<AuthProvider manager={snapshot.active.manager}>{content}</AuthProvider>:<AnonymousAuthProvider>{content}</AnonymousAuthProvider>}</HostAuthContext.Provider>;
}

function SelectedBackendApplication(props:ConnectionApplicationProps) {
 const {session}=useAuthContext();const {backendSession}=props;
 const changed=session.status!==backendSession.identity.status || session.subject!==backendSession.identity.subject || session.tenantId!==backendSession.identity.tenantId;
 useEffect(()=>{if(changed)window.location.reload();},[changed]);
 if(changed)return <p role="status">Your backend identity changed. Reloading the connection…</p>;
 return <AppContent {...props}/>;
}
