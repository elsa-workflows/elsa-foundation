import type { AuthSession } from "../auth/types";
export * from "./backends";
export * from "./backendConnection";
export * from "./moduleHost";
export * from "./notifications";
export * from "./timeZone";
import type {StudioConnectionController, StudioModuleHostContext, StudioModuleInstance, StudioShellContribution} from "./moduleHost";
import type { StudioBackendAwareContribution, StudioBackendSession } from "./backends";
import type { ComponentType, ReactNode } from "react";
import type { StudioActivityIconComponent } from "./activityIcons";
import type { StudioNotificationApi } from "./notifications";

export * from "../auth";
export * from "./themeLayout";
export * from "./hosts";
export * from "./activityIcons";
export * from "./useDialogFocus";
export * from "./workspaceTabs";
import type { StudioRouteWorkspaceOptions } from "./workspaceTabs";

export type StudioModuleStatus = "available" | "loaded" | "disabled" | "incompatible" | "failed";

export interface StudioModuleManifest {
  id: string;
  displayName: string;
  version: string;
  entry: string;
  styles: string[];
  /** Explicit producer guarantee; omitted legacy/custom manifests retain version cache busting. */
  stylesHaveContentHashes?: boolean;
  requiredHostVersion: string;
  requiredSdkVersion: string;
  capabilities: string[];
}

export interface StudioModuleDiagnostic {
  moduleId: string;
  status: StudioModuleStatus | string;
  reason: string;
}

export interface StudioModulesResponse {
  hostVersion: string;
  sdkVersion: string;
  modules: StudioModuleManifest[];
  diagnostics: StudioModuleDiagnostic[];
}

export type StudioModuleRegistryStatus = "available" | "loaded" | "disabled" | "incompatible" | "failed" | "pending" | "unknown";
export type StudioModuleRegistryCompatibility = "compatible" | "warning" | "incompatible" | "unknown";
const requestTimeoutMs = 10000;

export interface StudioModuleRegistryResponse {
  hostVersion: string;
  sdkVersion: string;
  generatedAt: string;
  modules: StudioModuleRegistryItem[];
}

export interface StudioModuleRegistryItem {
  id: string;
  displayName: string;
  sourceKind: string;
  scope: string;
  version: string;
  requiredHostVersion: string;
  requiredSdkVersion: string;
  compatibility: StudioModuleRegistryCompatibility | string;
  status: StudioModuleRegistryStatus | string;
  manifest: StudioModuleRegistryManifest;
  contributions: StudioModuleContributionSummary[];
  diagnostics: StudioModuleDiagnostic[];
}

export interface StudioModuleRegistryManifest {
  entry: string;
  styles: string[];
  capabilities: string[];
}

export interface StudioModuleContributionSummary {
  type: string;
  id: string;
  label: string;
  status: string;
}

export type StudioValidationErrors = Record<string, string[]>;

/**
 * Backend management availability as reported by the Studio management bridge (ADR 0037). The browser reads this from
 * the Studio origin (`api.host`) instead of probing backend host-control endpoints directly, so the backend host
 * management key never reaches the browser and the SPA never issues doomed, 401-noisy backend requests.
 */
export type StudioBackendManagementStatusKind =
  | "available"
  | "unconfigured"
  | "unreachable"
  | "unauthorized"
  | "degraded";

export interface StudioBackendManagementStatus {
  status: StudioBackendManagementStatusKind;
  detail: string;
  backendBaseUrl?: string | null;
  checkedAt: string;
}

/** The Studio-owned bridge route the browser reads backend management status from (served by the Studio host). */
export const studioBackendManagementStatusPath = "/_elsa/studio/backend-management/status";

/**
 * The camelCase error body the Studio management bridge returns for infrastructure failures: 503, or 504 for a relay
 * timeout — never for backend domain logic (400/404/409 bodies relay verbatim). `management` carries the bridge's
 * backend-management status (unconfigured/unauthorized/unreachable/degraded) when the failure could be attributed,
 * `null` otherwise.
 */
export interface StudioManagementBridgeErrorBody {
  detail: string;
  management: StudioBackendManagementStatus | null;
}

/**
 * The backend host registry as surfaced by the Studio management bridge (#246, ADR 0037). The browser reads this from
 * the Studio origin (`api.host`) with only its normal credentials; Studio attaches the server-side management key on
 * the Studio→backend call. The envelope carries the same explicit backend-management `status` as the status endpoint,
 * so the frontend branches on it directly (rendering unconfigured/unreachable/unauthorized/degraded states) instead of
 * inferring an outage from a failed fetch. `registry` is the raw backend registry payload, present only when
 * `status === "available"`, and `null` otherwise.
 */
export interface StudioBackendManagementRegistryEnvelope<TRegistry = unknown> {
  status: StudioBackendManagementStatusKind;
  detail: string;
  backendBaseUrl?: string | null;
  checkedAt: string;
  registry?: TRegistry | null;
}

/** The Studio-owned bridge route the browser reads the backend host registry from (served by the Studio host). */
export const studioBackendManagementRegistryPath = "/_elsa/studio/backend-management/registry";

/**
 * Per-request options for the Studio http client. `timeoutMs` overrides the endpoint-wide request timeout for a single
 * call (e.g. long-running management relays); everything else is standard fetch `RequestInit`.
 */
export interface StudioRequestInit extends RequestInit {
  timeoutMs?: number;
  /** Disables the authenticated transport's automatic 401 refresh retry for endpoint-defined responses. */
  retryOnUnauthorized?: boolean;
}

/**
 * A parsed JSON response together with the response metadata the JSON verbs discard. Returned by
 * {@link StudioHttpClient.getJsonWithHeaders} for the rare endpoint whose contract lives partly in a
 * header — a download name in `Content-Disposition`, for instance.
 */
export interface StudioJsonResponse<T> {
  value: T;
  status: number;
  headers: Headers;
}

export interface StudioHttpClient {
  /**
   * Sends a request through the configured backend transport and returns the untouched response. Optional so
   * existing module-owned and test clients remain compatible; callers that need status, headers, or a non-JSON
   * body should check for its presence rather than falling back to global fetch.
   */
  requestResponse?(url: string, init?: StudioRequestInit): Promise<Response>;
  requestJson<T>(url: string, init?: StudioRequestInit): Promise<T>;
  getJson<T>(url: string, init?: StudioRequestInit): Promise<T>;
  postJson<T>(url: string, body: unknown, init?: StudioRequestInit): Promise<T>;
  putJson<T>(url: string, body: unknown, init?: StudioRequestInit): Promise<T>;
  deleteJson<T>(url: string, init?: StudioRequestInit): Promise<T>;
  postForm<T>(url: string, body: FormData, init?: StudioRequestInit): Promise<T>;
  /**
   * GETs JSON and also hands back the response headers. Optional so existing client implementations and
   * test doubles stay valid: callers must fall back to {@link getJson} when it is absent. Note that a
   * cross-origin response only exposes a header the server names in `Access-Control-Expose-Headers`.
   */
  getJsonWithHeaders?<T>(url: string, init?: StudioRequestInit): Promise<StudioJsonResponse<T>>;
}

export interface StudioEndpointContext {
  baseUrl: string;
  headers?: HeadersInit;
  http: StudioHttpClient;
  /**
   * Optional access-token factory for non-HTTP transports (e.g. SignalR hub connections) that can't use
   * {@link http}. Present only on the authenticated context, where the shell builds it from the auth manager
   * via `createSignalRAccessTokenFactory`; modules assign it to a SignalR connection's `accessTokenFactory`
   * so the hub carries the same bearer token the HTTP client attaches. Absent on the anonymous context.
   */
  accessTokenFactory?: () => Promise<string>;
}

export interface StudioRouteComponentProps {
  /** Requests an in-app navigation through the Studio host router. */
  navigate(path: string): void;
}

export interface StudioRouteContribution extends StudioBackendAwareContribution {
  id: string;
  path: string;
  label: string;
  component: ComponentType<StudioRouteComponentProps>;
  /** How the route's screens take part in Studio workspace tabs. */
  workspace?: StudioRouteWorkspaceOptions;
}

/** Adds a route-backed action to the Activity Definitions collection's Tools disclosure. */
export interface StudioActivityDefinitionCollectionActionContribution extends StudioBackendAwareContribution {
  id: string;
  /** The destination must be an available, static Studio route. Its label names the action. */
  routeId: string;
  order?: number;
}

/** The sidebar sections the Studio host groups navigation into. */
export type StudioNavigationSection = "workspace" | "settings";

/**
 * Where a nav contribution appears in the Studio sidebar.
 * Top-level workspace destinations declare a named placement; there is no catch-all default.
 * Children inherit their parent's placement. `admin` requires host-control read when signed in;
 * authoring/runtime settings retain their own contributed role/permission requirements.
 */
export type StudioNavigationPlacement = "main" | "build" | "operate" | "integrations" | "settings" | "authoring" | "runtime" | "admin";
export const defaultStudioNavigationOrder = 1000;

export type StudioNavigationRequirement = string | readonly string[];

export interface StudioNavigationContribution extends StudioBackendAwareContribution {
  id: string;
  label: string;
  path: string;
  activePathPrefix?: string;
  order?: number;
  iconColor?: string;
  parentId?: string;
  /** Render children as nested sidebar links or local route views. */
  childDisplay?: "links" | "views";
  /** Include the parent's own route as a local view, such as Definitions or Overview. */
  viewLabel?: string;
  /**
   * The sidebar section the item is listed under. When omitted the host infers it: its own settings-style paths
   * (modules, feeds, features, themes) land under Settings and everything else under Workspace.
   * Prefer `placement` for new contributions.
   */
  section?: StudioNavigationSection;
  /**
   * `main` contains direct workspace links such as Home. Named groups are `build`, `operate` and
   * `integrations`. Settings groups are `settings` (Studio), `authoring`, `runtime` and `admin`.
   * Omit only for children inheriting a parent's placement or route-only contributions.
   */
  placement?: StudioNavigationPlacement;
  /** Hide the item when any listed feature is disabled. The contributing module's own gate still applies. */
  requiresFeature?: StudioNavigationRequirement;
  /** Hide the item from authenticated users who lack every listed role. */
  requiresRole?: StudioNavigationRequirement;
  /** Hide the item from authenticated users who lack every listed permission. `admin` implies host-control read. */
  requiresPermission?: StudioNavigationRequirement;
  /** The icon rendered in the item's navigation tile. When omitted the host picks one from the item id. */
  icon?: ComponentType<{ size?: number }>;
}

export type StudioDashboardWidgetSize = "small" | "medium" | "wide" | "full";
export type StudioHomeWidgetSizeAlias = "S" | "M" | "L";
export type StudioHomeWidgetSize = StudioDashboardWidgetSize | StudioHomeWidgetSizeAlias;

export const homeWidgetIds = {
  getStarted: "home.get-started",
  quickActions: "home.quick-actions",
  recentWorkflows: "home.recent-workflows",
  needsAttention: "home.needs-attention",
  recentRuns: "home.recent-runs",
  tasks: "home.tasks"
} as const;

export const homeRunDetailOpenedStorageKey = "elsa-studio.ui.home.run-detail-opened";

export function normalizeHomeWidgetSize(size?: string): StudioDashboardWidgetSize {
  switch (size) {
    case "S":
    case "small":
      return "small";
    case "M":
    case "medium":
      return "medium";
    case "wide":
      return "wide";
    case "L":
    case "full":
      return "full";
    default:
      return "medium";
  }
}

export function recordHomeRunDetailOpened(storage: Pick<Storage, "setItem"> | undefined = defaultHomeStorage()) {
  try {
    storage?.setItem(homeRunDetailOpenedStorageKey, "true");
  } catch {
    /* device storage is best effort */
  }
}

export function hasHomeRunDetailOpened(storage: Pick<Storage, "getItem"> | undefined = defaultHomeStorage()) {
  try {
    return storage?.getItem(homeRunDetailOpenedStorageKey) === "true";
  } catch {
    return false;
  }
}

function defaultHomeStorage(): Storage | undefined {
  try {
    return typeof window === "undefined" ? undefined : window.localStorage;
  } catch {
    return undefined;
  }
}

/** True when `path` is a workflow run detail (`/workflows/instances/:id`), not the Runs list. */
export function isHomeRunDetailPath(path: string) {
  const segments = path.split("/").filter(Boolean);
  return segments.length === 3 && segments[0] === "workflows" && segments[1] === "instances" && segments[2] !== "";
}

export interface StudioDashboardWidgetLoadContext<TSettings> {
  settings: TSettings;
  signal: AbortSignal;
}

export interface StudioDashboardWidgetSettings<TSettings> {
  schemaVersion: number;
  defaults: TSettings;
  descriptors: StudioSettingDescriptor[];
  validate(value: unknown): TSettings | null;
  migrate?(value: unknown, fromVersion: number): TSettings | null;
}

export interface StudioDashboardWidgetBodyProps<TSnapshot, TSettings> {
  snapshot: TSnapshot | undefined;
  settings: TSettings;
  size: StudioDashboardWidgetSize;
}

export interface StudioDashboardWidgetEmptyState {
  title?: string;
  description?: string;
}

export interface StudioDashboardWidgetContribution<TSnapshot = unknown, TSettings = unknown> extends StudioBackendAwareContribution {
  id: string;
  moduleId: string;
  title: string;
  description?: string;
  order?: number;
  defaultVisible: boolean;
  defaultSize: StudioDashboardWidgetSize;
  supportedSizes: StudioDashboardWidgetSize[];
  permissions?: string[];
  /** Hide the widget unless every listed feature/capability is enabled on the host. */
  requiresFeature?: string | readonly string[];
  /** Core widgets may appear on the server default Home layout. */
  core?: boolean;
  minimumRefreshIntervalMs?: number;
  cacheLifetimeMs?: number;
  timeoutMs?: number;
  settings?: StudioDashboardWidgetSettings<TSettings>;
  load?(context: StudioDashboardWidgetLoadContext<TSettings>): Promise<TSnapshot>;
  isEmpty?(snapshot: TSnapshot | undefined, settings: TSettings): boolean;
  /**
   * For checklist widgets. When it returns true for a loaded snapshot, Home hides the widget once and marks it
   * auto-hidden; the user can add it back from Add widget. Such a widget offers Dismiss in place of Hide.
   */
  isComplete?(snapshot: TSnapshot | undefined): boolean;
  emptyState?: StudioDashboardWidgetEmptyState;
  component: ComponentType<StudioDashboardWidgetBodyProps<TSnapshot, TSettings>>;
}

export interface StudioHomeWidgetContribution<TSnapshot = unknown, TSettings = unknown>
  extends Omit<StudioDashboardWidgetContribution<TSnapshot, TSettings>, "defaultSize" | "supportedSizes" | "defaultVisible"> {
  defaultSize?: StudioHomeWidgetSize;
  supportedSizes?: StudioHomeWidgetSize[];
  defaultVisible?: boolean;
}

export function registerHomeWidget<TSnapshot = unknown, TSettings = unknown>(
  api: Pick<ElsaStudioModuleApi, "dashboardWidgets" | "homeWidgets">,
  contribution: StudioHomeWidgetContribution<TSnapshot, TSettings>
) {
  const defaultSize = normalizeHomeWidgetSize(contribution.defaultSize);
  const supportedSizes = (contribution.supportedSizes?.length ? contribution.supportedSizes : [defaultSize])
    .map(normalizeHomeWidgetSize);
  const widget: StudioDashboardWidgetContribution<TSnapshot, TSettings> = {
    ...contribution,
    defaultVisible: contribution.defaultVisible ?? true,
    defaultSize,
    supportedSizes
  };
  (api.homeWidgets ?? api.dashboardWidgets).add(widget);
}

/**
 * True when every feature a Home contribution lists in `requiresFeature` is enabled. A missing `enabledFeatures`
 * list fails closed for gated contributions; an ungated contribution is always enabled.
 */
