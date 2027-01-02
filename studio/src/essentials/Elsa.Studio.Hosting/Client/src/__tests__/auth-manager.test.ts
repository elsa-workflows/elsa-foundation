import { afterEach, describe, expect, it, vi } from "vitest";
import {
  AuthConfigurationError,
  createBackendAuthProviderManager,
  createAuthProviderManager,
  createOidcAuthAdapter,
  type AuthBootstrap,
  type AuthCapabilities,
  type AuthProviderAdapter,
  type AuthSession
} from "../auth";

describe("auth provider manager", () => {
  afterEach(() => {
    vi.unstubAllGlobals();
  });

  it("selects the backend default provider without exposing adapters to modules", async () => {
    const oidcAdapter = stubAdapter("entra", "external-oidc", authenticatedSession("alice"));
    const localAdapter = stubAdapter("builtin", "openiddict", authenticatedSession("local"));
    const manager = createAuthProviderManager({
      bootstrap: async () => bootstrap("entra"),
      capabilities: async () => capabilities(),
      adapters: [localAdapter, oidcAdapter]
    });

    const session = await manager.initialize();

    expect(session).toMatchObject({ subject: "alice", provider: { id: "entra", kind: "external-oidc" } });
    expect(oidcAdapter.initialize).toHaveBeenCalledTimes(1);
    expect(localAdapter.initialize).not.toHaveBeenCalled();
  });

  it("routes login to an explicitly selected provider", async () => {
    const oidcAdapter = stubAdapter("entra", "external-oidc", authenticatedSession("alice"));
    const localAdapter = stubAdapter("builtin", "openiddict", authenticatedSession("local"));
    const manager = createAuthProviderManager({
      bootstrap: async () => bootstrap("entra"),
      capabilities: async () => capabilities(),
      adapters: [localAdapter, oidcAdapter]
    });

    await manager.login({ providerId: "builtin", returnUrl: "/studio/" });

    expect(localAdapter.login).toHaveBeenCalledWith({ providerId: "builtin", returnUrl: "/studio/" });
    expect(oidcAdapter.login).not.toHaveBeenCalled();
  });

  it("does not replace the active session adapter when an alternate login fails", async () => {
    const oidcAdapter = stubAdapter("entra", "external-oidc", authenticatedSession("alice"));
    const localAdapter = stubAdapter("builtin", "openiddict", authenticatedSession("local"));
    localAdapter.login = vi.fn(async () => {
      throw new Error("cancelled");
    });
    const manager = createAuthProviderManager({
      bootstrap: async () => bootstrap("entra"),
      capabilities: async () => capabilities(),
      adapters: [localAdapter, oidcAdapter]
    });

    await manager.initialize();
    await expect(manager.login({ providerId: "builtin", returnUrl: "/studio/" })).rejects.toThrow("cancelled");
    await manager.getAccessToken();

    expect(oidcAdapter.getAccessToken).toHaveBeenCalledTimes(1);
    expect(localAdapter.getAccessToken).not.toHaveBeenCalled();
  });

  it("activates a selected provider after successful login when no authenticated session exists", async () => {
    const oidcAdapter = stubAdapter("entra", "external-oidc", authenticatedSession("alice"));
    const localAdapter = stubAdapter("builtin", "openiddict", authenticatedSession("local"));
    const manager = createAuthProviderManager({
      bootstrap: async () => bootstrap("entra"),
      capabilities: async () => capabilities(),
      adapters: [localAdapter, oidcAdapter]
    });

    await manager.login({ providerId: "builtin", returnUrl: "/studio/" });
    await manager.getAccessToken();

    expect(localAdapter.getAccessToken).toHaveBeenCalledTimes(1);
    expect(oidcAdapter.getAccessToken).not.toHaveBeenCalled();
  });

  it("activates the provider returned by an inline login session when it differs from the selected provider", async () => {
    const oidcAdapter = stubAdapter("entra", "external-oidc", authenticatedSession("alice"));
    const localAdapter = stubAdapter("builtin", "openiddict", authenticatedSession("local"));
    localAdapter.login = vi.fn(async () => authenticatedSession("alice"));
    const manager = createAuthProviderManager({
      bootstrap: async () => bootstrap("builtin"),
      capabilities: async () => capabilities(),
      adapters: [localAdapter, oidcAdapter]
    });

    await manager.login({ providerId: "builtin", returnUrl: "/studio/" });
    await manager.getAccessToken();

    expect(localAdapter.login).toHaveBeenCalledTimes(1);
    expect(oidcAdapter.getAccessToken).toHaveBeenCalledTimes(1);
    expect(localAdapter.getAccessToken).not.toHaveBeenCalled();
  });

  it("keeps an authenticated session adapter active until alternate login callback completes", async () => {
    const oidcAdapter = stubAdapter("entra", "external-oidc", authenticatedSession("alice"));
    const localAdapter = stubAdapter("builtin", "openiddict", authenticatedSession("local"));
    const manager = createAuthProviderManager({
      bootstrap: async () => bootstrap("entra"),
      capabilities: async () => capabilities(),
      adapters: [localAdapter, oidcAdapter]
    });

    await manager.initialize();
    await manager.login({ providerId: "builtin", returnUrl: "/studio/" });
    await manager.getAccessToken();

    expect(oidcAdapter.getAccessToken).toHaveBeenCalledTimes(1);
    expect(localAdapter.getAccessToken).not.toHaveBeenCalled();
  });

  it("uses the callback provider selected during login instead of the default provider", async () => {
    const oidcAdapter = stubAdapter("entra", "external-oidc", authenticatedSession("alice"));
    const localAdapter = stubAdapter("builtin", "openiddict", authenticatedSession("local"));
    const manager = createAuthProviderManager({
      bootstrap: async () => bootstrap("entra"),
      capabilities: async () => capabilities(),
      adapters: [localAdapter, oidcAdapter],
      isCallback: () => true
    });

    await manager.login({ providerId: "builtin", returnUrl: "/studio/" });
    const session = await manager.initialize();

    expect(session).toMatchObject({ subject: "local" });
    expect(localAdapter.handleCallback).toHaveBeenCalledTimes(1);
    expect(oidcAdapter.handleCallback).not.toHaveBeenCalled();
  });

  it("activates the provider returned by the callback session when it differs from the callback hint", async () => {
    const oidcAdapter = stubAdapter("entra", "external-oidc", authenticatedSession("alice"));
    const localAdapter = stubAdapter("builtin", "openiddict", authenticatedSession("local"));
    localAdapter.handleCallback = vi.fn(async () => authenticatedSession("alice"));
    const manager = createAuthProviderManager({
      bootstrap: async () => bootstrap("entra"),
      capabilities: async () => capabilities(),
      adapters: [localAdapter, oidcAdapter],
      isCallback: () => true,
      getCallbackProviderId: () => "builtin"
    });

    await manager.initialize();
    await manager.getAccessToken();

    expect(localAdapter.handleCallback).toHaveBeenCalledTimes(1);
    expect(oidcAdapter.getAccessToken).toHaveBeenCalledTimes(1);
    expect(localAdapter.getAccessToken).not.toHaveBeenCalled();
  });

  it("activates the provider returned by session probing when it differs from the default provider", async () => {
    const oidcAdapter = stubAdapter("entra", "external-oidc", authenticatedSession("alice"));
    const localAdapter = stubAdapter("builtin", "openiddict", authenticatedSession("local"));
    localAdapter.initialize = vi.fn(async () => authenticatedSession("alice"));
    const manager = createAuthProviderManager({
      bootstrap: async () => bootstrap("builtin"),
      capabilities: async () => capabilities(),
      adapters: [localAdapter, oidcAdapter]
    });

    await manager.initialize();
    await manager.getAccessToken();

    expect(localAdapter.initialize).toHaveBeenCalledTimes(1);
    expect(oidcAdapter.getAccessToken).toHaveBeenCalledTimes(1);
    expect(localAdapter.getAccessToken).not.toHaveBeenCalled();
  });

  it("activates the provider returned by refresh when it differs from the active provider", async () => {
    const oidcAdapter = stubAdapter("entra", "external-oidc", authenticatedSession("alice"));
    const localAdapter = stubAdapter("builtin", "openiddict", authenticatedSession("local"));
    localAdapter.refresh = vi.fn(async () => authenticatedSession("alice"));
    const manager = createAuthProviderManager({
      bootstrap: async () => bootstrap("builtin"),
      capabilities: async () => capabilities(),
      adapters: [localAdapter, oidcAdapter]
    });

    await manager.initialize();
    await manager.refresh();
    await manager.getAccessToken();

    expect(localAdapter.refresh).toHaveBeenCalledTimes(1);
    expect(oidcAdapter.getAccessToken).toHaveBeenCalledTimes(1);
    expect(localAdapter.getAccessToken).not.toHaveBeenCalled();
  });

  it("tells subscribers when a refresh finds that the session has ended", async () => {
    const adapter = stubAdapter("entra", "external-oidc", authenticatedSession("alice"));
    const manager = createAuthProviderManager({
      bootstrap: async () => bootstrap("entra"),
      capabilities: async () => capabilities(),
      adapters: [adapter]
    });
    await manager.initialize();
    const seen: string[] = [];
    const unsubscribe = manager.subscribe(() => seen.push(manager.getSession().status));

    adapter.refresh = vi.fn(async (): Promise<AuthSession> => ({ status: "anonymous", roles: [], permissions: [] }));
    await manager.refresh();
    unsubscribe();
    await manager.refresh();

    expect(seen).toEqual(["anonymous"]);
  });

  it("preserves the previous session when a returned provider cannot be resolved", async () => {
    const oidcAdapter = stubAdapter("entra", "external-oidc", authenticatedSession("alice"));
    oidcAdapter.refresh = vi.fn(async () => ({
      ...authenticatedSession("charlie"),
      subject: "charlie",
      provider: { id: "missing", kind: "external-oidc" }
    }));
    const manager = createAuthProviderManager({
      bootstrap: async () => bootstrap("entra"),
      capabilities: async () => capabilities(),
      adapters: [oidcAdapter]
    });

    await manager.initialize();
    await expect(manager.refresh()).rejects.toBeInstanceOf(AuthConfigurationError);
    await manager.getAccessToken();

    expect(manager.getSession()).toMatchObject({ subject: "alice", provider: { id: "entra" } });
    expect(oidcAdapter.getAccessToken).toHaveBeenCalledTimes(1);
  });

  it("fails fast when backend selects a provider without a registered adapter", async () => {
    const manager = createAuthProviderManager({
      bootstrap: async () => bootstrap("missing"),
      capabilities: async () => capabilities(),
      adapters: [stubAdapter("entra", "external-oidc", authenticatedSession("alice"))]
    });

    await expect(manager.initialize()).rejects.toBeInstanceOf(AuthConfigurationError);
  });

  it("opens the backend chooser for a managed POST challenge and keeps the Studio deep link", async () => {
    const assign = vi.fn();
    const href = "https://studio.example/workflows?backend=owned#activity";
    vi.stubGlobal("window", { location: { assign, href, origin: "https://studio.example" } });
    const provider = {
      id: "external:company", kind: "oidc", enabled: true, isDefault: true,
      challenge: { url: "https://foundation.example/tenant/_elsa/identity/external/signin/company", method: "POST" }
    };
    const fetchMock = vi.fn<typeof fetch>(async () => jsonResponse({ providers: [provider] }));
    const manager = createBackendAuthProviderManager({
      baseUrl: "https://foundation.example/tenant",
      shellRelative: true,
      fetch: fetchMock
    });

    await manager.login();

    expect(fetchMock).toHaveBeenCalledOnce();
    const discovery = new Request(...fetchMock.mock.calls[0]);
    expect(discovery.method).toBe("GET");
    expect(discovery.url).toBe("https://foundation.example/tenant/_elsa/identity/bootstrap");
    expect(assign).toHaveBeenCalledOnce();
    const chooser = new URL(assign.mock.calls[0][0]);
    expect(chooser.origin + chooser.pathname).toBe("https://foundation.example/tenant/_elsa/identity/challenge/external%3Acompany");
    expect(chooser.searchParams.get("returnUrl")).toBe("https://studio.example/workflows?backend=owned&authProviderId=external%3Acompany#activity");
  });

  it("can build provider adapters dynamically from backend bootstrap metadata", async () => {
    const fetchMock = vi.fn<typeof fetch>(async input => {
      const url = String(input);
      if (url.endsWith("/_elsa/identity/bootstrap")) {
        return jsonResponse({
          ownershipMode: "foundation-owned",
          providers: [
            {
              id: "oidc",
              kind: "external-oidc",
              displayName: "OIDC",
              enabled: true,
              isDefault: true,
              challenge: {
                url: "/_elsa/identity/challenge/oidc",
                method: "GET",
                scheme: "Elsa.Identity.Oidc",
                parameters: { returnUrl: "optional" }
              }
            }
          ]
        });
      }

      if (url.endsWith("/_elsa/identity/session")) {
        return jsonResponse({
          ...authenticatedSession("alice"),
          provider: { id: "oidc", kind: "external-oidc" }
        });
      }

      throw new Error(`Unexpected request ${url}`);
    });
    const manager = createBackendAuthProviderManager({
      baseUrl: "https://foundation.example/",
      fetch: fetchMock
    });

    await expect(manager.initialize()).resolves.toMatchObject({ status: "authenticated", subject: "alice" });
  });
});

