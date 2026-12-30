import { registerBuiltInSettingEditors, SkeletonRows, StudioAlert, StudioButton, StudioPageHeader, StudioResultState, TechnicalDetails } from "@elsa-workflows/studio-ui";
import { getStudioBranding } from "./runtime";
import React, { lazy, Suspense, useCallback, useEffect, useId, useMemo, useRef, useState, useSyncExternalStore } from "react";
import {
  FileText,
  SlidersHorizontal
} from "lucide-react";
import type {
  ElsaStudioModuleApi,
  StudioModulesResponse,
  StudioNavigationContribution,
  StudioAssistantPromptRequest,
  StudioFeatureAreaContribution,
  StudioContributionAvailability,
  AuthProviderManager,
  StudioConnectionController,
  StudioManagedBackendSession,
  StudioShellContribution
} from "@elsa-workflows/studio-sdk";
import { AuthProvider, AnonymousAuthProvider, evaluateBackendRequirements, lazyComponent, preloadWhenIdle, reviewStudioNavigation, settleStudioNavigationReview, studioBackendCapabilitiesChangedEvent, useAuthContext } from "@elsa-workflows/studio-sdk";
import { createStudioRegistry, findFeatureAreaForPath } from "./registry";
import { getStudioRuntimeConfig, getStudioRuntimeSettings } from "./runtime";
import { StudioAuthBoundary, createStudioAuthManager, createStudioEndpointContext } from "./auth/studioAuth";
import { SessionEndedNotice } from "./auth/SessionEndedNotice";
import { disposeStudioModuleInstance, initializeStudioModules, registerStudioModuleInstances, type StudioLoadedModule } from "./loader";
import {watchStudioModuleChanges} from "./moduleReset";
import {ConfiguredBackendConnection,reloadConnectionOnPageRestore} from "./connection";
import { UserMenu } from "./components/UserMenu";
import { QueryProvider } from "./providers/QueryProvider";
import { useStudioManifest } from "./hooks/useStudioManifest";
import { dialogs } from "./dialogs";
import { DialogHost } from "./feedback/DialogHost";
import { NotificationCenter } from "./feedback/NotificationCenter";
import { ToastHost } from "./feedback/ToastHost";
import { notificationController, notificationStorage } from "./notifications";
import { readToastDurationPreference, saveToastDurationPreference, type ToastDurationPreference } from "./toastDurationPreference";
import { useNotificationScope } from "./useNotificationScope";
import { DiagnosticsPage } from "./diagnostics/DiagnosticsPage";
import { ModuleLoadStatusPage } from "./diagnostics/ModuleLoadStatusPage";
import { ModulesPage } from "./modules/ModulesPage";
import { PackageFeedsPage } from "./modules/PackageFeedsPage";
import { registerBuiltInPropertyEditors } from "./propertyEditors";
import { registerHome } from "./home/registerHome";
import { filterAccessibleNavigation } from "./navigation/placement";
import { NavigationIcon } from "./navigation/NavigationIcon";
import { NavigationViewsHost, findNavigationViews } from "./navigation/NavigationViews";
import { getStudioNavigation } from "./navigation/studioNavigation";
import { useShellNavigationAccess } from "./navigation/useShellNavigationAccess";
import {
  getSettingsSectionGroups,
  isSettingsSurfacePath,
  resolveSettingsSection
} from "./settings/settingsSections";
import { isNavigationItemActive, resolveActiveNavigationItem } from "./navigation/active";
import { ShellFrame, phoneQuery } from "./shell/ShellFrame";
import { useMediaQuery } from "./useMediaQuery";
import "./styles.css";
import { ASSISTANT_PANEL_ID, AssistantLauncher, AssistantSurface, createAssistantClient, type AssistantSessionIndicatorSession } from "./assistant";
import "./assistant/assistant.css";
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
const SettingsRoute = lazyComponent(() => import("./settings/SettingsRoute").then(module => ({ default: module.SettingsRoute })));