export function isHomeWidgetFeatureEnabled(
  contribution: { requiresFeature?: string | readonly string[] },
  enabledFeatures: Iterable<string> | undefined
): boolean {
  const required = typeof contribution.requiresFeature === "string"
    ? [contribution.requiresFeature]
    : [...(contribution.requiresFeature ?? [])];
  if (required.length === 0) return true;
  if (!enabledFeatures) return false;
  const available = [...enabledFeatures];
  return required.every(feature => available.some(enabled => homeFeatureTokensMatch(feature, enabled)));
}

const studioModulePrefix = "elsa.studio.";

/** Slugs match only `Elsa.Studio.*` assembly ids. `workflows` matches `Elsa.Studio.Workflows`, not `Contoso.Workflows`. */
export function homeFeatureTokensMatch(required: string, enabled: string): boolean {
  const want = required.trim();
  const have = enabled.trim();
  if (!want || !have) return false;
  if (want.toLowerCase() === have.toLowerCase()) return true;
  const wantSlug = studioFeatureSlug(want);
  const haveSlug = studioFeatureSlug(have);
  return wantSlug != null && haveSlug != null && wantSlug === haveSlug;
}

function studioFeatureSlug(value: string): string | null {
  const trimmed = value.trim();
  if (!trimmed) return null;
  if (!trimmed.includes(".")) return kebabToken(trimmed);
  if (!trimmed.toLowerCase().startsWith(studioModulePrefix)) return null;
  const rest = trimmed.slice(studioModulePrefix.length);
  if (!rest || rest.includes(".")) return null;
  return kebabToken(rest);
}

function kebabToken(value: string): string {
  return value.replace(/([a-z0-9])([A-Z])/g, "$1-$2").toLowerCase();
}

/**
 * Content the shell renders on Home above the widget grid, in `order`. Sections are fixed: users cannot hide,
 * move or resize them, and they are not part of the saved Home layout. Use a widget for anything a user arranges.
 */
export interface StudioHomeSectionContribution extends StudioBackendAwareContribution {
  id: string;
  moduleId: string;
  order?: number;
  /** Hide the section unless every listed feature/capability is enabled on the host. */
  requiresFeature?: string | readonly string[];
  component: ComponentType;
}

export type StudioDiagnosticsWidgetMode = "snapshot" | "live";
export type StudioDiagnosticsWidgetStatus = "idle" | "loading" | "ready" | "streaming" | "error";

export interface StudioDiagnosticsWidgetState<TSnapshot = unknown> {
  status: StudioDiagnosticsWidgetStatus;
  snapshot?: TSnapshot;
  error?: string;
}

export interface StudioDiagnosticsWidgetProps<TSnapshot = unknown> {
  state: StudioDiagnosticsWidgetState<TSnapshot>;
}

export interface StudioDiagnosticsWidgetContribution<TSnapshot = unknown> {
  id: string;
  title: string;
  order?: number;
  mode?: StudioDiagnosticsWidgetMode;
  load?: () => Promise<TSnapshot>;
  subscribe?: (publish: (snapshot: TSnapshot) => void) => void | (() => void);
  component: ComponentType<StudioDiagnosticsWidgetProps<TSnapshot>>;
}

export interface StudioPanelContribution extends StudioBackendAwareContribution {
  id: string;
  title: string;
  order?: number;
  component: ComponentType;
}

export type StudioWorkflowDesignerPanelSide = "left" | "right";
export type StudioGraphAuthoringResourceKind = "workflow-definition" | "activity-definition-graph";

export interface StudioWorkflowDesignerPanelProps<TContext = unknown> {
  context: TContext;
}

export interface StudioWorkflowDesignerPanelContribution<TContext = unknown> {
  id: string;
  title: string;
  side: StudioWorkflowDesignerPanelSide;
  order?: number;
  /**
   * Resource hosts this panel supports. Omission preserves the pre-existing workflow-only contract;
   * extensions must opt in before they can receive an Activity Definition graph context.
   */
  supportedResourceKinds?: StudioGraphAuthoringResourceKind[];
  component: ComponentType<StudioWorkflowDesignerPanelProps<TContext>>;
}

/** Optional module canvas; the contributing module owns its document protocol and context. */
export interface StudioWorkflowDesignerCanvasContribution extends StudioBackendAwareContribution {
  id: string;
  title: string;
  order?: number;
  protocol: { id: string; version: number };
  supportedResourceKinds: StudioGraphAuthoringResourceKind[];
  supportedStructures: { kind: string; schemaVersions: string[] }[];
  load(): Promise<{ default: ComponentType<{ context: unknown }> }>;
}

/** Per-user preference; never part of a workflow or activity document. */
export interface StudioCanvasEditorPreferenceStore {
  load(): Promise<string | null>;
  save(editorId: string): Promise<void>;
}

export interface StudioWorkflowContextConnection {
  source: string;
  target: string;
  sourcePort?: string;
  targetPort?: string;
}

export interface StudioFeatureAreaNavLeaf extends StudioBackendAwareContribution {
  id?: string;
  title: string;
  path: string;
  iconColor?: string;
  /** Module-owned icon, forwarded to the navigation contribution. */
  icon?: StudioNavigationContribution["icon"];
  placeholder?: boolean;
  placement?: StudioNavigationPlacement;
  parentId?: string;
  childDisplay?: StudioNavigationContribution["childDisplay"];
  viewLabel?: string;
  order?: number;
  requiresFeature?: StudioNavigationRequirement;
  requiresRole?: StudioNavigationRequirement;
  requiresPermission?: StudioNavigationRequirement;
}

export interface StudioFeatureAreaNavParent extends StudioBackendAwareContribution {
  id?: string;
  title: string;
  path: string;
  iconColor?: string;
  /** Module-owned icon, forwarded to the navigation contribution. */
  icon?: StudioNavigationContribution["icon"];
  items: StudioFeatureAreaNavLeaf[];
  placement?: StudioNavigationPlacement;
  parentId?: string;
  childDisplay?: StudioNavigationContribution["childDisplay"];
  viewLabel?: string;
  order?: number;
  requiresFeature?: StudioNavigationRequirement;
  requiresRole?: StudioNavigationRequirement;
  requiresPermission?: StudioNavigationRequirement;
}

export type StudioFeatureAreaNavContribution = StudioFeatureAreaNavLeaf | StudioFeatureAreaNavParent;

export interface StudioFeatureAreaRouteContribution extends StudioBackendAwareContribution {
  id: string;
  path: string;
  label: string;
  component: ComponentType<StudioRouteComponentProps>;
  workspace?: StudioRouteWorkspaceOptions;
}

export interface StudioFeatureAreaContribution {
  id: string;
  title: string;
  description?: string;
  navGroup?: string;
  ownedPaths: string[];
  required?: boolean;
  defaultEnabled?: boolean;
  order?: number;
  nav: StudioFeatureAreaNavContribution;
  routes: StudioFeatureAreaRouteContribution[];
}

export interface StudioSettingDescriptor {
  name: string;
  displayName: string;
  description?: string | null;
  category?: string | null;
  group?: string | null;
  clrType?: string | null;
  jsonType?: string | null;
  required: boolean;
  defaultValue?: unknown;
  secret: boolean;
  sensitive: boolean;
  restartRequired: boolean;
  advanced: boolean;
  experimental: boolean;
  uiHint?: string | null;
  optionsProvider?: string | null;
  options: StudioSettingOptionDescriptor[];
}

export interface StudioSettingOptionDescriptor {
  label: string;
  value: unknown;
  description?: string | null;
}

export interface StudioSettingEditorProps {
  setting: StudioSettingDescriptor;
  value: unknown;
  disabled?: boolean;
  onChange(value: unknown): void;
}

export interface StudioSettingEditorContribution {
  id: string;
  /** The editor owns its label, help and field presentation. Omit for legacy editors. */
  presentsField?: boolean;
  order?: number;
  supports(setting: StudioSettingDescriptor): boolean;
  component: ComponentType<StudioSettingEditorProps>;
}

export type StudioActivityKind = "Action" | "Trigger" | "Job" | "Task" | string;
export type StudioActivityPortType = "Embedded" | "Flow" | string;

export interface StudioActivityPropertyDescriptor {
  name: string;
  typeName: string;
  displayName?: string | null;
  description?: string | null;
  order?: number;
  category?: string | null;
  isBrowsable?: boolean | null;
  isSynthetic?: boolean;
}

export type StudioActivityInputOptionValue = string | number | boolean;

export interface StudioActivityInputOption {
  label: string;
  value: StudioActivityInputOptionValue;
}

export interface StudioActivityInputOptionsProviderDescriptor {
  key: string;
  dependsOn: string[];
}

export type StudioDictionaryKeyComparison = "ordinal" | "ordinalIgnoreCase";

export interface StudioActivityInputDictionarySpecifications {
  keyComparison?: StudioDictionaryKeyComparison;
  keyLabel?: string;
  valueLabel?: string;
  keyPlaceholder?: string;
  valuePlaceholder?: string;
}

/** Known input-editor metadata plus an open bag for module-specific specifications. */
export interface StudioActivityInputUISpecifications extends Record<string, unknown> {
  dictionary?: StudioActivityInputDictionarySpecifications;
  options?: StudioActivityInputOption[];
  optionsProvider?: StudioActivityInputOptionsProviderDescriptor;
}

/**
 * Collection shape of an input's CLR type, reported by the authoring catalog (elsa-foundation#945).
 * When present with a collection value, `typeName` is the element-type alias and this field selects the
 * list/dictionary editor; when absent (older backends) the editor falls back to parsing `typeName`.
 */
export type StudioActivityCollectionKind = "Single" | "Array" | "List" | "HashSet" | "Dictionary" | (string & {});

export interface StudioActivityInputDescriptor extends StudioActivityPropertyDescriptor {
  /** Stable identity used to correlate authored bindings and runtime input evidence. */
  referenceKey?: string | null;
  /** Presentation tier from the activity catalog; unknown values remain forward-compatible. */
  tier?: string | null;
  /** Whether the activity requires this input at runtime; independent of its presentation tier. */
  isRequired?: boolean | null;
  /** Collection shape of the CLR type (elsa-foundation#945); absent on older backends. */
  collectionKind?: StudioActivityCollectionKind | null;
  isWrapped?: boolean;
  uiHint?: string | null;
  defaultValue?: unknown;
  defaultSyntax?: string | null;
  isReadOnly?: boolean | null;
  storageDriverType?: string | null;
  uiSpecifications?: StudioActivityInputUISpecifications | null;
  /** Activity-declared: the value must not be shown or logged. Absent on older backends. */
  isSensitive?: boolean | null;
  /** Activity-declared: accepts only a Secret Reference. Implies isSensitive. Absent on older backends. */
  isCredential?: boolean | null;
  /** Activity-declared: the required connection type. Absent on older backends. */
  connectionType?: string | null;
  /**
   * Set when the input is a variable reference (spec 1231 FR-022): `Read` for a `ReadOnlyVariableReference<T>`,
   * `ReadWrite` for a `VariableReference<T>`. `typeName` is then the value type, and the input binds only a declared
   * variable with the `Variable` syntax. Absent for ordinary inputs and on older backends.
   */
  variableAccess?: StudioVariableAccess | null;
}

export type StudioVariableAccess = "Read" | "ReadWrite" | (string & {});

export function readActivityInputOptionsProvider(input: StudioActivityInputDescriptor): StudioActivityInputOptionsProviderDescriptor | null {
  const value = input.uiSpecifications?.optionsProvider;
  if (!value || typeof value !== "object") return null;
  const record = value as unknown as Record<string, unknown>;
  if (typeof record.key !== "string" || record.key.trim().length === 0) return null;
  return {
    key: record.key,
    dependsOn: Array.isArray(record.dependsOn) ? record.dependsOn.filter((item): item is string => typeof item === "string") : []
  };
}

export interface StudioActivityOutputDescriptor extends StudioActivityPropertyDescriptor {
  /** Stable identity used to correlate output captures with the activity's published contract. */
  referenceKey?: string | null;
}

export interface StudioActivityPortDescriptor {
  name: string;
  referenceKey?: string | null;
  displayName?: string | null;
  type: StudioActivityPortType;
  isBrowsable?: boolean | null;
}

/** Optional activity-type metadata that labels and orders property categories in the inspector. */
export interface StudioActivityPropertyGroupDescriptor {
  category: string;
  label?: string;
  order?: number;
}

export interface StudioActivityCustomProperties extends Record<string, unknown> {
  propertyGroups?: StudioActivityPropertyGroupDescriptor[];
}

export interface StudioActivityDescriptor {
  typeName: string;
  namespace?: string;
  name?: string;
  version?: number;
  category?: string;
  displayName?: string | null;
  description?: string | null;
  icon?: string | null;
  iconName?: string | null;
  iconColor?: string | null;
  kind?: StudioActivityKind;
  inputs: StudioActivityInputDescriptor[];
  outputs: StudioActivityOutputDescriptor[];
  ports: StudioActivityPortDescriptor[];
  customProperties?: StudioActivityCustomProperties;
  constructionProperties?: Record<string, unknown>;
  isContainer?: boolean;
  isBrowsable?: boolean;
  isStart?: boolean;
  isTerminal?: boolean;
  /** The activity type is marked `[AccessesUndeclaredVariables]` (spec 1231 FR-026): it may write any visible variable. */
  accessesUndeclaredVariables?: boolean;
  /** Explicit C# free-name access cannot be narrowed by analysis of an activity's script input. */
  declaresAccessesUndeclaredVariables?: boolean;
  /** Independent native workflow-state capability, refined by a script body when present. */
  accessesWorkflowState?: boolean;
  declaresAccessesWorkflowState?: boolean;
}

export type StudioExpressionEditingMode = "literal" | "text" | "structured" | "reference";

export interface StudioExpressionDescriptor {
  type: string;
  displayName?: string | null;
  description?: string | null;
  editingMode: StudioExpressionEditingMode;
}

/**
 * Whether an editor renders a whole property value ("element", the default) or a single element of a
 * collection-typed property ("collection"). The property panel resolves collection-typed inputs in
 * "collection" scope first (so an editor can own the entire collection, e.g. a multi-select); when no
 * collection-scoped editor claims it, each repeater row is resolved in "element" scope.
 */
export type StudioActivityPropertyEditorScope = "element" | "collection";

export interface StudioActivityPropertyEditorContext {
  activity: unknown;
  /** The node id of the activity being edited, so an editor can tell one activity from the next. Absent on older hosts. */
  activityId?: string | null;
  /** Current literal input values keyed by descriptor reference key. Masked inputs are excluded. */
  inputValues?: Record<string, unknown>;
  /** Atomically update related literal inputs in one authoring change. Unavailable on older hosts. */
  setLiteralInputs?: (values: Record<string, unknown>) => void;
  expressionDescriptors: StudioExpressionDescriptor[];
  readOnly?: boolean;
  scope?: StudioActivityPropertyEditorScope;
}

/** Module-owned renderer for a pinned, server-validated user-task form integration. */
export interface StudioUserTaskFormProps {
  form: unknown;
  value: Record<string, unknown>;
  readOnly: boolean;
  errors?: Record<string, string>;
  onChange(value: Record<string, unknown>): void;
}
export interface StudioUserTaskFormContribution extends StudioBackendAwareContribution {
  id: string;
  provider: string;
  component: ComponentType<StudioUserTaskFormProps>;
}

export type StudioUserTaskFieldValueKind = "string" | "number" | "boolean" | "object" | "array" | "any";

/** Stable field data shared by module renderers and property editors. */
export interface StudioUserTaskFieldDefinition {
  key: string;
  label: string;
  kind: string;
  required: boolean;
  readOnly: boolean;
  help?: string;
  controlId?: string;
  configuration?: Record<string, unknown>;
  minimum?: number;
  maximum?: number;
  maxLength?: number;
  choices?: string[];
  presentation?: { display: string; trueLabel?: string; falseLabel?: string; unansweredLabel?: string };
  mustBeTrue?: boolean;
}

