import { registerBuiltInSettingEditors, SkeletonRows, StudioAlert, StudioButton, StudioPageHeader, StudioResultState, TechnicalDetails } from "@elsa-workflows/studio-ui";
import { getStudioBranding } from "./runtime";
import React, { lazy, Suspense, useCallback, useEffect, useId, useMemo, useRef, useState, useSyncExternalStore } from "react";
import {
  ChevronRight,
  FileText,
  SlidersHorizontal
} from "lucide-react";
import type {
  ElsaStudioModuleApi,
  StudioDiagnosticsWidgetContribution,
  StudioDiagnosticsWidgetProps,
  StudioDiagnosticsWidgetState,
  StudioModulesResponse,
  StudioNavigationContribution,
  StudioWeaverPromptRequest,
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
import { UserMenu } from "./components/UserMenu";
import { QueryProvider } from "./providers/QueryProvider";
import { useStudioManifest } from "./hooks/useStudioManifest";
import { getHealthErrorMessage } from "./hooks/useHostHealth";
import { dialogs } from "./dialogs";
import { DialogHost } from "./feedback/DialogHost";
import { NotificationCenter } from "./feedback/NotificationCenter";
import { ToastHost } from "./feedback/ToastHost";
import { notificationController, notificationStorage } from "./notifications";
import { readToastDurationPreference, saveToastDurationPreference, type ToastDurationPreference } from "./toastDurationPreference";
import { useNotificationScope } from "./useNotificationScope";
import { ModuleManagementPage } from "./modules/ModuleManagementPage";
import { PackageFeedsPage } from "./modules/PackageFeedsPage";
import { registerBuiltInPropertyEditors } from "./propertyEditors";
import { registerHome } from "./home/registerHome";
import { filterAccessibleNavigation } from "./navigation/placement";
import { NavigationIcon } from "./navigation/NavigationIcon";
import { NavigationViews, findNavigationViews } from "./navigation/NavigationViews";
import { getDiagnosticDestinations, getStudioNavigation } from "./navigation/studioNavigation";
import { useShellNavigationAccess } from "./navigation/useShellNavigationAccess";
import {
  getSettingsSectionGroups,
  isSettingsSurfacePath,
  resolveSettingsSection
} from "./settings/settingsSections";
import { isNavigationItemActive, resolveActiveNavigationItem } from "./navigation/active";
import { ShellFrame, phoneQuery } from "./shell/ShellFrame";
import { useMediaQuery } from "./useMediaQuery";
import { WeaverSurface } from "./weaver";
import "./styles.css";
import { WeaverLauncher, createWeaverClient, type WeaverSessionIndicatorSession } from "./weaver";
import "./weaver/weaverControls.css";
import "./weaver/weaver.css";
import { HostAuthContext } from "./auth/HostAuthContext";
import { useWorkspaceTabs } from "./workspace/useWorkspaceTabs";
import { WorkspaceNotice } from "./workspace/WorkspaceNotice";
import { WorkspaceTabMenu, type WorkspaceTabView } from "./workspace/WorkspaceTabMenu";
import { WorkspaceTabStrip } from "./workspace/WorkspaceTabStrip";
import { WorkspaceTabPanels } from "./workspace/WorkspaceTabPanels";
import { useWorkspaceShortcuts } from "./workspace/useWorkspaceShortcuts";
import { locationPathname, resolveTabTitle, type WorkspaceTab } from "./workspace/model";

const DevDisclosurePage = import.meta.env.DEV
  ? lazy(() => import("./DisclosureFixturePage").then(module => ({ default: module.DisclosureFixturePage })))
  : null;
const SettingsRoute = lazy(() => import("./settings/SettingsRoute").then(module => ({ default: module.SettingsRoute })));

type LoadState = "loading" | "ready" | "failed";
type DiagnosticsWidgetBoundaryProps = {
  children: React.ReactNode;
  title: string;
};
type DiagnosticsWidgetBoundaryState = {
  error: string | null;
};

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
      hasDiagnosticWidgets: (api?.diagnosticsWidgets.list().length ?? 0) > 0,
      access
    }),
    [api, access]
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
  const phone = useMediaQuery(phoneQuery);
  // One unpinned tab is just the page. The tabs menu in the top bar still opens a second one.
  const hasTabStrip = !phone && (workspace.state.tabs.length > 1 || workspace.state.tabs.some(tab => tab.pinned));
  const tabMenuRef = useRef<HTMLButtonElement>(null);
  const hadTabStrip = useRef(hasTabStrip);
  useEffect(() => {
    // Closing a tab can remove the strip that had focus.
    if (hadTabStrip.current && !hasTabStrip && document.activeElement === document.body) tabMenuRef.current?.focus();
    hadTabStrip.current = hasTabStrip;
  }, [hasTabStrip]);
  const settingsSurface = isSettingsSurfacePath(path, navigation);

  const renderScreen = useCallback((location: string) => {
    const screenPath = locationPathname(location);
    const screenSettingsSurface = isSettingsSurfacePath(screenPath, navigation);
    const route = findRouteForPath(routes, screenPath);
    const RouteComponent = route?.component;
    const area = findFeatureAreaForPath(featureAreas, screenPath);
    const viewNavigation = findNavigationViews(screenPath, filterAccessibleNavigation(navigation, access));
    const builtIn = screenPath === "/diagnostics" || screenPath === "/diagnostics/modules" || Boolean(DevDisclosurePage && screenPath === "/dev/disclosure");
    return (
      <>
        {viewNavigation && !screenSettingsSurface ? <NavigationViews {...viewNavigation} path={screenPath} onNavigate={navigateTo} /> : null}
        {screenSettingsSurface ? (
          <Suspense fallback={<SkeletonRows rows={8} label="Loading settings" />}>
            {/* Legacy /modules and /package-feeds URLs must stay on this surface so the host-control gate applies. */}
            <SettingsRoute
              path={screenPath}
              navigation={navigation}
              enabledFeatures={enabledFeatures}
              renderSection={section => renderHostSettingsSection(section, api!, routes, navigateTo)}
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
  }, [access, api, enabledFeatures, featureAreas, navigateTo, navigation, routes]);

  if (state === "loading") {
    return (
      <>
        <ShellFrame navigation={navigation} panels={[]} path={path} title="Loading modules" onNavigate={navigateTo} backendAction={<ShellContributions api={api} modules={modules} placement="connection" navigate={navigateTo}/>} enabledFeatures={enabledFeatures} accountAction={<UserMenu />}>
          <ShellContributions api={api} modules={modules} placement="notice" navigate={navigateTo}/>
          <SkeletonRows rows={8} label="Loading Studio modules" />
        </ShellFrame>
      </>
    );
  }

  if (state === "failed") {
    return (
      <>
        <ShellFrame navigation={navigation} panels={[]} path={path} title="Startup failed" onNavigate={navigateTo} backendAction={<ShellContributions api={api} modules={modules} placement="connection" navigate={navigateTo}/>} enabledFeatures={enabledFeatures} accountAction={<UserMenu />}>
          <div className="error-state">{error}</div>
          <ShellContributions api={api} modules={modules} placement="notice" navigate={navigateTo}/>
          <ShellContributions api={api} modules={modules} placement="recovery" navigate={navigateTo}/>
        </ShellFrame>
      </>
    );
  }

  const activeRoute = findRouteForPath(routes, path);
  const owningFeatureArea = findFeatureAreaForPath(featureAreas, path);
  const settingsSection = settingsSurface ? resolveSettingsSection(path, settingsGroups) : undefined;
  const pageTitle = settingsSection?.label
    ?? screenLabel(path, activeRoute, navigation)
    ?? owningFeatureArea?.title
    ?? (settingsSurface ? "Settings" : "Studio");
  const openNewTab = () => workspace.open("/", { newTab: true });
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
    <>
      <ShellFrame
        navigation={navigation}
        panels={panels}
        path={path}
        title={pageTitle}
        onNavigate={navigateTo}
        backendAction={<ShellContributions api={api} modules={modules} placement="connection" navigate={navigateTo}/>}
        enabledFeatures={enabledFeatures}
        assistantAction={evaluateBackendRequirements(backendSession,[{id:"elsa.api.weaver",contractVersion:"1"}]).state === "available" ? <WeaverLauncher open={assistantOpen} sessions={weaverSessions} onClick={() => setAssistantOpen(current => !current)} /> : null}
        notificationAction={<NotificationCenter navigate={navigateTo} toastDurationPreference={toastDurationPreference} onToastDurationPreferenceChange={updateToastDurationPreference} />}
        accountAction={<UserMenu />}
        contentRef={contentRef}
        toastHost={<ToastHost navigate={navigateTo} durationPreference={toastDurationPreference} />}
        tabsAction={
          <WorkspaceTabMenu
            buttonRef={tabMenuRef}
            tabs={tabViews}
            activeId={workspace.state.activeId}
            onActivate={workspace.activate}
            onNewTab={openNewTab}
            onClose={workspace.close}
            onCloseOthers={workspace.closeOthers}
            onCloseAll={workspace.closeAll}
          />
        }
        tabStrip={<>
          {hasTabStrip ? (
            <WorkspaceTabStrip
              baseId={workspaceBaseId}
              tabs={tabViews}
              activeId={workspace.state.activeId}
              onActivate={workspace.activate}
              onClose={workspace.close}
              onCloseOthers={workspace.closeOthers}
              onCloseAll={workspace.closeAll}
              onNewTab={openNewTab}
              onPin={workspace.setPinned}
              onMove={workspace.move}
            />
          ) : null}
          {workspace.notice ? <WorkspaceNotice onDismiss={workspace.dismissNotice}>{workspace.notice}</WorkspaceNotice> : null}
        </>}
      >
        <ShellContributions api={api} modules={modules} placement="notice" navigate={navigateTo}/>
        <WorkspaceTabPanels
          baseId={workspaceBaseId}
          tabs={workspace.state.tabs}
          activeId={workspace.state.activeId}
          hasStrip={hasTabStrip}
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
    </>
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
  if (isSettingsSurfacePath(path, navigation)) return <SlidersHorizontal size={14} />;
  let item = resolveActiveNavigationItem(path, navigation);
  // A nested page, such as a diagnostics view, shows the icon of the page that holds it.
  while (item && !item.icon) item = navigation.find(candidate => candidate.id === item?.parentId);
  return item ? <NavigationIcon item={item} size={14} /> : <FileText size={14} />;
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

function registerBuiltInContributions(api: ElsaStudioModuleApi) {
  registerBuiltInPropertyEditors(api);
  registerHome(api);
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
  return "Open this destination.";
}

type DiagnosticPreviewKind = "telemetry" | "logs" | "console" | "generic";

function getDiagnosticPreviewKind(item: StudioNavigationContribution): DiagnosticPreviewKind {
  if (item.id === "open-telemetry" && item.path === "/diagnostics/open-telemetry") return "telemetry";
  if (item.id === "structured-logs" && item.path === "/diagnostics/structured-logs") return "logs";
  if (item.id === "console" && item.path === "/diagnostics/console") return "console";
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

function renderHostSettingsSection(
  section: StudioNavigationContribution,
  api: ElsaStudioModuleApi,
  routes: Array<{ path: string; component: React.ComponentType<{ navigate: (path: string) => void }>; availability: StudioContributionAvailability }>,
  navigate: (path: string) => void
) {
  const route = findRouteForPath(routes, section.path);
  if (route && route.availability.state !== "available") {
    return <div className="empty-state" role="status">{route.availability.reason ?? "This route is unavailable."}</div>;
  }
  if (section.id === "modules" || section.path === "/modules") {
    return <ModuleManagementPage api={api} />;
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

function currentRelativeLocation() {
  return `${window.location.pathname}${window.location.search}${window.location.hash}`;
}

function resolveRuntimeBaseUrl(value: string | undefined, fallbackBaseUrl: string) {
  return value ? new URL(value, fallbackBaseUrl).toString() : fallbackBaseUrl;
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
     <>
       {startupError ? <StudioResultState tone="danger" title="Studio modules could not load" description={startupError}
         actions={<StudioButton onClick={() => window.location.reload()}>Reload Studio</StudioButton>} /> :
         <SkeletonRows rows={3} label="Loading Studio modules" />}
     </>}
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
 if(!snapshot.active || !initialized || snapshot.loading || initializationError)return <ShellFrame navigation={[]} panels={[]} path="/" title="Connection" onNavigate={navigate} accountAction={<UserMenu/>} backendAction={<ShellContributions modules={modules} placement="connection" navigate={navigate}/>}>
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
 </ShellFrame>;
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