type LoadState = "loading" | "ready" | "failed";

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
  const assistantLauncher = useRef<HTMLButtonElement>(null);
  const [toastDurationPreference, setToastDurationPreference] = useState<ToastDurationPreference>(() => readToastDurationPreference());
  useNotificationScope(backendSession, notificationController, notificationStorage);
  const [assistantSessions, setAssistantSessions] = useState<AssistantSessionIndicatorSession[]>([]);
  const [incomingPrompt, setIncomingPrompt] = useState<(StudioAssistantPromptRequest & { id: string }) | null>(null);
  const incomingPromptRef = useRef<(StudioAssistantPromptRequest & { id: string }) | null>(null);
  const contentRef = useRef<HTMLElement>(null);
  const workspaceBaseId = useId();
  const runtimeConfig = getStudioRuntimeConfig();
  const shellBaseUrl = window.location.origin;
  const backendBaseUrl = backendSession.profile.baseUrl;
  // Cross-surface prompt dispatch (e.g. an "Explain this workflow" action) opens the assistant dock and forwards the prompt.
  useEffect(() => {
    if (!api) return;
    const unsubscribe = api.assistant.onPrompt(prompt => {
      const pending = incomingPromptRef.current;
      // React may batch synchronous dispatches before the dock consumes either. Explicitly
      // settle the displaced intent; this transport slot is not a durable prompt queue.
      const incoming = { ...prompt, id: `prompt-${Date.now()}-${Math.random()}` };
      incomingPromptRef.current = incoming;
      setAssistantOpen(true);
      setIncomingPrompt(incoming);
      if (pending?.requestId && pending.requestId !== prompt.requestId) api.assistant.publishPromptResult({ requestId: pending.requestId, status: "cancelled", text: "" });
    });
    return () => {
      unsubscribe();
      const pending = incomingPromptRef.current;
      incomingPromptRef.current = null;
      setIncomingPrompt(null);
      if (pending?.requestId) api.assistant.publishPromptResult({ requestId: pending.requestId, status: "cancelled", text: "" });
    };
  }, [api]);

  const consumeIncomingPrompt = useCallback((id: string) => {
    // The shell outlives dock and registry remounts. Retaining an attempted request here
    // would submit it again as fresh intent when a new assistant lifetime becomes ready.
    if (incomingPromptRef.current?.id === id) incomingPromptRef.current = null;
    setIncomingPrompt(current => current?.id === id ? null : current);
  }, []);

  // The panel stands after the page in the tab order, and covers it on a narrow window.
  useEffect(() => {
    if (assistantOpen) document.getElementById(ASSISTANT_PANEL_ID)?.focus();
  }, [assistantOpen]);

  const closeAssistant = () => {
    setAssistantOpen(false);
    // On a phone the launcher scrolls away with the page, which keeps its position.
    assistantLauncher.current?.focus({ preventScroll: true });
  };

  const updateToastDurationPreference = (preference: ToastDurationPreference) => {
    setToastDurationPreference(preference);
    saveToastDurationPreference(preference);
  };

  // Probe the assistant provider once so provider-gated affordances (e.g. the workflow "Risks" action) can be
  // disabled before the user opens the assistant dock. "unavailable"/"disabled" mean the provider can deliver
  // nothing; a failed probe is treated the same. The assistant dock refreshes this on its own bootstrap.
  useEffect(() => {
    if (!api) return;
    let disposed = false;
    if (evaluateBackendRequirements(api.backendSession,[{id:"elsa.api.assistant",contractVersion:"1"}]).state !== "available") {
      api.assistant.providerAvailability.set(false);
      return;
    }
    void createAssistantClient(api.backend).bootstrap()
      .then(result => {
        if (!disposed) api.assistant.providerAvailability.set(result.enabled && result.providerStatus !== "unavailable" && result.providerStatus !== "disabled");
      })
      .catch(() => {
        if (!disposed) api.assistant.providerAvailability.set(false);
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
  useEffect(() => preloadWhenIdle(SettingsRoute), []);

  const renderScreen = useCallback((location: string) => {
    const screenPath = locationPathname(location);
    const screenSettingsSurface = isSettingsSurfacePath(screenPath, navigation);
    const route = findRouteForPath(routes, screenPath);
    const RouteComponent = route?.component;
    const area = findFeatureAreaForPath(featureAreas, screenPath);
    const accessibleNavigation = filterAccessibleNavigation(navigation, access);
    const viewNavigation = findNavigationViews(screenPath, accessibleNavigation);
    const builtInDiagnostics = screenPath === "/diagnostics" || screenPath === "/diagnostics/modules";
    const builtIn = builtInDiagnostics || Boolean(DevDisclosurePage && screenPath === "/dev/disclosure");
    return (
      <NavigationViewsHost viewNavigation={screenSettingsSurface ? undefined : viewNavigation} path={screenPath} onNavigate={navigateTo}>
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
        {screenPath === "/diagnostics" ? <DiagnosticsPage api={api!} navigation={accessibleNavigation} navigate={navigateTo} /> : null}
        {screenPath === "/diagnostics/modules" ? <ModuleLoadStatusPage api={api!} navigate={navigateTo} /> : null}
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
      </NavigationViewsHost>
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
        assistant={assistantOpen ? <AssistantSurface key={registryGeneration} api={api!} surface={{ route: path }} variant="dock" onClose={closeAssistant} onSessionIndicatorChange={setAssistantSessions} incomingPrompt={incomingPrompt} onPromptConsumed={consumeIncomingPrompt} /> : null}
        assistantAction={evaluateBackendRequirements(backendSession,[{id:"elsa.api.assistant",contractVersion:"1"}]).state === "available" ? <AssistantLauncher ref={assistantLauncher} open={assistantOpen} sessions={assistantSessions} onClick={() => setAssistantOpen(current => !current)} /> : null}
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
          holdWork={workspace.holdWork}
          onCloseTab={workspace.close}
        />
      </ShellFrame>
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
    return <ModulesPage api={api} navigate={navigate} />;
  }
  if (section.id === "package-feeds" || section.path === "/package-feeds") {
    return <PackageFeedsPage api={api} navigate={navigate} />;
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
 return <HostAuthContext.Provider value={hostAuth}>{snapshot.active.manager===authManager ? content : snapshot.active.manager?<AuthProvider manager={snapshot.active.manager}><SessionEndedNotice manager={snapshot.active.manager} backendName={snapshot.active.profile.name}/>{content}</AuthProvider>:<AnonymousAuthProvider>{content}</AnonymousAuthProvider>}</HostAuthContext.Provider>;
}

function SelectedBackendApplication(props:ConnectionApplicationProps) {
 const {session}=useAuthContext();const {backendSession}=props;
 const changed=session.status!==backendSession.identity.status || session.subject!==backendSession.identity.subject || session.tenantId!==backendSession.identity.tenantId;
 useEffect(()=>{if(changed)window.location.reload();},[changed]);
 if(changed)return <p role="status">Your backend identity changed. Reloading the connection…</p>;
 return <AppContent {...props}/>;
}