/** Module-owned field renderer props; Forms continues to own validation, required and read-only semantics. */
export interface StudioUserTaskFieldControlRenderProps {
  field: StudioUserTaskFieldDefinition;
  id: string;
  disabled: boolean;
  required: boolean;
  value: unknown;
  error?: string;
  onChange(value: unknown): void;
}

/** A field control may edit only its field's custom configuration and type-specific settings. */
export interface StudioUserTaskFieldControlEditorProps {
  field: StudioUserTaskFieldDefinition;
  disabled?: boolean;
  onChange(field: unknown): void;
}

/** Module-owned user-task field control, shared by the designer, preview and recipient form. */
export interface StudioUserTaskFieldControlContribution extends StudioBackendAwareContribution {
  /** Stable namespaced identity with a major contract version, e.g. `acme.rating/1`. */
  id: string;
  label: string;
  /** Response JSON value kind (for example `string`, `number`, or `boolean`). */
  valueKind: StudioUserTaskFieldValueKind;
  /** Legacy field kind this contribution can render without persisted control metadata. */
  legacyKind?: string;
  order?: number;
  icon?: ReactNode;
  propertiesLabel?: string;
  /** Set when the renderer provides its own accessible label, e.g. a radio fieldset legend. */
  ownsFieldLabel?: boolean;
  createField(fields: readonly StudioUserTaskFieldDefinition[]): StudioUserTaskFieldDefinition;
  component: ComponentType<StudioUserTaskFieldControlRenderProps>;
  propertiesEditor?: ComponentType<StudioUserTaskFieldControlEditorProps>;
  validateConfiguration?(configuration: unknown): string[];
}

export interface StudioActivityPropertyEditorProps {
  descriptor: StudioActivityInputDescriptor;
  value: unknown;
  disabled?: boolean;
  context: StudioActivityPropertyEditorContext;
  onChange(value: unknown): void;
  /** Reports only whether this mounted editor currently has a local blocking error. */
  onValidationChange?: (hasError: boolean) => void;
}

export interface StudioActivityPropertyEditorGroupInput {
  descriptor: StudioActivityInputDescriptor;
  /** Literal value, or the expression value for a non-literal syntax. */
  value: unknown;
  syntax: string;
  /** Kept separately so an empty expression remains distinguishable from a missing assignment. */
  expressionValue?: unknown;
  readOnly: boolean;
}

export interface StudioActivityPropertyEditorGroupProps {
  inputs: StudioActivityPropertyEditorGroupInput[];
  context: StudioActivityPropertyEditorContext;
  disabled: boolean;
  /** Renders the host's regular syntax and expression editor for one input in this group. */
  renderExpressionEditor(inputKey: string): ReactNode;
  /** Updates one literal input; use context.setLiteralInputs for related atomic changes. */
  onChange(inputKey: string, value: unknown): void;
  onValidationChange?: (hasError: boolean) => void;
}

/** Designer-side issue a property or expression editor can contribute to the draft validation surface. */
export interface StudioDraftValidationIssue {
  type: string;
  message: string;
  path?: string | null;
  severity?: "Error" | "Warning" | string | null;
}

/** Host context so a collector can match the same activity its editor `supports`, not a coincidental property name. */
export interface StudioDraftValidationContext {
  typeName?: string | null;
  inputs?: StudioActivityInputDescriptor[];
}

export interface StudioActivityPropertyEditorContribution extends StudioBackendAwareContribution {
  id: string;
  /** Explicitly advertises hints safe to author on a custom activity input. Omit context-specific hints. */
  authoringUiHints?: readonly {
    value: string;
    label: string;
    /** Restrict by the advertised contract type's default editor (lower case). */
    defaultEditors?: readonly string[];
    collectionKinds?: readonly string[];
  }[];
  /** The editor presents its descriptor label in its own shared field. */
  presentsField?: boolean;
  /** Groups this input's row with adjacent rows from contributions declaring the same group id. */
  propertyGroup?: {
    id: string;
    label: string;
    description?: string;
    /** Input keys required before the group component replaces its individual rows. */
    inputKeys?: string[];
    /** Keeps sibling inputs unchanged when an expression editor changes this group. */
    preserveSiblingOnExpression?: boolean;
    component?: ComponentType<StudioActivityPropertyEditorGroupProps>;
  };
  order?: number;
  /** Declares that all local blocking errors are reported through onValidationChange, or that none exist. */
  supportsValidationReporting?: true;
  /**
   * Optional designer-side checks for the whole activity, used by the workflow canvas footer and
   * Review & publish. Omission means this contribution does not add draft-validation issues.
   */
  collectDraftValidation?(activity: unknown, context?: StudioDraftValidationContext): StudioDraftValidationIssue[] | Promise<StudioDraftValidationIssue[]>;
  /**
   * When true, this contribution reads other inputs of the activity (`context.activity`, `inputValues`).
   * The properties panel then refreshes its row when a sibling input changes; other rows keep their memo.
   */
  readsActivityContext?: true;
  supports(descriptor: StudioActivityInputDescriptor, context: StudioActivityPropertyEditorContext): boolean;
  component: ComponentType<StudioActivityPropertyEditorProps>;
}

/** Open, persisted metadata describing one declared workflow-run input type. */
export interface StudioWorkflowRunInputTypeMetadata extends Record<string, unknown> {
  alias: string;
  collectionKind: string;
}

/** Declarative option consumed by the Workflows module's enum contribution factory. */
export interface StudioWorkflowRunInputEnumOption extends Record<string, unknown> {
  /** Stable draft value used by the picker. */
  value: string;
  label?: string;
  /** Optional value placed on the execution wire payload; `value` is used when omitted. */
  wireValue?: unknown;
}

/** The stable subset of a workflow input exposed to run-input editor contributions. */
export interface StudioWorkflowRunInputDescriptor extends Record<string, unknown> {
  referenceKey: string;
  name: string;
  displayName: string;
  description: string;
  type: StudioWorkflowRunInputTypeMetadata;
  isRequired?: boolean;
}

export interface StudioWorkflowRunInputEditorContext {
  input: StudioWorkflowRunInputDescriptor;
  draft: string;
}

export interface StudioWorkflowRunInputEditorControlProps {
  id: string;
  "aria-label": string;
  "aria-describedby"?: string;
  "aria-invalid": boolean;
  "aria-required": boolean;
}

export interface StudioWorkflowRunInputEditorProps extends StudioWorkflowRunInputEditorContext {
  disabled?: boolean;
  controlProps: StudioWorkflowRunInputEditorControlProps;
  onChange(draft: string): void;
}

/**
 * Contributes a complete run-input editing boundary. A contribution owns its visible control,
 * draft validation, and conversion to the value placed on the execution wire payload.
 */
export interface StudioWorkflowRunInputEditorContribution {
  id: string;
  order?: number;
  supports(input: StudioWorkflowRunInputDescriptor): boolean;
  component: ComponentType<StudioWorkflowRunInputEditorProps>;
  validate(context: StudioWorkflowRunInputEditorContext): string | undefined;
  serialize(context: StudioWorkflowRunInputEditorContext): unknown;
}

/** JSON-only configuration exchanged with a standalone trigger's optional editor. */
export type StudioTriggerConfigurationValue = null | boolean | number | string | StudioTriggerConfigurationValue[] | { [key: string]: StudioTriggerConfigurationValue };
export interface StudioTriggerConfigurationFinding { code: string; message: string; field?: string; inputName?: string }
export interface StudioTriggerConfigurationEditorProps {
  readonly typeKey: string;
  readonly schemaVersion: string;
  readonly configuration: Readonly<Record<string, StudioTriggerConfigurationValue>>;
  readonly disabled: boolean;
  readonly findings: readonly StudioTriggerConfigurationFinding[];
  /** Reports the full configuration; preserved fields must remain in the returned value. */
  onChange(configuration: Record<string, StudioTriggerConfigurationValue>): void;
}
/** Props accepted by a module-contributed standalone trigger type icon. Use `currentColor` so theme tokens apply. */
export type StudioTriggerTypeIconComponent = ComponentType<{ size?: number; className?: string; "aria-hidden"?: boolean }>;
/** Semantic accent token key for standalone trigger type UI cards and badges. */
export type StudioTriggerTypeAccent = "blue" | "violet" | "teal" | "amber" | "pink" | "neutral";
/** Pure UI presentation metadata for a standalone trigger type (card icon, summary, category, ordering). */
export interface StudioTriggerTypePresentationMetadata {
  displayName?: string;
  description?: string;
  icon?: StudioTriggerTypeIconComponent;
  accent?: StudioTriggerTypeAccent;
  category?: string;
  order?: number;
}
/** Pure UI presentation only. Supplies no trigger, schema, graph or execution authority. */
export interface StudioTriggerTypePresentationContribution extends StudioBackendAwareContribution, StudioTriggerTypePresentationMetadata {
  id: string;
  /** Matches the backend TriggerTypeDescriptor.typeKey when targeting a concrete trigger type. */
  typeKey?: string;
  /** Optional schemaVersion filter when presentation differs across schema versions. */
  schemaVersion?: string;
  /** Optional family fallback matcher (e.g. "Http", "Event", "Timer", "Cron") when typeKey is omitted. */
  family?: string;
}
/** Pure configuration authoring only. This contribution supplies no trigger, graph or execution authority. */
export interface StudioTriggerConfigurationEditorContribution extends StudioBackendAwareContribution {
  id: string;
  typeKey: string;
  schemaVersion: string;
  component: ComponentType<StudioTriggerConfigurationEditorProps>;
  /** Optional UI presentation metadata co-located with this trigger configuration editor. */
  presentation?: StudioTriggerTypePresentationMetadata;
}

/** A backend-discovered trigger mode available while driving a workflow Test Run. */
export interface StudioTestRunModeDescriptor extends Record<string, unknown> {
  modeId: string;
  label: string;
  description?: string;
  isDefault?: boolean;
  configurationVersion?: number;
  /** Safe JSON Schema for the user-supplied stimulus value. */
  configurationSchema?: unknown;
  /** Read-only module context, such as a resolved route or authored schedule. */
  configuration?: unknown;
}

/** One eligible, backend-validated workflow start option. */
export interface StudioTestRunOptionDescriptor extends Record<string, unknown> {
  optionId: string;
  driverId?: string | null;
  nodeId: string;
  label: string;
  isAvailable?: boolean;
  reason?: string | null;
  configuration?: unknown;
  modes: StudioTestRunModeDescriptor[];
}

/** One active, module-supported wait on a workflow Test Run execution. */
export interface StudioTestRunWaitDescriptor extends Record<string, unknown> {
  waitId: string;
  nodeId: string;
  label: string;
  driverId?: string | null;
  isAvailable: boolean;
  reason?: string | null;
  modes: StudioTestRunModeDescriptor[];
}

/** Opaque module-owned action returned by a Test Run preparation response. */
export interface StudioTestRunDriverAction extends Record<string, unknown> {
  kind: string;
  /** Server-resolved path from the API origin; includes the deployment PathBase when one is configured. */
  relativeUrl?: string;
  method?: string;
  details?: unknown;
}

export interface StudioTestStimulusEditorContext {
  option: StudioTestRunOptionDescriptor;
  mode: StudioTestRunModeDescriptor;
  draft: string;
}

export interface StudioTestStimulusControlProps {
  id: string;
  "aria-label": string;
  "aria-describedby"?: string;
  "aria-invalid": boolean;
}

export interface StudioTestStimulusEditorProps extends StudioTestStimulusEditorContext {
  disabled?: boolean;
  controlProps: StudioTestStimulusControlProps;
  onChange(draft: string): void;
}

export interface StudioTestStimulusActionContext {
  backend: StudioEndpointContext;
  option: StudioTestRunOptionDescriptor;
  mode: StudioTestRunModeDescriptor;
  action: StudioTestRunDriverAction;
  data: unknown;
  editorDraft: string;
}

export interface StudioTestStimulusActionResult extends Record<string, unknown> {
  kind: string;
}

export interface StudioTestStimulusResultProps {
  action: StudioTestRunDriverAction;
  result: StudioTestStimulusActionResult;
}

/**
 * Edits a module's one-off trigger data and may execute a prepared module action through Studio's
 * authenticated backend transport. Match on stable driver/mode identifiers, not workflow activity types.
 */
export interface StudioTestStimulusEditorContribution {
  id: string;
  order?: number;
  startLabel?: string;
  actionLabel?: string;
  supports(context: Omit<StudioTestStimulusEditorContext, "draft">): boolean;
  component: ComponentType<StudioTestStimulusEditorProps>;
  validate(context: StudioTestStimulusEditorContext): string | undefined;
  serialize(context: StudioTestStimulusEditorContext): unknown;
  executeAction?(context: StudioTestStimulusActionContext): Promise<StudioTestStimulusActionResult>;
  actionResultComponent?: ComponentType<StudioTestStimulusResultProps>;
}

export type StudioExpressionEditorSurface = "inline" | "expanded";

/** A stable, editor-engine-neutral identity for one authored expression. */
export interface StudioExpressionDocument {
  id: string;
  uri: string;
  draftId: string;
  activityId: string;
  propertyKey: string;
  expressionType: string;
  source: string;
  sourceVersion: number;
  contextVersion?: string;
}

export type StudioExpressionToolingState =
  | "ready"
  | "supported-empty"
  | "unavailable"
  | "unauthorized"
  | "incompatible"
  | "stale"
  | "canceled";
export const expressionEditorSessionEndedEvent = "elsa:expression-editor-session-ended";
export const expressionToolingAuthorizationRevokedEvent = "elsa:expression-tooling-authorization-revoked";
export const expressionToolingAuthorizationRestoredEvent = "elsa:expression-tooling-authorization-restored";
export type StudioExpressionSymbolKind = "value" | "function" | "filter" | "tag" | "namespace" | "member" | "keyword";
export type StudioExpressionValueShapeKind = "unknown" | "scalar" | "object" | "collection" | "callable";

export interface StudioExpressionToolingCapabilities {
  highlighting: boolean;
  completion: boolean;
  hover: boolean;
  signatures: boolean;
  formatting: boolean;
  localDiagnostics: boolean;
  semanticValidation: boolean;
}

export interface StudioExpressionToolingDescriptor {
  expressionType: string;
  moduleId: string;
  moduleVersion: string;
  contractMinVersion: number;
  contractMaxVersion: number;
  capabilities: StudioExpressionToolingCapabilities;
  catalogVersion?: string;
  permissionRevision?: string;
  hostPolicyRevision?: string;
}

export interface StudioExpressionPosition {
  line: number;
  column: number;
}

export interface StudioExpressionRange {
  start: StudioExpressionPosition;
  end: StudioExpressionPosition;
}

export interface StudioExpressionSignatureParameter {
  name: string;
  documentation?: string;
  shapeId?: string;
  optional?: boolean;
}

export interface StudioExpressionSignature {
  label: string;
  documentation?: string;
  returnShapeId?: string;
  parameters: StudioExpressionSignatureParameter[];
}

/** Metadata-only symbol. It intentionally never includes a runtime value or evaluated source. */
export interface StudioExpressionSymbol {
  id: string;
  name: string;
  kind: StudioExpressionSymbolKind;
  documentation?: string;
  shapeId?: string;
  parentId?: string;
  sortText?: string;
  signatures?: StudioExpressionSignature[];
}

export interface StudioExpressionValueShapeMember {
  name: string;
  documentation?: string;
  shapeId: string;
}

export interface StudioExpressionValueShape {
  id: string;
  kind: StudioExpressionValueShapeKind;
  displayName?: string;
  nullable: boolean;
  scalarType?: string;
  elementShapeId?: string;
  additionalMembers?: boolean;
  members: StudioExpressionValueShapeMember[];
}