describe("redirect OIDC auth adapter", () => {
  it("starts sign-in through the backend challenge endpoint", async () => {
    const assign = vi.fn();
    const adapter = createOidcAuthAdapter({
      id: "entra",
      baseUrl: "https://foundation.example/",
      challenge: {
        url: "/_elsa/identity/challenge/entra",
        method: "GET",
        scheme: "Elsa.Identity.Oidc",
        parameters: { returnUrl: "optional" }
      },
      location: {
        assign,
        href: "https://studio.example/workflows",
        origin: "https://studio.example"
      }
    });

    await adapter.login();

    expect(assign).toHaveBeenCalledWith("https://foundation.example/_elsa/identity/challenge/entra?returnUrl=https%3A%2F%2Fstudio.example%2Fworkflows%3FauthProviderId%3Dentra");
  });

  it.each([
    ["workflows", "/studio/workflows?authProviderId=entra"],
    ["./workflows", "/studio/workflows?authProviderId=entra"],
    ["?tab=overview", "/studio/dashboard?tab=overview&authProviderId=entra"],
    ["#details", "/studio/dashboard?view=list&authProviderId=entra#details"]
  ])("resolves relative return URL %s against the Studio location", async (returnUrl, expectedReturnUrl) => {
    const assign = vi.fn();
    const adapter = createOidcAuthAdapter({
      id: "entra",
      baseUrl: "https://foundation.example/",
      challenge: {
        url: "/_elsa/identity/challenge/entra",
        method: "GET",
        scheme: "Elsa.Identity.Oidc",
        parameters: { returnUrl: "optional" }
      },
      location: {
        assign,
        href: "https://studio.example/studio/dashboard?view=list#top",
        origin: "https://studio.example"
      }
    });

    await adapter.login({ returnUrl });

    const destination = new URL(assign.mock.calls[0]?.[0]);
    expect(destination.searchParams.get("returnUrl")).toBe(expectedReturnUrl);
  });

  it("probes session state with credentials and normalizes missing arrays", async () => {
    const fetchMock = vi.fn(async () => new Response(JSON.stringify({
      status: "authenticated",
      subject: "alice"
    }), { status: 200 }));
    const adapter = createOidcAuthAdapter({
      id: "entra",
      baseUrl: "https://foundation.example/",
      fetch: fetchMock,
      sessionEndpoint: "/session"
    });

    const session = await adapter.initialize();

    expect(session).toMatchObject({ status: "authenticated", subject: "alice", roles: [], permissions: [] });
    expect(fetchMock.mock.calls[0]).toMatchObject(["https://foundation.example/session", { credentials: "include", cache: "no-store" }]);
  });

  it("drops malformed session role and permission arrays", async () => {
    const fetchMock = vi.fn(async () => new Response(JSON.stringify({
      status: "authenticated",
      subject: "alice",
      roles: ["operator", { name: "admin" }],
      permissions: "workflows.read"
    }), { status: 200 }));
    const adapter = createOidcAuthAdapter({
      id: "entra",
      baseUrl: "https://foundation.example/",
      fetch: fetchMock,
      sessionEndpoint: "/session"
    });

    const session = await adapter.initialize();

    expect(session.roles).toEqual(["operator"]);
    expect(session.permissions).toEqual([]);
  });

  it("refreshes by probing session when the adapter does not own a refresh token", async () => {
    const fetchMock = vi.fn(async () => jsonResponse(authenticatedSession("alice")));
    const adapter = createOidcAuthAdapter({
      id: "entra",
      baseUrl: "https://foundation.example/",
      fetch: fetchMock,
      sessionEndpoint: "/_elsa/identity/session"
    });

    await expect(adapter.refresh()).resolves.toMatchObject({ status: "authenticated", subject: "alice" });

    expect(fetchMock).toHaveBeenCalledWith("https://foundation.example/_elsa/identity/session", {
      credentials: "include",
      cache: "no-store"
    });
  });

  it("posts refresh tokens to the backend refresh contract when provided", async () => {
    const fetchMock = vi.fn()
      .mockResolvedValueOnce(jsonResponse({ accessToken: "new-token", expiresAt: "2026-06-18T01:00:00Z", refreshToken: "next-refresh" }))
      .mockResolvedValueOnce(jsonResponse(authenticatedSession("alice")));
    const adapter = createOidcAuthAdapter({
      id: "entra",
      baseUrl: "https://foundation.example/",
      fetch: fetchMock,
      sessionEndpoint: "/_elsa/identity/session",
      refreshEndpoint: "/_elsa/identity/refresh",
      getRefreshToken: () => "refresh-1"
    });

    await expect(adapter.refresh()).resolves.toMatchObject({ status: "authenticated", subject: "alice" });

    expect(fetchMock.mock.calls[0]?.[0]).toBe("https://foundation.example/_elsa/identity/refresh");
    expect(fetchMock.mock.calls[0]?.[1]).toMatchObject({
      method: "POST",
      credentials: "include",
      body: JSON.stringify({ refreshToken: "refresh-1" })
    });
    expect(fetchMock.mock.calls[1]?.[0]).toBe("https://foundation.example/_elsa/identity/session");
  });
});

