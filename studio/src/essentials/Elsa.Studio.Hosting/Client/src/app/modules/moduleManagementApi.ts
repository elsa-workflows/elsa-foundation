import {
  defaultStudioHostId,
  StudioHttpError,
  studioBackendManagementRegistryPath,
  type ElsaStudioModuleApi,
  type StudioBackendManagementRegistryEnvelope,
  type StudioBackendManagementStatusKind,
  type StudioHostId,
  type StudioHttpClient
} from "@elsa-workflows/studio-sdk";
import { isPermissionDenied } from "../hostControlPermissions";

export const hostLabels: Record<StudioHostId, string> = { server: "Server", studio: "Studio" };
/** The hosts inside a sentence. */
export const hostNames: Record<StudioHostId, string> = { server: "the server", studio: "Studio" };
export const hostViews = [{ id: "studio", label: hostLabels.studio }, { id: "server", label: hostLabels.server }];
export const backendManagementApiKeySetting = "Studio:BackendModuleManagementApiKey";

/** The host in an address. Server for an address that names none. */
export const hostIdOf = (text: string | null | undefined): StudioHostId => text === "studio" || text === "server" ? text : defaultStudioHostId;

/** What a host has installed and how it gets packages. The two hosts answer in different shapes; the pages see only this one. */
export interface HostRegistry {
  modules: InstalledModule[];
  uploads: UploadedPackage[];
  feeds: PackageFeed[];
  retentionPolicy: RetentionPolicy;
  capabilities: HostCapabilities;
}

export interface InstalledModule {
  id: string;
  name: string;
  version: string;
  status: string;
  /** Where its package came from. Null for a module that is part of the host. */
  source: string | null;
  compatibility?: string;
  folder?: string;
  contributions: ModuleContribution[];
  dependencies: PackageDependency[];
  diagnostics: ModuleDiagnostic[];
  manifest?: unknown;
}

interface ModuleContribution { label: string; status: string }
interface PackageDependency { id: string; versionRange: string; group?: string | null }
interface ModuleDiagnostic { source: string; status: string; reason: string }
export interface UploadedPackage { fileName: string; size: number; lastWriteTimeUtc: string }

export interface PackageFeed {
  name: string;
  serviceIndex?: string | null;
  directoryPath?: string | null;
  /** Only Studio reports it. */
  trust?: "Trusted" | "Untrusted";
  includeAll: boolean;
  includePatterns: string[];
  directory: { watch: boolean; debounceWindow: string };
}

/** Studio keeps a number of unused versions. The server has its own automatic cleanup, by count and by age. */
export type RetentionPolicy =
  | { status: string; keepNewestInactiveVersionsPerPackage: number | null }
  | { status?: undefined; retainLastNVersions: number | null; retainYoungerThanDays: number | null };

interface HostCapabilities {
  canUploadPackages: boolean;
  canManageFeeds: boolean;
  canReconcile: boolean;
  canPrunePackages: boolean;
  canManageRetentionPolicy?: boolean;
}

/** Studio also reports that it accepted a module, and why one is turned off on purpose. */
export const problemsOf = (module: InstalledModule) => module.diagnostics.filter(item => item.status !== "available" && item.status !== "disabled");

const studioPath = "/_elsa/module-management";

export const notConnected = {
  title: "The server is not connected",
  description: "Studio can show the server's modules and packages once an administrator sets Studio:BackendModuleManagementApiKey on the Studio host."
};

const problemTexts = {
  forbidden: "You don't have permission to see them. Ask an administrator for access to module management.",
  unconfigured: `${notConnected.title}. ${notConnected.description}`,
  unauthorized: "The server refused Studio's management key. Ask an administrator to check it.",
  unreachable: "Studio can't reach the server.",
  degraded: "The server did not answer as expected.",
  unknown: "Studio did not answer as expected."
} satisfies Record<Exclude<StudioBackendManagementStatusKind, "available"> | "forbidden" | "unknown", string>;