/** Permission-filtered, language-neutral design-time facts for an expression location. */
export interface StudioExpressionAuthoringContext {
  version: string;
  catalogVersion?: string;
  permissionRevision?: string;
  hostPolicyRevision?: string;
  capabilities?: StudioExpressionToolingCapabilities;
  expectedResultType?: string;
  expectedResultShape?: StudioExpressionValueShape;
  target?: StudioExpressionSymbol;
  rootSymbols?: StudioExpressionSymbol[];
  workflowInputs: StudioExpressionSymbol[];
  visibleVariables: StudioExpressionSymbol[];
  visibleActivityOutputs: StudioExpressionSymbol[];
  shapeReferences?: string[];
}

export interface StudioExpressionToolingResult<T> {
  state: StudioExpressionToolingState;
  contractVersion: number;
  expressionType: string;
  moduleVersion?: string;
  catalogVersion?: string;
  contextVersion?: string;
  data?: T;
}

export interface StudioExpressionSymbolCatalogPage {
  symbols: StudioExpressionSymbol[];
  nextCursor?: string;
}

export interface StudioExpressionValidationDiagnostic {
  severity: StudioExpressionEditorDiagnosticSeverity;
  code?: string;
  message: string;
  range?: StudioExpressionRange;
  documentId: string;
  sourceVersion: number;
  contextVersion: string;
  catalogVersion?: string;
}

export interface StudioExpressionValidationResult {
  documentId: string;
  sourceVersion: number;
  contextVersion: string;
  diagnostics: StudioExpressionValidationDiagnostic[];
}

export interface StudioExpressionCompletionItem {
  label: string;
  detail?: string;
  documentation?: string;
  insertText?: string;
  kind?: StudioExpressionSymbolKind;
}

export interface StudioExpressionCompletionResult {
  items: StudioExpressionCompletionItem[];
}

export interface StudioExpressionHoverResult {
  contents: string;
  range?: StudioExpressionRange;
}

export interface StudioExpressionToolingClient {
  describe(signal?: AbortSignal): Promise<StudioExpressionToolingResult<StudioExpressionToolingDescriptor[]>>;
  getCatalog(document: StudioExpressionDocument, authoringContext: StudioExpressionAuthoringContext, query?: string, cursor?: string, signal?: AbortSignal): Promise<StudioExpressionToolingResult<StudioExpressionSymbolCatalogPage>>;
  getValueShape(document: StudioExpressionDocument, authoringContext: StudioExpressionAuthoringContext, shapeId: string, signal?: AbortSignal): Promise<StudioExpressionToolingResult<StudioExpressionValueShape>>;
  getAuthoringContext(document: StudioExpressionDocument, state: unknown, signal?: AbortSignal): Promise<StudioExpressionToolingResult<StudioExpressionAuthoringContext>>;
  getCompletions(document: StudioExpressionDocument, authoringContext: StudioExpressionAuthoringContext, position: StudioExpressionPosition, signal?: AbortSignal): Promise<StudioExpressionToolingResult<StudioExpressionCompletionResult>>;
  getHover(document: StudioExpressionDocument, authoringContext: StudioExpressionAuthoringContext, position: StudioExpressionPosition, signal?: AbortSignal): Promise<StudioExpressionToolingResult<StudioExpressionHoverResult>>;
  validate(document: StudioExpressionDocument, authoringContext: StudioExpressionAuthoringContext, signal?: AbortSignal): Promise<StudioExpressionToolingResult<StudioExpressionValidationResult>>;
  invalidateAuthorization(revisions?: { permissionRevision?: string; hostPolicyRevision?: string }): void;
  /** Permanently stops source-aware requests for this workflow-lifetime client. */
  revokeAuthorization?(): void;
  /** Allows a freshly authenticated session to establish new permission-scoped tooling context. */
  restoreAuthorization?(): void;
  dispose(): void;
}

export interface StudioExpressionEditorContext {
  syntax: string;
  surface: StudioExpressionEditorSurface;
  descriptor: StudioActivityInputDescriptor;
  activity: unknown;
  expressionDescriptors: StudioExpressionDescriptor[];
  readOnly?: boolean;
  /** Optional while older hosts and generic editors remain supported. */
  document?: StudioExpressionDocument;
  /** Optional, permission-filtered design-time facts for the active expression. */
  authoringContext?: StudioExpressionToolingResult<StudioExpressionAuthoringContext>;
  /** Optional host-owned semantic validation result for the current document version. */
  validation?: StudioExpressionToolingResult<StudioExpressionValidationResult>;
  /** Optional engine-neutral transport owned by the workflow host. */
  tooling?: StudioExpressionToolingClient;
  /** Workflow-editor lifetime scope used to isolate and dispose engine history. */
  editorSessionScope?: string;
  /** Notifies the host that this editor surface became the active tooling target. */
  onFocus?(): void;
  /** Requests immediate validation when editing focus leaves the surface. */
  onBlur?(): void;
}

/** Optional installed syntax adapter. The workflow host does not parse member-access syntax. */
export interface StudioExpressionReferenceFix {
  from: number;
  to: number;
  current: string;
  replacement: string;
}

export interface StudioExpressionSourceInsertion {
  render(request: { namespace?: "args" | "variables"; alias: string; memberPath: readonly string[]; source: string; selection: { anchor: number; head: number } }):
    { supported: true; insert: string; /** UTF-16 positions relative to the inserted text. */ selection?: { anchor: number; head: number } } | { supported: false; reason: string };
  /** Finds direct argument references for which the host can supply an unambiguous replacement. */
  findArgumentFixes?(source: string, resolve: (name: string) => { namespace: "args" | "variables"; name: string } | undefined):
    StudioExpressionReferenceFix[];
}
/** Ephemeral editor state never enters the authored workflow document. */
export interface StudioExpressionEditorBookmark { restore(): void }
export interface StudioExpressionEditorSnapshot {
  readonly source: string;
  readonly selection: Readonly<{ anchor: number; head: number }>;
}
export interface StudioExpressionEditorController {
  capture(): StudioExpressionEditorSnapshot | null;
  apply(edit: { expected: StudioExpressionEditorSnapshot; range?: { from: number; to: number }; insert: string; historyValue: unknown; selection?: { anchor: number; head: number } }): boolean;
}
export interface StudioExpressionEditorEdit {
  historyValue: unknown;
  origin: "input" | "insertion" | "undo" | "redo";
  before: StudioExpressionEditorBookmark;
  after: StudioExpressionEditorBookmark;
}
export interface StudioExpressionDocumentEditing {
  interactionActive?: boolean;
  /** Immutable JSON owner data apart from source text. */
  historyValue: unknown;
  onController(controller: StudioExpressionEditorController | null): void;
}

export interface StudioExpressionEditorProps {
  actions?: ReactNode;
  descriptor: StudioActivityInputDescriptor;
  syntax: string;
  value: unknown;
  disabled?: boolean;
  initialFocus?: boolean;
  context: StudioExpressionEditorContext;
  documentEditing?: StudioExpressionDocumentEditing;
  onChange(value: unknown, edit?: StudioExpressionEditorEdit): void;
  /** Requests the host to reveal the same document in its expanded editor surface. */
  onExpand?(): void;
  /** Reports only whether this mounted editor currently has a local blocking error. */
  onValidationChange?: (hasError: boolean) => void;
}

export type StudioExpressionEditorDiagnosticSeverity = "info" | "warning" | "error";

export interface StudioExpressionEditorDiagnostic {
  severity?: StudioExpressionEditorDiagnosticSeverity;
  code?: string;
  message: string;
  origin?: "local" | "semantic";
  range?: StudioExpressionRange;
  documentId?: string;
  sourceVersion?: number;
  contextVersion?: string;
  catalogVersion?: string;
}

export interface StudioExpressionEditorMetadata {
  displayName?: string;
  installHint?: string;
  packageId?: string;
  /** Editor-owned capabilities composed with, but never attributed to, the server descriptor. */
  toolingCapabilities?: Partial<StudioExpressionToolingCapabilities>;
}

export type StudioExpressionSourceRendererSurface = "compact" | "expanded";

/** Authorized, read-only authored expression source supplied by the owning feature module. */
export interface StudioExpressionSourceRendererContext {
  expressionType: string;
  value: unknown;
  metadata: Readonly<Record<string, unknown>>;
  isSensitive: boolean;
  surface: StudioExpressionSourceRendererSurface;
}

export interface StudioExpressionSourceRendererProps {
  context: StudioExpressionSourceRendererContext;
}

export interface StudioExpressionSourceRenderer {
  compact: ComponentType<StudioExpressionSourceRendererProps>;
  expanded: ComponentType<StudioExpressionSourceRendererProps>;
}

export interface StudioExpressionResultType {
  alias: string;
  collectionKind?: string | null;
}

export interface StudioExpressionResultDiagnostic {
  message: string;
  /** A source-only edit with UTF-16 offsets into the analyzed source. */
  fix?: { from: number; to: number; replacement: string; label: string };
}

/** The editor host offers type facts for bound parameters. The language owns result inference and edits. */
export interface StudioExpressionResultCheck {
  check(request: {
    source: string;
    expectedType: StudioExpressionResultType;
    resolveParameterType(name: string, memberPath: readonly string[]): Promise<StudioExpressionResultType | undefined>;
  }): Promise<StudioExpressionResultDiagnostic | undefined>;
}

export interface StudioExpressionEditorContribution extends StudioBackendAwareContribution {
  sourceInsertion?: StudioExpressionSourceInsertion;
  resultCheck?: StudioExpressionResultCheck;
  id: string;
  /** Language-owned proof that adding an unrelated lexical variable preserves this authored expression. */
  variableAdditionPreservation?: {
    language: string;
    revision: string;
    allows(expression: Readonly<Record<string, unknown>>): boolean;
  };

  /** Language-owned proof that all reads use explicit parameters and survive a closed reusable boundary. */
  reusableBoundaryPreservation?: {
    language: string;
    revision: string;
    allows(expression: Readonly<Record<string, unknown>>): boolean;
  };
  /** The inline editor presents its descriptor caption in its own shared field. */
  presentsField?: boolean;
  order?: number;
  supports(context: StudioExpressionEditorContext): boolean;
  surfaces: Partial<Record<StudioExpressionEditorSurface, ComponentType<StudioExpressionEditorProps>>>;
  /**
   * When true, this contribution reads sibling activity values (for example a Decision pin).
   * The properties panel then invalidates this row when other activity inputs change.
   */
  readsActivityContext?: true;
  /** Creates a valid empty value when authoring switches to this expression syntax. */
  createDefaultValue?(context: StudioExpressionEditorContext): unknown;
  /**
   * Optional designer-side checks for the whole activity, used by the workflow canvas footer and
   * Review & publish. Omission means this contribution does not add draft-validation issues.
   */
  collectDraftValidation?(activity: unknown, context?: StudioDraftValidationContext): StudioDraftValidationIssue[] | Promise<StudioDraftValidationIssue[]>;
  diagnostics?(context: StudioExpressionEditorContext, value: unknown): StudioExpressionEditorDiagnostic[];
  metadata?: StudioExpressionEditorMetadata;
  /** Optional semantic rendering for authorized authored source, selected through this contribution's supports policy. */
  sourceRenderer?: StudioExpressionSourceRenderer;
}

export type StudioWeaverMode = "explain" | "build" | "troubleshoot" | "operate" | "administer";
export type StudioWeaverSensitivity = "public" | "internal" | "sensitive" | "secret-redacted";
export type StudioWeaverCapabilityKind = "answer" | "context" | "prompt-starter" | "proposal" | "action";
export type StudioWeaverRisk = "read-only" | "review-required" | "destructive" | "admin";
export type StudioWeaverToolInvocationMode = "read-only" | "direct" | "proposal" | "privileged";
export type StudioWeaverToolAvailabilityStatus = "available" | "disabled" | "policy-denied" | "unavailable";

export interface StudioWeaverSurface {
  route: string;
  resourceType?: string;
  resourceId?: string;
  selection?: unknown;
}

export interface StudioWeaverContextRequest {
  surface: StudioWeaverSurface;
  mode?: StudioWeaverMode;
  sessionId?: string;
  signal?: AbortSignal;
}

/** Backend payload enums retain camelCase wire spelling; presentation may normalize labels. */
export type StudioWeaverContextOrigin = "clientSnapshot" | "resourceData" | "authoritativeRead" | "installedGuidance";
export type StudioWeaverExecutionLocation = "server" | "clientWorkingState";
export type StudioWeaverEffectScope = "clientWorkingState" | "serverPersisted";
export type StudioWeaverPreparedRisk = "readOnly" | "reviewRequired" | "destructive" | "admin";
export type StudioWeaverClientOutcome = "applied" | "refused" | "uncertain";

/** Module-defined data is opaque to the shell and provider transports. */
export interface StudioWeaverPayload<TData = unknown> {
  typeId: string;
  schemaVersion: string;
  data: TData;
}

/** Identifies an originating registry and module/editor lifetime; it grants no authority. */
export interface StudioWeaverClientBinding {
  clientId: string;
  generationId: string;
}

export interface StudioWeaverContextAttachment {
  id: string;
  source: string;
  sourceId?: string;
  label: string;
  contentType: string;
  sensitivity: StudioWeaverSensitivity;
  scope: string;
  content?: unknown;
  summary?: string;
  references?: Record<string, string>;
  moduleId?: string;
  schemaVersion?: string;
  target?: StudioWeaverResourceTarget | null;
  /** Caller values are input to installed backend admission, never self-asserted trust. */
  origin?: StudioWeaverContextOrigin;
  client?: StudioWeaverClientBinding | null;
  weaverScopes?: string[];
}

export interface StudioWeaverContributionDiagnostic {
  contributorId: string;
  code: string;
  message: string;
  required: boolean;
}

export interface StudioWeaverContextCollection {
  attachments: StudioWeaverContextAttachment[];
  diagnostics: StudioWeaverContributionDiagnostic[];
}

export interface StudioWeaverContextProviderContribution extends StudioBackendAwareContribution {
  id: string;
  moduleId?: string;
  displayName: string;
  order?: number;
  surfaces: string[];
  sensitivity: StudioWeaverSensitivity;
  required?: boolean;
  collect(context: StudioWeaverContextRequest): Promise<StudioWeaverContextCollection | StudioWeaverContextAttachment[]>;
}

export interface StudioWeaverPromptStarterContribution extends StudioBackendAwareContribution {
  id: string;
  moduleId?: string;
  label: string;
  prompt: string;
  surfaces: string[];
  order?: number;
  requiredCapabilities?: string[];
}

export interface StudioWeaverCapabilityContribution extends StudioBackendAwareContribution {
  id: string;
  moduleId?: string;
  displayName: string;
  description: string;
  kind: StudioWeaverCapabilityKind;
  risk: StudioWeaverRisk;
  surfaces: string[];
  requiredPermissions?: string[];
}

export interface StudioWeaverActionContribution extends StudioBackendAwareContribution {
  id: string;
  capabilityId: string;
  displayName: string;
  description: string;
  risk: Exclude<StudioWeaverRisk, "read-only">;
  surfaces: string[];
  proposalSchema: unknown;
}

export interface StudioWeaverToolAvailability {
  status: StudioWeaverToolAvailabilityStatus;
  reason?: string;
}

export interface StudioWeaverToolSlotContribution extends StudioBackendAwareContribution {
  id: string;
  moduleId?: string;
  displayName: string;
  description?: string;
  order?: number;
  surfaces: string[];
  invocationModes?: StudioWeaverToolInvocationMode[];
}