function stubAdapter(id: string, kind: string, session: AuthSession): AuthProviderAdapter {
  return {
    id,
    kind,
    initialize: vi.fn(async () => session),
    login: vi.fn(async () => undefined),
    handleCallback: vi.fn(async () => session),
    logout: vi.fn(async () => undefined),
    getAccessToken: vi.fn(async () => "token"),
    refresh: vi.fn(async () => session)
  };
}

function authenticatedSession(subject: string): AuthSession {
  return {
    status: "authenticated",
    subject,
    roles: ["operator"],
    permissions: ["workflows.read"],
    provider: { id: subject === "alice" ? "entra" : "builtin", kind: subject === "alice" ? "external-oidc" : "openiddict" }
  };
}

function bootstrap(defaultProviderId: string): AuthBootstrap {
  return {
    ownershipMode: "foundation-owned",
    providers: [
      { id: "entra", kind: "external-oidc", enabled: true, isDefault: defaultProviderId === "entra" },
      { id: "builtin", kind: "openiddict", enabled: true, isDefault: defaultProviderId === "builtin" },
      { id: "missing", kind: "external-oidc", enabled: true, isDefault: defaultProviderId === "missing" }
    ]
  };
}

function capabilities(): AuthCapabilities {
  return {
    ownershipMode: "foundation-owned",
    userAuthority: "foundation",
    roleAuthority: "foundation",
    applicationAuthority: "foundation",
    capabilities: {
      supportsLocalUserManagement: true,
      supportsLocalRoleManagement: true,
      supportsApplicationManagement: true,
      supportsGroupSync: false,
      supportsTokenIssuance: true,
      supportsRefresh: true,
      supportsRevocation: true
    },
    providers: []
  };
}

function jsonResponse(payload: unknown) {
  return new Response(JSON.stringify(payload), {
    status: 200,
    headers: { "content-type": "application/json" }
  });
}