/** Why a registry can't be read, in words for the user. */
export class RegistryError extends Error {
  constructor(readonly problem: keyof typeof problemTexts) { super(problemTexts[problem]); }

  /** An earlier answer may not be shown any more. */
  get hidesModules() { return this.problem === "forbidden" || this.problem === "unconfigured"; }
}

/** Studio reads its own registry. The server's comes through Studio, because the browser holds no key for the server's management API. */
export async function readRegistry(api: ElsaStudioModuleApi, hostId: StudioHostId): Promise<HostRegistry> {
  try {
    if (hostId === "studio") return fromStudio(await api.host.http.getJson<StudioRegistryResponse>(`${studioPath}/registry`));
    const { status, registry } = await api.host.http.getJson<StudioBackendManagementRegistryEnvelope<ServerRegistryResponse>>(studioBackendManagementRegistryPath);
    if (status !== "available") throw new RegistryError(status);
    if (!registry) throw new RegistryError("degraded");
    return fromServer(registry);
  } catch (error) {
    if (error instanceof RegistryError) throw error;
    throw new RegistryError(isPermissionDenied(error) ? "forbidden" : "unknown");
  }
}

/** Why a change failed, in words for the user. The host words its refusals itself. */
export function describeFailure(error: unknown) {
  if (isPermissionDenied(error)) return "You don't have permission to change packages. Ask an administrator for access.";
  if (!(error instanceof StudioHttpError)) return "Studio can't be reached.";
  return error.payload ? error.message : "Studio did not answer as expected.";
}

interface RegistryResponse {
  dropFolderPackages: UploadedPackage[];
  feeds: PackageFeed[];
  retentionPolicy: RetentionPolicy;
  capabilities: HostCapabilities;
}
interface PackageResponse {
  feedName: string;
  sourceName: string;
  installPath: string;
  manifest?: { content?: unknown; text?: string | null } | null;
  dependencies: PackageDependency[];
}
interface StudioRegistryResponse extends RegistryResponse {
  modules: { id: string; displayName: string; version: string; status: string; compatibility: string; contributions: ModuleContribution[]; diagnostics: ModuleDiagnostic[]; manifest: unknown }[];
  packages: (PackageResponse & { id: string; version: string })[];
  /** What Studio could not read in a package, whose ID is the source. */
  diagnostics: ModuleDiagnostic[];
}
interface ServerRegistryResponse extends RegistryResponse {
  modules: (PackageResponse & {
    id: string; displayName: string; version: string; status: string; compatibility: string; sourceKind: string; diagnostics: ModuleDiagnostic[];
    features: { id: string; displayName: string; enabled: boolean; diagnostics: ModuleDiagnostic[] }[];
  })[];
}

/** Studio lists modules and packages apart. A module that came from a package has the package's ID. */
function fromStudio({ modules, packages, diagnostics, ...registry }: StudioRegistryResponse): HostRegistry {
  const unreadable = (id: string) => diagnostics.filter(item => item.source.toLowerCase() === id.toLowerCase()).map(item => ({
    ...item, status: "warning", reason: item.status === "metadata-unavailable" ? "Studio could not read what is in this package." : item.reason
  }));
  const unclaimed = new Map(packages.map(item => [item.id.toLowerCase(), item]));
  const installed = modules.map((module): InstalledModule => {
    const item = unclaimed.get(module.id.toLowerCase());
    unclaimed.delete(module.id.toLowerCase());
    return { source: null, dependencies: [], ...module, name: module.displayName, diagnostics: [...module.diagnostics, ...unreadable(module.id)], ...(item ? packageFacts(item) : {}), manifest: item ? manifestOf(item) : module.manifest };
  });
  const others = [...unclaimed.values()].map((item): InstalledModule => ({
    id: item.id, name: item.id, version: item.version, status: "loaded", contributions: [], diagnostics: unreadable(item.id), ...packageFacts(item), manifest: manifestOf(item)
  }));
  return { ...common(registry), modules: sorted([...installed, ...others]) };
}