export interface StudioWeaverToolContractContribution extends StudioBackendAwareContribution {
  id: string;
  slotId: string;
  moduleId?: string;
  displayName: string;
  description: string;
  order?: number;
  surfaces: string[];
  inputSchema: unknown;
  resourceTargetSchema: unknown;
  resultSchema: unknown;
  risk: StudioWeaverRisk;
  requiredPermissions?: string[];
  availability?: StudioWeaverToolAvailability;
  invocationModes: StudioWeaverToolInvocationMode[];
  resultRendererIds?: string[];
  contractVersion?: string;
  executionLocation?: StudioWeaverExecutionLocation;
  /** Invoked only for a matching backend-prepared, explicitly reviewed client request. */
  executeClient?(invocation: StudioWeaverPreparedInvocation, signal?: AbortSignal): Promise<StudioWeaverClientExecutionResult>;
  /**
   * Preview (#3441): the owning module's report, before anything is dispatched, of whether the invocation's exact
   * unsaved target (for example its editor and working generation) still exists in this page. Anything other than
   * `available`, or a failure to answer, refuses the operation with zero effect and the module's reason; nothing is
   * reconstructed. A module that omits it is dispatched as before, and its `executeClient` may still refuse.
   */
  clientTargetAvailability?(invocation: StudioWeaverPreparedInvocation, signal?: AbortSignal): StudioWeaverToolAvailability | Promise<StudioWeaverToolAvailability>;
}

export interface StudioWeaverResourceTarget {
  moduleId: string;
  resourceType: string;
  resourceId: string | null;
  revision: string | null;
  displayName?: string;
  route?: string;
  summary?: string;
}

/** Frozen server preparation; callback code must not replace target, arguments or approval digest. */
export interface StudioWeaverPreparedInvocation {
  invocationId: string;
  sessionId: string;
  turnId: string;
  toolCallId: string;
  toolName: string;
  toolContractVersion: string;
  moduleId: string;
  actorId: string;
  tenantId: string;
  target: StudioWeaverResourceTarget | null;
  arguments: unknown;
  approvalDigest: string;
  risk: StudioWeaverPreparedRisk;
  preview: StudioWeaverPayload;
  executionLocation: StudioWeaverExecutionLocation;
  requiresApproval: boolean;
  client: StudioWeaverClientBinding | null;
  expiresAt: string;
}

/** Observed module outcome. Returning from a dispatch call alone does not prove application. */
export interface StudioWeaverClientExecutionResult {
  outcome: StudioWeaverClientOutcome;
  summary: string;
  after?: StudioWeaverResourceTarget | null;
  result?: StudioWeaverPayload | null;
}

export interface StudioWeaverClientAcknowledgement extends StudioWeaverClientExecutionResult {
  client: StudioWeaverClientBinding;
  approvalDigest: string;
}

export interface StudioWeaverEffectReceipt {
  invocationId: string;
  before: StudioWeaverResourceTarget;
  after: StudioWeaverResourceTarget;
  scope: StudioWeaverEffectScope;
  evidence: StudioWeaverPayload;
}

export interface StudioWeaverToolResult {
  toolCallId: string;
  toolName: string;
  succeeded: boolean;
  content: string;
  payload?: StudioWeaverPayload | null;
  receipt?: StudioWeaverEffectReceipt | null;
}

export interface StudioWeaverResultRendererProps {
  proposal: unknown;
  resourceTarget?: StudioWeaverResourceTarget;
  result: unknown;
  resultType?: string;
  preparedInvocation?: StudioWeaverPreparedInvocation;
  toolResult?: StudioWeaverToolResult;
}

export interface StudioWeaverResultRendererContribution extends StudioBackendAwareContribution {
  id: string;
  /** The contributing module. Unless `resourceModuleIds` is set, it is also the resource module whose results this presents. */
  moduleId?: string;
  displayName: string;
  order?: number;
  /**
   * The resource modules whose results this renderer presents, when they differ from the contributing module. When set,
   * the host matches a result's resource module against these instead of `moduleId`; when absent, behaviour is unchanged.
   */
  resourceModuleIds?: string[];
  resourceTypes?: string[];
  resultTypes?: string[];
  schemaVersions?: string[];
  component: ComponentType<StudioWeaverResultRendererProps>;
  supports?(props: StudioWeaverResultRendererProps): boolean;
}

/**
 * An interactive control the resource-owning module shows beside whichever renderer presents a result type, for an
 * action only that module can perform (for example a designer-history Undo of a change it applied). The host renders
 * every matching control after the renderer; a control renders nothing when it has nothing to offer.
 */
export interface StudioWeaverResultControlContribution extends StudioBackendAwareContribution {
  id: string;
  moduleId?: string;
  displayName: string;
  order?: number;
  /** The resource modules whose results this control acts on; `moduleId` when absent. */
  resourceModuleIds?: string[];
  resultTypes: string[];
  schemaVersions?: string[];
  component: ComponentType<StudioWeaverResultRendererProps>;
}

/** Whether a renderer or control presents results of a resource module, by `resourceModuleIds` when set, else `moduleId`. */
export function presentsResourceModule(contribution: { moduleId?: string; resourceModuleIds?: string[] }, resourceModuleId: string | null | undefined): boolean {
  if (contribution.resourceModuleIds) return !!resourceModuleId && contribution.resourceModuleIds.includes(resourceModuleId);
  return !contribution.moduleId || contribution.moduleId === resourceModuleId;
}

export interface StudioWeaverRegistry extends StudioWeaverPromptDispatcher {
  /** Stable per registry instance; modules pair it with a private editor generation. */
  readonly clientId: string;
  readonly promptActions: StudioContributionRegistry<StudioWeaverPromptActionContribution>;
  readonly providerAvailability: StudioAiProviderAvailability;
  readonly contextProviders: StudioContributionRegistry<StudioWeaverContextProviderContribution>;
  readonly promptStarters: StudioContributionRegistry<StudioWeaverPromptStarterContribution>;
  readonly capabilities: StudioContributionRegistry<StudioWeaverCapabilityContribution>;
  readonly actions: StudioContributionRegistry<StudioWeaverActionContribution>;
  readonly toolSlots: StudioContributionRegistry<StudioWeaverToolSlotContribution>;
  readonly toolContracts: StudioContributionRegistry<StudioWeaverToolContractContribution>;
  readonly resultRenderers: StudioContributionRegistry<StudioWeaverResultRendererContribution>;
  /** Optional, additive: hosts that predate result controls omit it, so contributors guard its use. */
  readonly resultControls?: StudioContributionRegistry<StudioWeaverResultControlContribution>;
}

export type StudioAiPromptMode = "enqueue" | "steer";
export type StudioAiPromptPlacement = "shell" | "toolbar" | "inspector" | "empty-state" | "field-adornment" | "selection";
export type StudioAiToolMutability = "read-only" | "proposal" | "administrative";
export type StudioAiToolDangerLevel = "low" | "medium" | "high" | "critical";
export type StudioAiTenantBehavior = "tenant-scoped" | "host-scoped" | "cross-tenant-denied";
export type StudioAiProposalStatus = "draft" | "validated" | "blocked" | "approved" | "rejected" | "applied" | "expired";

export interface StudioWeaverPromptRequest {
  message: string;
  agent?: string | null;
  mode?: StudioAiPromptMode;
  attachments?: StudioWeaverContextAttachment[];
  source?: {
    moduleId?: string;
    actionId?: string;
    label?: string;
  };
  /**
   * Correlation id set by a caller that wants the assistant's completed response routed back to it
   * via {@link StudioAiPromptDispatcher.onPromptResult}. Omit for fire-and-forget prompts.
   */
  requestId?: string;
}

/** The completed outcome of a prompt dispatched with a {@link StudioAiPromptRequest.requestId}. */
export interface StudioWeaverPromptResult {
  requestId: string;
  status: "completed" | "cancelled" | "failed";
  /** The assistant's final message text (empty for cancelled/failed turns). */
  text: string;
  /** True when the originating Weaver session is in an autonomous mode (Autopilot), so callers may apply without asking. */
  autoApply?: boolean;
}

export interface StudioWeaverPromptActionContribution<TContext = unknown> extends StudioBackendAwareContribution {
  id: string;
  label: string;
  description?: string;
  moduleId?: string;
  order?: number;
  placement: StudioAiPromptPlacement;
  contextKind: string;
  createPrompt(context: TContext): StudioWeaverPromptRequest | null;
}

/** Compatibility names for callers migrating to the canonical Weaver dispatcher. */
export type StudioAiPromptRequest = StudioWeaverPromptRequest;
export type StudioAiPromptResult = StudioWeaverPromptResult;
export type StudioAiPromptActionContribution<TContext = unknown> = StudioWeaverPromptActionContribution<TContext>;

export type StudioDialogTone = "default" | "danger";
export type StudioDialogKind = "confirm" | "prompt" | "alert";

export interface StudioConfirmOptions {
  title?: string;
  message: string;
  confirmLabel?: string;
  cancelLabel?: string;
  tone?: StudioDialogTone;
}

export interface StudioPromptOptions extends Omit<StudioConfirmOptions, "tone"> {
  defaultValue?: string;
  placeholder?: string;
}

export type StudioAlertOptions = Omit<StudioConfirmOptions, "tone" | "cancelLabel">;

export interface StudioDialogApi {
  /** Resolves to true when confirmed, false when cancelled/dismissed. */
  confirm(options: StudioConfirmOptions): Promise<boolean>;
  /** Resolves to the entered string, or null when cancelled/dismissed. */
  prompt(options: StudioPromptOptions): Promise<string | null>;
  /** Resolves when acknowledged/dismissed. */
  alert(options: StudioAlertOptions): Promise<void>;
}

export type StudioDialogResult = boolean | string | null;

/** A dialog request as surfaced to the host UI. The pending promise is owned by the controller. */
export interface StudioDialogRequest {
  id: number;
  kind: StudioDialogKind;
  title?: string;
  message: string;
  confirmLabel?: string;
  cancelLabel?: string;
  tone?: StudioDialogTone;
  defaultValue?: string;
  placeholder?: string;
}

export interface StudioDialogController {
  readonly api: StudioDialogApi;
  subscribe(listener: (request: StudioDialogRequest | null) => void): () => void;
  getCurrent(): StudioDialogRequest | null;
  respond(id: number, result: StudioDialogResult): void;
  /** Settle every pending dialog as cancelled. Used when the dialog surface tears down so callers never hang. */
  cancelAll(): void;
}

export const studioSlotIds = {
  shell: "studio.shell",
  featureAreas: "studio.feature-areas",
  navigation: "studio.navigation",
  routes: "studio.routes",
  dashboardWidgets: "studio.dashboard.widgets",
  dashboardRecordLinks: "studio.dashboard.record-links",
  homeSections: "studio.home.sections",
  panels: "studio.panels",
  toolbarActions: "studio.toolbar.actions",
  activityDefinitionCollectionActions: "workflow.activity-definitions.collection-actions",
  activityEditors: "workflow.activity.editors",
  propertyEditors: "workflow.activity.property-editors",
  userTaskForms: "user-task.form-renderers",
  userTaskFieldControls: "user-task.field-controls",
  expressionEditors: "workflow.expression-editors",
  workflowRunInputEditors: "workflow.run-input.editors",
  triggerConfigurationEditors: "workflow.trigger.configuration-editors",
  triggerTypePresentations: "workflow.trigger.type-presentations",
  workflowTestStimulusEditors: "workflow.test-stimulus.editors",
  workflowRunRelatedLinks: "workflow.run.related-links",
  incidentRootCauseProviders: "workflow.incident.root-cause-providers",
  settingEditors: "studio.setting-editors",
  weaverContextProviders: "studio.weaver.context-providers",
  weaverPromptStarters: "studio.weaver.prompt-starters",
  weaverPromptActions: "studio.weaver.prompt-actions",
  weaverCapabilities: "studio.weaver.capabilities",
  weaverActions: "studio.weaver.actions",
  weaverToolSlots: "studio.weaver.tool-slots",
  weaverToolContracts: "studio.weaver.tool-contracts",
  weaverResultRenderers: "studio.weaver.result-renderers",
  weaverResultControls: "studio.weaver.result-controls",
  workflowDesignerNodeRenderers: "workflow.designer.node-renderers",
  workflowDesignerToolboxItems: "workflow.designer.toolbox-items",
  workflowDesignerPanels: "workflow.designer.panels",
  workflowDesignerCanvasEditors: "workflow.designer.canvas-editors",
  diagnostics: "studio.diagnostics",
  diagnosticsWidgets: "studio.diagnostics.widgets"
} as const;

export type StudioSlotId = typeof studioSlotIds[keyof typeof studioSlotIds];
export type StudioSlotOwnerKind = "host" | "module";

export interface StudioSlotOwnerDescriptor {
  kind: StudioSlotOwnerKind;
  id: string;
  moduleId?: string;
}

export interface StudioSlotDefinition {
  id: StudioSlotId | string;
  kind: string;
  owner: StudioSlotOwnerDescriptor;
  title?: string;
  parentId?: StudioSlotId | string;
}

export type StudioContributionAvailabilityState = "available" | "hidden" | "unavailable";
export type StudioContributionAvailabilitySource = "slot-owner" | "host-policy" | "module" | "feature" | "runtime";

export interface StudioContributionAvailability {
  state: StudioContributionAvailabilityState;
  reason?: string;
  source?: StudioContributionAvailabilitySource;
}

export interface StudioContributionComposition<T> {
  contribution: T;
  slot: StudioSlotDefinition;
  availability: StudioContributionAvailability;
  order: number;
  stableKey: string;
}

export interface StudioContributionPolicyContext<T> {
  contribution: T;
  slot: StudioSlotDefinition;
  context?: unknown;
}

export type StudioContributionDecision = boolean | StudioContributionAvailability | null | undefined;
export type StudioSlotOwnerRule<T> = (context: StudioContributionPolicyContext<T>) => StudioContributionDecision;
export type StudioHostContributionPolicy<T> = (context: StudioContributionPolicyContext<T>) => StudioContributionDecision;

export interface StudioContributionListOptions<T> {
  context?: unknown;
  disabledModuleIds?: string[];
  disabledFeatureIds?: string[];
  hostPolicy?: StudioHostContributionPolicy<T>;
  includeUnavailable?: boolean;
  includeHidden?: boolean;
}

export interface CreateStudioContributionRegistryOptions<T> {
  slot?: StudioSlotDefinition;
  slotOwner?: StudioSlotOwnerRule<T>;
  hostPolicy?: StudioHostContributionPolicy<T>;
  getOrder?(contribution: T): number | undefined;
  getStableKey?(contribution: T): string | undefined;
}

