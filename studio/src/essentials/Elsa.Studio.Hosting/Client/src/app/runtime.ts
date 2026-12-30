import type { AuthSession, StudioActivityDefinitionRuntimeSettings, StudioRuntimeSettings, StudioWorkflowRuntimeSettings } from "@elsa-workflows/studio-sdk";

export interface StudioRuntimeConfig {
  branding?: StudioBrandingConfig;
  appearance?: StudioAppearanceConfig;
  backendBaseUrl?: string;
  backendId?: string;
  extensions?: Record<string,unknown>;
  hostId?: string;
  // The backend host management key is deliberately NOT part of the browser runtime config (ADR 0037 / #248): it is a
  // server-side-only Studio setting the management bridge attaches on Studio→backend calls. Browser code must never
  // carry a host management key, so there is no field for it here — new frontend code cannot depend on one.
  auth?: StudioAuthRuntimeConfig;
  workflows?: StudioWorkflowRuntimeSettings;
  activityDefinitions?: StudioActivityDefinitionRuntimeSettings;
  attention?: { hostApiEnabled?: boolean };
  dashboard?: StudioDashboardRuntimeSettings;
}

export interface StudioDashboardRuntimeSettings {
  defaultRefreshIntervalMs?: number;
  widgetTimeoutMs?: number;
  pinnedWidgetIds?: string[];
}

/**
 * Opt-in user-authentication configuration. When absent (the dev/no-provider default) the shell boots
 * anonymously: no login is required and backend calls attach no bearer token. When `enabled` is true a
 * user session is required and the auth subsystem's capability negotiation drives the login flow.
 */
export interface StudioAuthRuntimeConfig {
  enabled?: boolean;
  /**
   * Endpoint the backend provider exchanges the session cookie for a bearer token at. When omitted the
   * auth subsystem falls back to `defaultBackendTokenEndpoint` (`/_elsa/identity/token`). Surfaced from the
   * host via `/studio-runtime.js` so a deployment can point the shell at a different identity backend
   * without rebuilding the SPA.
   */
  tokenEndpoint?: string;
  /**
   * Optional refresh endpoint. When set (together with a client-held refresh token) the redirect adapter
   * posts to it on refresh; when omitted, refresh re-probes the session cookie instead (the cookie flow).
   */
  refreshEndpoint?: string;
}

export function isStudioAuthEnabled(config: StudioRuntimeConfig): boolean {
  return config.auth?.enabled === true;
}

declare global {
  interface Window {
    __ELSA_STUDIO_RUNTIME__?: StudioRuntimeConfig;
  }
}

export function getStudioRuntimeConfig(): StudioRuntimeConfig {
  return typeof window === "undefined" ? {} : window.__ELSA_STUDIO_RUNTIME__ ?? {};
}

export function getStudioRuntimeSettings(config: StudioRuntimeConfig, session?: AuthSession | null): StudioRuntimeSettings {
  return {
    hostId: config.hostId ?? "default",
    workflows: config.workflows,
    activityDefinitions: config.activityDefinitions,
    identity: session?.status === "authenticated"
      ? { subject: session.subject, tenantId: session.tenantId }
      : undefined,
    attention: config.attention,
    dashboard: {
      defaultRefreshIntervalMs: config.dashboard?.defaultRefreshIntervalMs ?? 300_000,
      widgetTimeoutMs: config.dashboard?.widgetTimeoutMs ?? 10_000,
      pinnedWidgetIds: config.dashboard?.pinnedWidgetIds ?? []
    }
  };
}

export interface StudioAppearanceConfig {
  mode?: string;
  /** Id of the theme for users who haven't picked one. */
  theme?: string;
  /** False offers only the host's own themes. */
  includeBuiltInThemes?: boolean;
  themes?: StudioTheme[];
}

/** A look the user can pick: token values from CSS, and optionally an accent color and a logo. */
export interface StudioTheme {
  id: string;
  name: string;
  description?: string;
  /** Id of the built-in theme it starts from. Without one it starts from the default look. */
  baseTheme?: string;
  accentColor?: string;
  logoUrl?: string;
  stylesheetUrl?: string;
}

/** Public presentation only; never put credentials in this object. */
export interface StudioBrandingConfig {
  productName?: string;
  subtitle?: string;
  accentColor?: string;
  logoUrl?: string;
  faviconUrl?: string;
  helpUrl?: string;
  privacyUrl?: string;
}

export function safeBrandUrl(value: string | undefined): string | undefined {
  if (!value || /[\\\s]/.test(value) || value.startsWith("//")) return undefined;
  if (value.startsWith("/")) return value;
  try {
    const url = new URL(value);
    return url.protocol === "https:" || (url.protocol === "http:" && ["localhost", "127.0.0.1", "[::1]"].includes(url.hostname)) ? value : undefined;
  } catch { return undefined; }
}

/** A hex color only: the value ends up in a style, so nothing else the browser might parse is accepted. */
export function safeBrandColor(value: string | undefined): string | undefined {
  return value && /^#(?:[0-9a-f]{3}|[0-9a-f]{6})$/i.test(value) ? value : undefined;
}

export function getStudioBranding() {
  const value = getStudioRuntimeConfig().branding;
  return {
    productName: value?.productName?.trim() || "Elsa Studio",
    subtitle: value?.subtitle ?? "Workflow studio",
    logoUrl: safeBrandUrl(value?.logoUrl), faviconUrl: safeBrandUrl(value?.faviconUrl),
    helpUrl: safeBrandUrl(value?.helpUrl), privacyUrl: safeBrandUrl(value?.privacyUrl),
    showHelpLink: value?.helpUrl === undefined || safeBrandUrl(value.helpUrl) !== undefined,
    showPrivacyLink: value?.privacyUrl === undefined || safeBrandUrl(value.privacyUrl) !== undefined
  };
}