function fromServer({ modules, ...registry }: ServerRegistryResponse): HostRegistry {
  return {
    ...common(registry),
    modules: sorted(modules.map((module): InstalledModule => ({
      id: module.id, name: module.displayName, version: module.version, status: module.status, compatibility: module.compatibility,
      ...(module.sourceKind === "package" ? packageFacts(module) : { source: null, dependencies: [] }),
      contributions: module.features.map(feature => ({ label: feature.displayName, status: feature.enabled ? "enabled" : "disabled" })),
      // The server repeats a feature's problem on its module.
      diagnostics: module.diagnostics,
      manifest: manifestOf(module)
    })))
  };
}

const common = ({ dropFolderPackages, feeds, retentionPolicy, capabilities }: RegistryResponse) =>
  // A configured feed may say "every package" with only an asterisk.
  ({ uploads: dropFolderPackages, feeds: feeds.map(feed => ({ ...feed, includeAll: feed.includeAll || feed.includePatterns.includes("*") })), retentionPolicy, capabilities });
const packageFacts = (item: PackageResponse) =>
  ({ source: item.sourceName || item.feedName || "Unknown source", folder: item.installPath, dependencies: item.dependencies });
const manifestOf = (item: PackageResponse) => item.manifest?.content ?? item.manifest?.text ?? undefined;
const sorted = (modules: InstalledModule[]) => modules.sort((a, b) => a.name.localeCompare(b.name));

// Changes exist only for Studio's own packages: the browser may not change those of the server.

export function uploadPackage(http: StudioHttpClient, file: File) {
  const body = new FormData();
  body.append("package", file);
  return http.postForm(`${studioPath}/packages/upload`, body);
}
export const deleteUpload = (http: StudioHttpClient, fileName: string) => http.deleteJson(`${studioPath}/packages/drop-folder/${encodeURIComponent(fileName)}`);
export const addFeed = (http: StudioHttpClient, feed: PackageFeed) => http.postJson(`${studioPath}/feeds`, feed);
export const updateFeed = (http: StudioHttpClient, feed: PackageFeed) => http.putJson(`${studioPath}/feeds/${encodeURIComponent(feed.name)}`, feed);
export const deleteFeed = (http: StudioHttpClient, name: string) => http.deleteJson(`${studioPath}/feeds/${encodeURIComponent(name)}`);
export const saveRetention = (http: StudioHttpClient, keepNewestInactiveVersionsPerPackage: number | null) =>
  http.putJson(`${studioPath}/retention-policy`, { keepNewestInactiveVersionsPerPackage });

export interface PackageCheck { outcome: "Completed" | "Accepted" | "Rejected" | "Unavailable"; isDegraded: boolean | null; failedPackages: string[] }
export const checkForPackages = async (http: StudioHttpClient) =>
  (await http.postJson<{ reconcile: PackageCheck }>(`${studioPath}/reconcile`, {})).reconcile;

export interface CleanupReport {
  mode: "Preview" | "Execute";
  status: "Preview" | "Completed" | "Refused" | "Failed" | "Cancelled";
  rootLabel: string;
  rootIdentity: unknown;
  enrollmentEpoch: number | null;
  retention: unknown;
  protectionKnowledge: "Known" | "Unknown";
  inventoryComplete: boolean;
  diagnostics: { code: string; message: string }[];
  inventoryIssues: { relativePath: string; reason: string }[];
  candidates: {
    install: { packageId: string; version: string };
    classification: "Retained" | "Eligible" | "Refused";
    reasons: string[];
    physicalOutcome: string | null;
    diagnostic?: { code: string; message: string } | null;
  }[];
}
/** Without the preview that the user agreed to, it only reports what would go. */
export const cleanUp = (http: StudioHttpClient, agreed?: CleanupReport) => http.postJson<CleanupReport>(`${studioPath}/prune`, agreed
  ? { dryRun: false, confirmation: { rootLabel: agreed.rootLabel, rootIdentity: agreed.rootIdentity, enrollmentEpoch: agreed.enrollmentEpoch, retention: agreed.retention } }
  : { dryRun: true });