export const studioSlots = {
  shell: defineStudioSlot({id:studioSlotIds.shell,kind:"shell",title:"Shell",owner:hostSlotOwner()}),
  featureAreas: defineStudioSlot({ id: studioSlotIds.featureAreas, kind: "feature-area", title: "Feature areas", owner: hostSlotOwner() }),
  navigation: defineStudioSlot({ id: studioSlotIds.navigation, kind: "navigation", title: "Navigation", owner: hostSlotOwner() }),
  routes: defineStudioSlot({ id: studioSlotIds.routes, kind: "route", title: "Routes", owner: hostSlotOwner() }),
  dashboardWidgets: defineStudioSlot({ id: studioSlotIds.dashboardWidgets, kind: "dashboard-widget", title: "Dashboard widgets", owner: hostSlotOwner() }),
  dashboardRecordLinks: defineStudioSlot({ id: studioSlotIds.dashboardRecordLinks, kind: "dashboard-record-link", title: "Dashboard record links", owner: hostSlotOwner() }),
  homeSections: defineStudioSlot({ id: studioSlotIds.homeSections, kind: "home-section", title: "Home sections", owner: hostSlotOwner() }),
  panels: defineStudioSlot({ id: studioSlotIds.panels, kind: "panel", title: "Panels", owner: hostSlotOwner() }),
  toolbarActions: defineStudioSlot({ id: studioSlotIds.toolbarActions, kind: "toolbar-action", title: "Toolbar actions", owner: hostSlotOwner() }),
  activityDefinitionCollectionActions: defineStudioSlot({ id: studioSlotIds.activityDefinitionCollectionActions, kind: "toolbar-action", title: "Activity Definitions collection actions", owner: moduleSlotOwner("Elsa.Studio.Workflows") }),
  activityEditors: defineStudioSlot({ id: studioSlotIds.activityEditors, kind: "activity-editor", title: "Activity editors", owner: hostSlotOwner() }),
  userTaskForms: defineStudioSlot({ id: studioSlotIds.userTaskForms, kind: "user-task-form-renderer", title: "User task form renderers", owner: hostSlotOwner() }),
  userTaskFieldControls: defineStudioSlot({ id: studioSlotIds.userTaskFieldControls, kind: "user-task-field-control", title: "User task field controls", owner: hostSlotOwner() }),
  propertyEditors: defineStudioSlot({ id: studioSlotIds.propertyEditors, kind: "property-editor", title: "Activity property editors", owner: hostSlotOwner() }),
  expressionEditors: defineStudioSlot({ id: studioSlotIds.expressionEditors, kind: "expression-editor", title: "Expression editors", owner: hostSlotOwner() }),
  workflowRunInputEditors: defineStudioSlot({ id: studioSlotIds.workflowRunInputEditors, kind: "workflow-run-input-editor", title: "Workflow run input editors", owner: hostSlotOwner() }),
  triggerConfigurationEditors: defineStudioSlot({ id: studioSlotIds.triggerConfigurationEditors, kind: "trigger-configuration-editor", title: "Trigger configuration editors", owner: hostSlotOwner() }),
  triggerTypePresentations: defineStudioSlot({ id: studioSlotIds.triggerTypePresentations, kind: "trigger-type-presentation", title: "Trigger type presentations", owner: hostSlotOwner() }),
  workflowTestStimulusEditors: defineStudioSlot({ id: studioSlotIds.workflowTestStimulusEditors, kind: "workflow-test-stimulus-editor", title: "Workflow Test Run stimulus editors", owner: hostSlotOwner() }),
  workflowRunRelatedLinks: defineStudioSlot({ id: studioSlotIds.workflowRunRelatedLinks, kind: "workflow-run-related-link", title: "Workflow run related links", owner: hostSlotOwner() }),
  incidentRootCauseProviders: defineStudioSlot({ id: studioSlotIds.incidentRootCauseProviders, kind: "incident-root-cause-provider", title: "Incident root cause providers", owner: hostSlotOwner() }),
  settingEditors: defineStudioSlot({ id: studioSlotIds.settingEditors, kind: "setting-editor", title: "Setting editors", owner: hostSlotOwner() }),
  weaverContextProviders: defineStudioSlot({ id: studioSlotIds.weaverContextProviders, kind: "weaver-context-provider", title: "Weaver context providers", owner: hostSlotOwner() }),
  weaverPromptStarters: defineStudioSlot({ id: studioSlotIds.weaverPromptStarters, kind: "weaver-prompt-starter", title: "Weaver prompt starters", owner: hostSlotOwner() }),
  weaverPromptActions: defineStudioSlot({ id: studioSlotIds.weaverPromptActions, kind: "weaver-prompt-action", title: "Weaver prompt actions", owner: hostSlotOwner() }),
  weaverCapabilities: defineStudioSlot({ id: studioSlotIds.weaverCapabilities, kind: "weaver-capability", title: "Weaver capabilities", owner: hostSlotOwner() }),
  weaverActions: defineStudioSlot({ id: studioSlotIds.weaverActions, kind: "weaver-action", title: "Weaver actions", owner: hostSlotOwner() }),
  weaverToolSlots: defineStudioSlot({ id: studioSlotIds.weaverToolSlots, kind: "weaver-tool-slot", title: "Weaver tool slots", owner: hostSlotOwner() }),
  weaverToolContracts: defineStudioSlot({ id: studioSlotIds.weaverToolContracts, kind: "weaver-tool-contract", title: "Weaver tool contracts", owner: hostSlotOwner() }),
  weaverResultRenderers: defineStudioSlot({ id: studioSlotIds.weaverResultRenderers, kind: "weaver-result-renderer", title: "Weaver result renderers", owner: hostSlotOwner() }),
  weaverResultControls: defineStudioSlot({ id: studioSlotIds.weaverResultControls, kind: "weaver-result-control", title: "Weaver result controls", owner: hostSlotOwner() }),
  workflowDesignerNodeRenderers: defineStudioSlot({ id: studioSlotIds.workflowDesignerNodeRenderers, kind: "workflow-designer-node-renderer", title: "Workflow designer node renderers", owner: hostSlotOwner() }),
  workflowDesignerToolboxItems: defineStudioSlot({ id: studioSlotIds.workflowDesignerToolboxItems, kind: "workflow-designer-toolbox-item", title: "Workflow designer toolbox items", owner: hostSlotOwner() }),
  workflowDesignerPanels: defineStudioSlot({ id: studioSlotIds.workflowDesignerPanels, kind: "workflow-designer-panel", title: "Workflow designer panels", owner: hostSlotOwner() }),
  workflowDesignerCanvasEditors: defineStudioSlot({ id: studioSlotIds.workflowDesignerCanvasEditors, kind: "workflow-designer-canvas-editor", title: "Workflow canvas editors", owner: moduleSlotOwner("Elsa.Studio.Workflows") }),
  diagnostics: defineStudioSlot({ id: studioSlotIds.diagnostics, kind: "diagnostic", title: "Diagnostics", owner: hostSlotOwner() }),
  diagnosticsWidgets: defineStudioSlot({ id: studioSlotIds.diagnosticsWidgets, kind: "diagnostics-widget", title: "Diagnostics widgets", owner: hostSlotOwner() })
};

export interface StudioContributionRegistry<T> {
  readonly slot: StudioSlotDefinition;
  add(contribution: T): void;
  list(options?: StudioContributionListOptions<T>): T[];
  compose(options?: StudioContributionListOptions<T>): StudioContributionComposition<T>[];
}

export interface StudioDashboardWidgetRegistry extends Omit<StudioContributionRegistry<StudioDashboardWidgetContribution>, "add"> {
  add<TSnapshot = unknown, TSettings = unknown>(contribution: StudioDashboardWidgetContribution<TSnapshot, TSettings>): void;
}

export interface StudioWeaverPromptDispatcher {
  dispatchPrompt(request: StudioWeaverPromptRequest): void;
  onPrompt(listener: (request: StudioWeaverPromptRequest) => void): () => void;
  /** Publishes the completed outcome of a correlated prompt back to interested callers. */
  publishPromptResult(result: StudioWeaverPromptResult): void;
  /** Subscribes to correlated prompt results. Returns an unsubscribe function. */
  onPromptResult(listener: (result: StudioWeaverPromptResult) => void): () => void;
}

export type StudioAiPromptDispatcher = StudioWeaverPromptDispatcher;

/**
 * Observable availability of the AI provider backing Weaver surfaces. The host reports the latest state
 * (from the Weaver bootstrap's provider status); modules subscribe to gate provider-dependent affordances
 * — e.g. disabling an AI-only action with an explanatory tooltip when the provider is not configured.
 * Defaults to available so affordances stay enabled until the host reports otherwise.
 */
export interface StudioAiProviderAvailability {
  get(): boolean;
  /** Reports the latest provider availability; notifies subscribers only when the value changes. */
  set(available: boolean): void;
  /** Subscribes to availability changes; the listener is invoked immediately with the current value. Returns an unsubscribe function. */
  subscribe(listener: (available: boolean) => void): () => void;
}

/** Compatibility facade: contribution registration is exclusively on api.weaver. */
export type StudioAiContributionApi = StudioWeaverPromptDispatcher;

export interface ElsaStudioHostContext extends StudioEndpointContext {
  hostVersion: string;
  sdkVersion: string;
}

export interface ElsaStudioBackendContext extends StudioEndpointContext {
}

export interface StudioWorkflowRuntimeSettings {
  autosaveEnabledByDefault?: boolean;
}

export interface StudioActivityDefinitionRecoverySettings {
  enabled?: boolean;
  ttlMinutes?: number;
}

export interface StudioActivityDefinitionRuntimeSettings {
  localRecovery?: StudioActivityDefinitionRecoverySettings;
}

export interface StudioRuntimeIdentity {
  subject?: string | null;
  tenantId?: string | null;
}

export interface StudioRuntimeSettings {
  hostId?: string;
  workflows?: StudioWorkflowRuntimeSettings;
  activityDefinitions?: StudioActivityDefinitionRuntimeSettings;
  identity?: StudioRuntimeIdentity;
  attention?: {
    hostApiEnabled?: boolean;
  };
  dashboard?: {
    defaultRefreshIntervalMs?: number;
    widgetTimeoutMs?: number;
    pinnedWidgetIds?: string[];
  };
  /** Loaded module ids and capabilities. Home widgets with `requiresFeature` consult this list. */
  enabledFeatures?: readonly string[];
}

export const studioNavigationGuardReleasedEvent = "elsa:studio-navigation-guard-released";

/** Signal that a draft or write guard may have released a queued host lifecycle reset. */
export function notifyStudioNavigationGuardReleased() {
  if (typeof window !== "undefined") window.dispatchEvent(new Event(studioNavigationGuardReleasedEvent));
}

export const studioNavigationRequestedEvent = "elsa:studio-navigation-requested";

/**
 * Why the host asks a navigation guard. `navigate` replaces the current screen, `close` closes the
 * workspace tab that shows it, and `probe` only asks whether the screen holds unsaved or pending work:
 * a guard prevents default to report it and must not show UI or change state for a probe.
 */
export type StudioNavigationIntent = "navigate" | "close" | "probe";

export interface StudioNavigationRequest {
  fromPath: string;
  toPath: string;
  /** Absent on requests from hosts that predate workspace tabs; treat it as `navigate`. */
  intent?: StudioNavigationIntent;
  /** Register a shared-dialog decision. A synchronous probe or legacy host cannot defer its action. */
  confirmWith?(review: () => Promise<boolean>): void;
}

function dispatchNavigationRequest(detail: StudioNavigationRequest) {
  return typeof window === "undefined" || window.dispatchEvent(new CustomEvent<StudioNavigationRequest>(studioNavigationRequestedEvent, {
    cancelable: true, detail
  }));
}

export function requestStudioNavigation(fromPath: string, toPath: string, intent: StudioNavigationIntent = "navigate") {
  return dispatchNavigationRequest({ fromPath, toPath, intent });
}

let latestNavigationReview = 0;

/** Synchronous guards keep ordinary navigation immediate. A newer action supersedes a pending review. */
export function reviewStudioNavigation(fromPath: string, toPath: string, intent: StudioNavigationIntent = "navigate"): boolean | Promise<boolean> {
  if (intent === "probe") return requestStudioNavigation(fromPath, toPath, intent);
  const generation = ++latestNavigationReview;
  const reviews: Array<() => Promise<boolean>> = [];
  if (!dispatchNavigationRequest({ fromPath, toPath, intent, confirmWith: review => reviews.push(review) })) return false;
  if (!reviews.length) return true;
  return (async () => {
    try {
      for (const review of reviews) {
        if (generation !== latestNavigationReview || !await review()) return false;
      }
      return generation === latestNavigationReview;
    } catch { return false; }
  })();
}

/** Carry out an immediate decision in the current event or observe a deferred one once it settles. */
export function settleStudioNavigationReview(review: boolean | Promise<boolean>, decide: (allowed: boolean) => void) {
  if (typeof review === "boolean") decide(review);
  else void review.then(decide);
}

export interface StudioActivityDefinitionLayoutRecord {
  nodeId: string;
  data: unknown;
}

export interface StudioActivityNodePresentationRecord {
  nodeId: string;
  displayName?: string | null;
  description?: string | null;
}

export interface StudioActivityDefinitionImplementationState {
  payload: unknown;
  layout: StudioActivityDefinitionLayoutRecord[];
  activityPresentation?: StudioActivityNodePresentationRecord[];
}

export type StudioActivityDiagnosticSeverity = "Error" | "Warning" | "Info";

export interface StudioActivityDiagnosticSubject {
  kind: string;
  id: string;
  definitionId?: string | null;
  versionId?: string | null;
  revision?: number | null;
}

export interface StudioActivityDependencyPathItem {
  definitionId: string;
  versionId: string;
  version: string;
  templateHash: string;
}

export interface StudioActivityNodeOrigin {
  kind: string;
  id: string;
}

export interface StudioActivityDiagnosticLocation {
  providerKey?: string | null;
  jsonPointer?: string | null;
  referenceKey?: string | null;
  nodeOrigin?: StudioActivityNodeOrigin[] | null;
  dependencyPath?: StudioActivityDependencyPathItem[] | null;
}

export interface StudioActivityDiagnostic {
  code: string;
  severity: StudioActivityDiagnosticSeverity;
  message: string;
  subject: StudioActivityDiagnosticSubject;
  location?: StudioActivityDiagnosticLocation | null;
  remediation?: string | null;
  metadata: Record<string, string>;
}

export type StudioActivityDiagnosticFocusResult =
  | { kind: "focused"; announcement: string }
  | { kind: "unsupported"; announcement: string };

export interface StudioActivityDiagnosticFocusRequest {
  location: StudioActivityDiagnosticLocation;
  subject: StudioActivityDiagnosticSubject;
  editorElement: HTMLElement;
}

export interface StudioActivityOutcomeContract {
  referenceKey: string;
  name: string;
  isEmitted: boolean;
  description?: string | null;
}

export interface StudioActivityDefinitionContract {
  contractSchemaVersion: string;
  inputs?: Array<Record<string, unknown> & {
    referenceKey: string;
    name: string;
    displayName?: string | null;
    description?: string | null;
    type?: Record<string, unknown>;
  }>;
  outputs?: Array<Record<string, unknown> & {
    referenceKey: string;
    name: string;
    displayName?: string | null;
    description?: string | null;
    type?: Record<string, unknown>;
    isRequired?: boolean;
  }>;
  outcomes: StudioActivityOutcomeContract[];
}

export interface StudioActivityDefinitionImplementationEditorProps {
  context: StudioEndpointContext;
  definitionId: string;
  draftId: string;
  revision: number;
  providerKey: string;
  providerSchemaVersion: string;
  manifestFingerprint: string;
  contract?: StudioActivityDefinitionContract;
  /** Active public-contract tab; boundary editors show only its corresponding mappings. */
  contractSection?: "inputs" | "outputs" | "outcomes";
  propertyEditors?: StudioActivityPropertyEditorContribution[];
  expressionEditors?: StudioExpressionEditorContribution[];
  graphAuthoringPanels?: StudioWorkflowDesignerPanelContribution[];
  historyResetKey?: string;
  value: StudioActivityDefinitionImplementationState;
  readOnly: boolean;
  onChange(value: StudioActivityDefinitionImplementationState): void;
  /**
   * Optional synchronous parent admission. Return true only after admitting this value against its
   * exact baseline, or false without changing canonical state. Controlled editors require literal
   * true before updating history; the legacy onChange notification is not an acknowledgement.
   */
  tryChange?(value: StudioActivityDefinitionImplementationState, expectedValue: StudioActivityDefinitionImplementationState): boolean;
}

export interface StudioActivityDefinitionImplementationEditorContribution extends StudioBackendAwareContribution {
  id: string;
  providerKey: string;
  providerSchemaVersion: string;
  createInitialImplementation(): StudioActivityDefinitionImplementationState;
  focusDiagnosticLocation?(
    request: StudioActivityDiagnosticFocusRequest
  ): StudioActivityDiagnosticFocusResult | Promise<StudioActivityDiagnosticFocusResult>;
  component: ComponentType<StudioActivityDefinitionImplementationEditorProps>;
  /** Optional provider-owned boundary mappings shown beside the public contract, not on the graph canvas. */
  publicInterfaceComponent?: ComponentType<StudioActivityDefinitionImplementationEditorProps>;
}

/** An authorized, public activity-state projection for the exact selected native occurrence. */
export interface StudioWorkflowRunRelatedLinkContext {
  workflowExecutionId: string;
  activityExecutionId: string;
  executableNodeId: string;
  stateView: { kind: string; version: number; data: unknown };
  /** Canonical native run/occurrence route in the selected backend; safe to retain in a related-run URL. */
  returnTo: string;
}

export interface StudioWorkflowRunRelatedLink {
  id: string;
  label: string;
  /** A Studio-relative route. The host rejects foreign origins/backends and preserves the selected backend. */
  path: string;
}

/** Minimal incident shape passed to root cause providers so they don't depend on the full Workflows module types. */
export interface StudioIncidentStateSummary {
  incidentId: string;
  failureType: string;
  message: string;
  metadata?: Record<string, string>;
  severity: string;
  status: string;
  isBlocking: boolean;
  createdAt: string;
}

export interface StudioIncidentRootCauseProviderContribution extends StudioBackendAwareContribution {
  id: string;
  order?: number;
  /** Failure types this provider handles; empty or absent means all. */
  failureTypes?: readonly string[];
  /** Metadata key prefixes this provider cares about. */
  metadataKeyPrefixes?: readonly string[];
  /** Returns a tailored root cause message, or null to decline. */
  getRootCause(incident: StudioIncidentStateSummary): string | null;
}

export interface StudioWorkflowRunRelatedLinkContribution extends StudioBackendAwareContribution {
  id: string;
  order?: number;
  activityTypes: readonly string[];
  /**
   * Applies to every activity type, so the projected view kind alone decides. For a provider-owned family of user-defined
   * activities whose type keys are not known in advance; the host then reads the state view of every selected activity.
   */
  anyActivityType?: boolean;
  viewKind: string;
  viewVersion: number;
  /** Pure synchronous projection of public reference data; the target route reauthorizes its reads. */
  getLinks(context: StudioWorkflowRunRelatedLinkContext): readonly StudioWorkflowRunRelatedLink[];
}

export interface StudioDashboardRecordLinkCell {
  type: string;
  value: string | null;
  nullReason?: string;
}

export interface StudioDashboardRecordLinkColumn {
  id: string;
  label: string;
  type: string;
  unit?: string;
}

export interface StudioDashboardRecordLinkContext {
  /** Dataset identifier when known (e.g. "elsa.workflows.runs"); undefined when withheld or unspecified. */
  datasetId?: string;
  column: StudioDashboardRecordLinkColumn;
  cell: StudioDashboardRecordLinkCell;
  /** Authorized row values already rendered for the current viewer. */
  row: Readonly<Record<string, StudioDashboardRecordLinkCell>>;
}

export interface StudioDashboardRecordLink {
  /** App-relative Studio path (must start with "/", never a protocol or external URL). */
  path: string;
  /** Optional descriptive tooltip (e.g. "Open workflow run"). */
  title?: string;
  /** Optional short label for secondary actions; cell links keep the exact cell text. */
  label?: string;
}

export interface StudioDashboardRecordLinkContribution extends StudioBackendAwareContribution {
  id: string;
  order?: number;
  /** Optional dataset IDs this contributor handles. Omitting matches any dataset. */
  datasetIds?: readonly string[];
  /** Optional column IDs this contributor handles. Omitting matches any column. */
  columnIds?: readonly string[];
  /** Pure synchronous projection from already-authorized cell/row values; the target route reauthorizes all reads. */
  resolveLink(context: StudioDashboardRecordLinkContext): StudioDashboardRecordLink | null | undefined;
}

export interface ElsaStudioModuleApi {
  readonly connection?: StudioConnectionController;
  readonly shell?: StudioContributionRegistry<StudioShellContribution>;
  readonly backendSession?: StudioBackendSession;
  readonly hostSession?: AuthSession;
  readonly host: ElsaStudioHostContext;
  readonly backend: ElsaStudioBackendContext;
  readonly runtime: StudioRuntimeSettings;
  readonly featureAreas: StudioContributionRegistry<StudioFeatureAreaContribution>;
  readonly navigation: StudioContributionRegistry<StudioNavigationContribution>;
  readonly routes: StudioContributionRegistry<StudioRouteContribution>;
  readonly dashboardWidgets: StudioDashboardWidgetRegistry;
  /** Alias of {@link dashboardWidgets}. Modules should prefer {@link registerHomeWidget}. */
  readonly homeWidgets: StudioDashboardWidgetRegistry;
  /** Fixed Home content above the widget grid. See {@link StudioHomeSectionContribution}. */
  readonly homeSections: StudioContributionRegistry<StudioHomeSectionContribution>;
  /** Optional on older hosts. Modules resolve already-authorized dashboard query cells to Studio deep-links. */
  readonly dashboardRecordLinks?: StudioContributionRegistry<StudioDashboardRecordLinkContribution>;
  readonly diagnosticsWidgets: StudioContributionRegistry<StudioDiagnosticsWidgetContribution>;
  readonly panels: StudioContributionRegistry<StudioPanelContribution>;
  readonly toolbarActions: StudioContributionRegistry<unknown>;
  /** Absent on older hosts. Workflows admits only actions with an available destination. */
  readonly activityDefinitionCollectionActions?: StudioContributionRegistry<StudioActivityDefinitionCollectionActionContribution>;
  readonly activityEditors: StudioContributionRegistry<StudioActivityDefinitionImplementationEditorContribution>;
  readonly propertyEditors: StudioContributionRegistry<StudioActivityPropertyEditorContribution>;
  readonly userTaskForms?: StudioContributionRegistry<StudioUserTaskFormContribution>;
  /** Optional on older hosts; modules should guard before registering or composing field controls. */
  readonly userTaskFieldControls?: StudioContributionRegistry<StudioUserTaskFieldControlContribution>;
  readonly expressionEditors: StudioContributionRegistry<StudioExpressionEditorContribution>;
  /** Available on hosts that support the workflow run-input editor Slot. */
  readonly workflowRunInputEditors?: StudioContributionRegistry<StudioWorkflowRunInputEditorContribution>;
  /** Optional on older hosts; generic backend metadata remains the configuration fallback. */
  readonly triggerConfigurationEditors?: StudioContributionRegistry<StudioTriggerConfigurationEditorContribution>;
  /** Optional on older hosts; modules contribute trigger card icons, descriptions and grouping metadata here. */
  readonly triggerTypePresentations?: StudioContributionRegistry<StudioTriggerTypePresentationContribution>;
  /** Available on hosts that support module-owned workflow Test Run stimulus editors. */
  readonly workflowTestStimulusEditors?: StudioContributionRegistry<StudioTestStimulusEditorContribution>;
  /** Optional on older hosts. Only authorized matching public state views are supplied to contributors. */
  readonly workflowRunRelatedLinks?: StudioContributionRegistry<StudioWorkflowRunRelatedLinkContribution>;
  /** Optional on older hosts. Modules register tailored root cause messages for specific incident types. */
  readonly incidentRootCauseProviders?: StudioContributionRegistry<StudioIncidentRootCauseProviderContribution>;
  readonly settingEditors: StudioContributionRegistry<StudioSettingEditorContribution>;
  readonly weaver: StudioWeaverRegistry;
  readonly workflowDesigner: {
    readonly nodeRenderers: StudioContributionRegistry<unknown>;
    readonly toolboxItems: StudioContributionRegistry<unknown>;
    readonly panels: StudioContributionRegistry<StudioWorkflowDesignerPanelContribution>;
    /** Absent on older hosts; contributions must guard before registering. */
    readonly canvasEditors?: StudioContributionRegistry<StudioWorkflowDesignerCanvasContribution>;
    /** Optional host alias of the standalone `registerActivityIcons` export. Callers must guard when it is missing. */
    registerActivityIcons?: (icons: Record<string, StudioActivityIconComponent | null | undefined>) => void;
  };
  readonly ai: StudioAiContributionApi;
  readonly dialogs: StudioDialogApi;
  /** Host notification service. Optional for hosts built against older SDKs. */
  readonly notifications?: StudioNotificationApi;
  readonly diagnostics: StudioContributionRegistry<StudioModuleDiagnostic>;
}

export type ElsaStudioModule = {register(api: ElsaStudioModuleApi): void | Promise<void>}
  | {initialize(host: StudioModuleHostContext): StudioModuleInstance | Promise<StudioModuleInstance>};

export function defineStudioSlot(definition: StudioSlotDefinition): StudioSlotDefinition {
  return definition;
}

export function hostSlotOwner(id = "studio-host"): StudioSlotOwnerDescriptor {
  return { kind: "host", id };
}

export function moduleSlotOwner(moduleId: string): StudioSlotOwnerDescriptor {
  return { kind: "module", id: moduleId, moduleId };
}

export function createContributionRegistry<T>(options: CreateStudioContributionRegistryOptions<T> = {}): StudioContributionRegistry<T> {
  const contributions: T[] = [];
  const slot = options.slot ?? defineStudioSlot({
    id: "studio.unknown",
    kind: "unknown",
    owner: hostSlotOwner(),
    title: "Unknown contributions"
  });

  return {
    slot,
    add(contribution) {
      contributions.push(contribution);
    },
    list(listOptions) {
      return composeContributions(contributions, slot, options, listOptions).map(item => item.contribution);
    },
    compose(listOptions) {
      return composeContributions(contributions, slot, options, listOptions);
    }
  };
}

export function createDashboardWidgetRegistry(options: Pick<CreateStudioContributionRegistryOptions<unknown>, "hostPolicy"> = {}): StudioDashboardWidgetRegistry {
  // Widget snapshot/settings types are contribution-local. The registry stores them opaquely and the
  // Dashboard host invokes each contribution through its own paired loader/body contract.
  return createContributionRegistry<StudioDashboardWidgetContribution>({ ...options, slot: studioSlots.dashboardWidgets }) as unknown as StudioDashboardWidgetRegistry;
}

/** Shared prompt transport while contribution producers migrate from the legacy AI facade. */
export function createAiContributionApi(): StudioAiContributionApi {
  const listeners = new Set<(request: StudioWeaverPromptRequest) => void>();
  const results = new Set<(result: StudioWeaverPromptResult) => void>();
  return {
    dispatchPrompt(request) { for (const listener of listeners) listener(request); },
    onPrompt(listener) { listeners.add(listener); return () => listeners.delete(listener); },
    publishPromptResult(result) { for (const listener of results) listener(result); },
    onPromptResult(listener) { results.add(listener); return () => results.delete(listener); }
  };
}

export function createWeaverRegistry(options: Pick<CreateStudioContributionRegistryOptions<unknown>, "hostPolicy"> = {}): StudioWeaverRegistry {
  const prompts = createAiContributionApi();
  const listeners = new Set<(available: boolean) => void>();
  let available = true;
  return {
    ...prompts,
    clientId: globalThis.crypto?.randomUUID?.() ?? `studio-${Date.now()}-${Math.random().toString(36).slice(2)}`,
    providerAvailability: {
      get: () => available,
      set(value) { if (value !== available) { available = value; for (const listener of listeners) listener(value); } },
      subscribe(listener) { listeners.add(listener); listener(available); return () => listeners.delete(listener); }
    },
    contextProviders: createContributionRegistry<StudioWeaverContextProviderContribution>({ ...options, slot: studioSlots.weaverContextProviders }),
    promptActions: createContributionRegistry<StudioWeaverPromptActionContribution>({ ...options, slot: studioSlots.weaverPromptActions }),
    promptStarters: createContributionRegistry<StudioWeaverPromptStarterContribution>({ ...options, slot: studioSlots.weaverPromptStarters }),
    capabilities: createContributionRegistry<StudioWeaverCapabilityContribution>({ ...options, slot: studioSlots.weaverCapabilities }),
    actions: createContributionRegistry<StudioWeaverActionContribution>({ ...options, slot: studioSlots.weaverActions }),
    toolSlots: createContributionRegistry<StudioWeaverToolSlotContribution>({ ...options, slot: studioSlots.weaverToolSlots }),
    toolContracts: createContributionRegistry<StudioWeaverToolContractContribution>({ ...options, slot: studioSlots.weaverToolContracts }),
    resultRenderers: createContributionRegistry<StudioWeaverResultRendererContribution>({ ...options, slot: studioSlots.weaverResultRenderers }),
    resultControls: createContributionRegistry<StudioWeaverResultControlContribution>({ ...options, slot: studioSlots.weaverResultControls })
  };
}

export function createDialogController(): StudioDialogController {
  interface QueuedDialogRequest extends StudioDialogRequest {
    settle(result: StudioDialogResult): void;
  }

  const queue: QueuedDialogRequest[] = [];
  const listeners = new Set<(request: StudioDialogRequest | null) => void>();
  let nextId = 1;

  const current = () => queue[0] ?? null;

  const notify = () => {
    const head = current();
    for (const listener of listeners) {
      listener(head);
    }
  };

  function enqueue(request: Omit<QueuedDialogRequest, "id">) {
    queue.push({ ...request, id: nextId++ });
    if (queue.length === 1) {
      notify();
    }
  }

  const api: StudioDialogApi = {
    confirm(options) {
      return new Promise<boolean>(resolve => {
        enqueue({ ...options, kind: "confirm", settle: result => resolve(result === true) });
      });
    },
    prompt(options) {
      return new Promise<string | null>(resolve => {
        enqueue({ ...options, kind: "prompt", settle: result => resolve(typeof result === "string" ? result : null) });
      });
    },
    alert(options) {
      return new Promise<void>(resolve => {
        enqueue({ ...options, kind: "alert", settle: () => resolve() });
      });
    }
  };

  return {
    api,
    subscribe(listener) {
      listeners.add(listener);
      listener(current());
      return () => {
        listeners.delete(listener);
      };
    },
    getCurrent: current,
    respond(id, result) {
      const index = queue.findIndex(request => request.id === id);
      if (index === -1) {
        return;
      }

      const [request] = queue.splice(index, 1);
      request.settle(result);
      if (index === 0) {
        notify();
      }
    },
    cancelAll() {
      if (queue.length === 0) {
        return;
      }

      const pending = queue.splice(0);
      for (const request of pending) {
        request.settle(request.kind === "prompt" ? null : false);
      }
      notify();
    }
  };
}

function composeContributions<T>(
  contributions: T[],
  slot: StudioSlotDefinition,
  registryOptions: CreateStudioContributionRegistryOptions<T>,
  listOptions: StudioContributionListOptions<T> = {}
) {
  return contributions
    .map((contribution, index) => ({
      contribution,
      slot,
      availability: resolveContributionAvailability(contribution, slot, registryOptions, listOptions),
      order: registryOptions.getOrder?.(contribution) ?? getContributionOrder(contribution),
      stableKey: registryOptions.getStableKey?.(contribution) ?? getContributionStableKey(contribution, index),
      index
    }))
    .filter(item => shouldIncludeContribution(item.availability, listOptions))
    .sort((left, right) => left.order - right.order || left.stableKey.localeCompare(right.stableKey) || left.index - right.index)
    .map(({ index: _index, ...item }) => item);
}

function resolveContributionAvailability<T>(
  contribution: T,
  slot: StudioSlotDefinition,
  registryOptions: CreateStudioContributionRegistryOptions<T>,
  listOptions: StudioContributionListOptions<T>
): StudioContributionAvailability {
  const policyContext = { contribution, slot, context: listOptions.context };
  const slotDecision = normalizeContributionDecision(registryOptions.slotOwner?.(policyContext), "slot-owner");
  if (slotDecision.state !== "available") {
    return slotDecision;
  }

  const moduleId = getStringProperty(contribution, "moduleId");
  if (moduleId && listOptions.disabledModuleIds?.includes(moduleId)) {
    return { state: "hidden", reason: `Module ${moduleId} is disabled.`, source: "module" };
  }

  const featureId = getStringProperty(contribution, "featureId");
  if (featureId && listOptions.disabledFeatureIds?.includes(featureId)) {
    return { state: "hidden", reason: `Feature ${featureId} is disabled.`, source: "feature" };
  }

  const runtimeAvailability = normalizeContributionDecision(readContributionAvailability(contribution, listOptions.context), "runtime");
  const registryPolicyDecision = normalizeContributionDecision(registryOptions.hostPolicy?.(policyContext), "host-policy");
  if (registryPolicyDecision.state !== "available") {
    return registryPolicyDecision;
  }

  const listPolicyDecision = normalizeContributionDecision(listOptions.hostPolicy?.(policyContext), "host-policy");
  if (listPolicyDecision.state !== "available") {
    return listPolicyDecision;
  }

  return runtimeAvailability;
}

function normalizeContributionDecision(
  decision: StudioContributionDecision,
  source: StudioContributionAvailabilitySource
): StudioContributionAvailability {
  if (decision === false) {
    return { state: "hidden", source };
  }

  if (decision && typeof decision === "object") {
    // Runtime decisions may arrive as a { status, reason } shape rather than StudioContributionAvailability;
    // the double assertion is needed because TS rejects a direct conversion from the narrowed union member.
    const record = decision as unknown as Record<string, unknown>;

    if (!("state" in record) && typeof record.status === "string") {
      return {
        state: record.status === "available" ? "available" : "unavailable",
        reason: typeof record.reason === "string" ? record.reason : undefined,
        source
      };
    }

    return { ...decision, source: decision.source ?? source };
  }

  return { state: "available" };
}

function readContributionAvailability(contribution: unknown, context: unknown): StudioContributionDecision {
  if (!isRecord(contribution) || !("availability" in contribution)) {
    return true;
  }

  const availability = contribution.availability;
  return typeof availability === "function" ? availability(context) : availability as StudioContributionDecision;
}

function shouldIncludeContribution(availability: StudioContributionAvailability, options: { includeHidden?: boolean; includeUnavailable?: boolean }) {
  if (availability.state === "available") {
    return true;
  }

  if (availability.state === "hidden") {
    return options.includeHidden === true;
  }

  return options.includeUnavailable === true;
}

function getContributionOrder(contribution: unknown) {
  const order = getNumberProperty(contribution, "order");
  return order ?? 500;
}

function getContributionStableKey(contribution: unknown, index: number) {
  if (!isRecord(contribution)) {
    return `_${index.toString().padStart(4, "0")}`;
  }

  for (const key of ["id", "name", "label", "title", "path"]) {
    const value = contribution[key];
    if (typeof value === "string" && value.length > 0) {
      return value;
    }
  }

  return `_${index.toString().padStart(4, "0")}`;
}

function getStringProperty(value: unknown, key: string) {
  if (!isRecord(value)) {
    return undefined;
  }

  const property = value[key];
  return typeof property === "string" ? property : undefined;
}

function getNumberProperty(value: unknown, key: string) {
  if (!isRecord(value)) {
    return undefined;
  }

  const property = value[key];
  return typeof property === "number" ? property : undefined;
}

function isRecord(value: unknown): value is Record<string, unknown> {
  return typeof value === "object" && value !== null;
}

export function createEndpointContext(baseUrl: string, options: { headers?: HeadersInit } = {}): StudioEndpointContext {
  return {
    baseUrl,
    headers: options.headers,
    http: createHttpClient(baseUrl, options.headers)
  };
}

/**
 * Options for {@link createHttpClient}. `fetch` and `applyTimeout` are seams that decorating clients
 * (e.g. the authenticated transport in `auth/transport/http.ts`) use to inject bearer-token/refresh
 * behaviour and to opt out of the endpoint-timeout without re-implementing the six JSON verbs.
 */
export interface StudioHttpClientOptions {
  defaultHeaders?: HeadersInit;
  /** Fetch implementation used for every request. Defaults to the global `fetch`. */
  fetch?: typeof fetch;
  /**
   * When false, requests are issued without the endpoint request-timeout AbortController. Decorating
   * clients that already manage their own retry/abort semantics set this to skip the timeout wrapper.
   */
  applyTimeout?: boolean;
}

export function createHttpClient(baseUrl: string, defaultHeadersOrOptions?: HeadersInit | StudioHttpClientOptions): StudioHttpClient {
  const options = normalizeHttpClientOptions(defaultHeadersOrOptions);
  const { defaultHeaders } = options;
  const send = <T>(url: string, init?: StudioRequestInit) => requestJson<T>(baseUrl, url, init, options);

  return {
    async requestResponse(url: string, init?: StudioRequestInit) {
      const { response } = await sendRequest(baseUrl, url, withDefaultHeaders(defaultHeaders, init), options);
      return response;
    },
    requestJson<T>(url: string, init?: StudioRequestInit) {
      return send<T>(url, withDefaultHeaders(defaultHeaders, withJsonAccept(init)));
    },
    async getJson<T>(url: string, init?: StudioRequestInit) {
      return send<T>(url, withDefaultHeaders(defaultHeaders, withJsonAccept(init)));
    },
    async getJsonWithHeaders<T>(url: string, init?: StudioRequestInit) {
      return requestJsonWithHeaders<T>(baseUrl, url, withDefaultHeaders(defaultHeaders, withJsonAccept(init)), options);
    },
    async postJson<T>(url: string, body: unknown, init?: StudioRequestInit) {
      return send<T>(url, withDefaultHeaders(defaultHeaders, {
        ...init,
        method: "POST",
        headers: withJsonContentTypeAndAccept(init?.headers),
        body: JSON.stringify(body)
      }));
    },
    async putJson<T>(url: string, body: unknown, init?: StudioRequestInit) {
      return send<T>(url, withDefaultHeaders(defaultHeaders, {
        ...init,
        method: "PUT",
        headers: withJsonContentTypeAndAccept(init?.headers),
        body: JSON.stringify(body)
      }));
    },
    async deleteJson<T>(url: string, init?: StudioRequestInit) {
      return send<T>(url, withDefaultHeaders(defaultHeaders, withJsonAccept({
        ...init,
        method: "DELETE"
      })));
    },
    async postForm<T>(url: string, body: FormData, init?: StudioRequestInit) {
      return send<T>(url, withDefaultHeaders(defaultHeaders, withJsonAccept({
        ...init,
        method: "POST",
        body
      })));
    }
  };
}

function normalizeHttpClientOptions(defaultHeadersOrOptions?: HeadersInit | StudioHttpClientOptions): StudioHttpClientOptions {
  if (isHttpClientOptions(defaultHeadersOrOptions)) {
    return defaultHeadersOrOptions;
  }

  return { defaultHeaders: defaultHeadersOrOptions };
}

function isHttpClientOptions(value: HeadersInit | StudioHttpClientOptions | undefined): value is StudioHttpClientOptions {
  return typeof value === "object"
    && value !== null
    && !(value instanceof Headers)
    && !Array.isArray(value)
    && ("fetch" in value || "applyTimeout" in value || "defaultHeaders" in value);
}

export function withDefaultHeaders(defaultHeaders: HeadersInit | undefined, init: StudioRequestInit = {}): StudioRequestInit {
  if (!defaultHeaders)
    return init;

  return {
    ...init,
    headers: mergeHeaders(defaultHeaders, init.headers)
  };
}

function mergeHeaders(defaultHeaders: HeadersInit, requestHeaders?: HeadersInit) {
  const headers = new Headers(defaultHeaders);
  new Headers(requestHeaders).forEach((value, key) => headers.set(key, value));
  return headers;
}

async function requestJson<T>(baseUrl: string, url: string, init?: StudioRequestInit, options: StudioHttpClientOptions = {}): Promise<T> {
  const { requestUrl, response } = await sendRequest(baseUrl, url, init, options);
  return parseJsonResponse<T>(requestUrl, response);
}

async function requestJsonWithHeaders<T>(
  baseUrl: string,
  url: string,
  init?: StudioRequestInit,
  options: StudioHttpClientOptions = {}
): Promise<StudioJsonResponse<T>> {
  const { requestUrl, response } = await sendRequest(baseUrl, url, init, options);
  return {
    value: await parseJsonResponse<T>(requestUrl, response),
    status: response.status,
    headers: response.headers
  };
}

async function sendRequest(
  baseUrl: string,
  url: string,
  init?: StudioRequestInit,
  options: StudioHttpClientOptions = {}
): Promise<{ requestUrl: string; response: Response }> {
  const requestUrl = resolveStudioUrl(baseUrl, url);
  const request = options.fetch ?? fetch;
  // applyTimeout: false (the authenticated client) opts out of the implicit default timeout only; an explicit
  // per-request timeoutMs is a caller contract and is honored regardless of the client's default-timeout policy.
  const response = options.applyTimeout === false && init?.timeoutMs === undefined
    ? await request(requestUrl, init)
    : await fetchWithTimeout(request, requestUrl, init);

  return { requestUrl, response };
}

async function fetchWithTimeout(request: typeof fetch, requestUrl: string, init?: StudioRequestInit): Promise<Response> {
  const timeoutMs = init?.timeoutMs ?? requestTimeoutMs;
  const timeout = new AbortController();
  const timeoutId = globalThis.setTimeout(() => timeout.abort(), timeoutMs);

  try {
    return await request(requestUrl, {
      ...init,
      signal: combineAbortSignals(init?.signal, timeout.signal)
    });
  } catch (error) {
    if (timeout.signal.aborted && !init?.signal?.aborted) {
      throw new Error(`Request to ${requestUrl} timed out after ${timeoutMs / 1000} seconds. Check Studio:BackendBaseUrl and make sure the backend API is responding.`);
    }

    throw error;
  } finally {
    globalThis.clearTimeout(timeoutId);
  }
}

async function parseJsonResponse<T>(requestUrl: string, response: Response): Promise<T> {
  if (!response.ok) {
    throw await createStudioHttpError(response);
  }

  const text = await response.text();
  if (!text.trim()) {
    return {} as T;
  }

  try {
    return JSON.parse(text) as T;
  } catch {
    throw new StudioHttpError(
      response.status,
      `Expected JSON from ${requestUrl}, but received ${describeResponseContent(response, text)}. Check Studio:BackendBaseUrl and make sure the backend maps this API route.`);
  }
}

function combineAbortSignals(requestSignal: AbortSignal | null | undefined, timeoutSignal: AbortSignal) {
  if (!requestSignal) {
    return timeoutSignal;
  }

  if (typeof AbortSignal.any === "function") {
    return AbortSignal.any([requestSignal, timeoutSignal]);
  }

  const controller = new AbortController();
  const abort = () => controller.abort();
  if (requestSignal.aborted || timeoutSignal.aborted) {
    controller.abort();
  } else {
    requestSignal.addEventListener("abort", abort, { once: true });
    timeoutSignal.addEventListener("abort", abort, { once: true });
  }

  return controller.signal;
}

export async function readStudioHttpErrorMessage(response: Response) {
  return (await readStudioHttpError(response)).message;
}

export async function createStudioHttpError(response: Response) {
  const error = await readStudioHttpError(response);
  return new StudioHttpError(response.status, error.message, error.validationErrors, error.payload, readRetryAfterSeconds(response.headers.get("retry-after")));
}

/** A `Retry-After` value (delta seconds or an HTTP date) as whole seconds from now; null when absent or unreadable. */
function readRetryAfterSeconds(value: string | null, now = Date.now()): number | null {
  const text = value?.trim();
  if (!text) return null;
  if (/^\d+$/.test(text)) return Number(text);
  const at = Date.parse(text);
  return Number.isFinite(at) ? Math.max(0, Math.ceil((at - now) / 1000)) : null;
}

async function readStudioHttpError(response: Response): Promise<{ message: string; validationErrors: StudioValidationErrors | null; payload: unknown | null }> {
  const contentType = response.headers.get("content-type") ?? "";
  if (isJsonContentType(contentType)) {
    try {
      const payload = await response.json() as Record<string, unknown>;
      const validationErrors = extractValidationErrors(payload);
      return {
        message: getProblemDetailsMessage(payload) ?? getValidationErrorMessage(validationErrors) ?? `Request failed with ${response.status}.`,
        validationErrors,
        payload
      };
    } catch {
      return { message: `Request failed with ${response.status}.`, validationErrors: null, payload: null };
    }
  }

  const text = await response.text();
  return { message: text.trim() || `Request failed with ${response.status}.`, validationErrors: null, payload: null };
}

function isJsonContentType(contentType: string) {
  return contentType.toLowerCase().includes("json");
}

export async function describeApiError(error: unknown): Promise<string> {
  if (error instanceof StudioHttpError) {
    return error.message;
  }

  if (isResponseLikeError(error)) {
    try {
      return await readStudioHttpErrorMessage(error.response.clone());
    } catch {
      return error.response.statusText || "Request failed.";
    }
  }

  if (error instanceof Error) {
    return error.message;
  }

  return "Unknown error.";
}

export async function tryExtractValidationErrors(error: unknown): Promise<StudioValidationErrors | null> {
  if (error instanceof StudioHttpError) {
    return error.validationErrors;
  }

  if (!isResponseLikeError(error)) {
    return null;
  }

  try {
    const payload = await error.response.clone().json() as Record<string, unknown>;
    return extractValidationErrors(payload);
  } catch {
    return null;
  }
}

function getProblemDetailsMessage(payload: Record<string, unknown>) {
  if (typeof payload.detail === "string" && payload.detail.length > 0) return payload.detail;
  if (typeof payload.title === "string" && payload.title.length > 0) return payload.title;
  if (typeof payload.reason === "string" && payload.reason.length > 0) return payload.reason;
  if (Array.isArray(payload.errors) && payload.errors.length > 0) return payload.errors.map(String).join(" ");
  if (payload.errors && typeof payload.errors === "object") {
    const messages = Object.values(payload.errors as Record<string, unknown>)
      .flatMap(value => Array.isArray(value) ? value : [value])
      .map(String);
    if (messages.length > 0) return messages.join(" ");
  }

  if (typeof payload.error === "string" && payload.error.trim().length > 0) return payload.error;
  return null;
}

function extractValidationErrors(payload: Record<string, unknown>): StudioValidationErrors | null {
  const errors = payload.errors;
  if (!errors || typeof errors !== "object" || Array.isArray(errors)) {
    return null;
  }

  const result: StudioValidationErrors = {};
  for (const [key, value] of Object.entries(errors as Record<string, unknown>)) {
    const messages = Array.isArray(value) ? value.map(String) : [String(value)];
    if (messages.length > 0) {
      result[key] = messages;
    }
  }

  return Object.keys(result).length > 0 ? result : null;
}

function getValidationErrorMessage(errors: StudioValidationErrors | null) {
  if (!errors) {
    return null;
  }

  return Object.values(errors).flat().join(" ");
}

function isResponseLikeError(error: unknown): error is { response: Response } {
  return typeof error === "object" && error !== null && "response" in error && (error as { response?: unknown }).response instanceof Response;
}

function resolveStudioUrl(baseUrl: string, url: string) {
  return new URL(url, baseUrl).toString();
}

function withJsonAccept(init?: StudioRequestInit): StudioRequestInit | undefined {
  const headers = new Headers(init?.headers);
  if (!headers.has("Accept")) {
    headers.set("Accept", "application/json");
  }

  return {
    ...init,
    cache: init?.cache ?? "no-store",
    headers
  };
}

function withJsonContentTypeAndAccept(headers?: HeadersInit) {
  const result = new Headers(headers);
  if (!result.has("Content-Type")) {
    result.set("Content-Type", "application/json");
  }
  if (!result.has("Accept")) {
    result.set("Accept", "application/json");
  }

  return result;
}

function describeResponseContent(response: Response, text: string) {
  const contentType = response.headers.get("content-type") ?? "an unknown content type";
  const trimmed = text.trim();
  const preview = trimmed.length > 0 ? `: ${trimmed.slice(0, 80)}` : "";
  return `${contentType}${preview}`;
}

export class StudioHttpError extends Error {
  constructor(
    public readonly status: number,
    message: string,
    public readonly validationErrors: StudioValidationErrors | null = null,
    public readonly payload: unknown | null = null,
    /** The response's `Retry-After` hint in whole seconds, when it sent a readable one. */
    public readonly retryAfterSeconds: number | null = null
  ) {
    super(message);
    this.name = "StudioHttpError";
  }
}
export { canonicalJsonText, canonicalJsonValue, hashJson, hashJsonText, hashJsonTextAsync } from "./jsonHashInput";
export { sha256, sha256Hex } from "./sha256";
