import React from "react";
import { flushSync } from "react-dom";
import { createRoot } from "react-dom/client";
import { afterEach, describe, expect, it, vi } from "vitest";
import {
  AuthGuard,
  AuthProvider,
  RequireAuth,
  authSessionEndedEvent,
  authSessionStartedEvent,
  useAuthCapabilities,
  useAuthContext,
  useAuthSession,
  usePermissions,
  type AuthCapabilities,
  type AuthProviderManager,
  type AuthSession
} from "../auth";

afterEach(() => {
  document.body.innerHTML = "";
  vi.restoreAllMocks();
});

describe("auth React SDK", () => {
  it("announces a completed logout so scoped device-local data can be cleared", async () => {
    const manager = stubManager(authenticatedSession());
    const listener = vi.fn();
    window.addEventListener(authSessionEndedEvent, listener);
    const { container, unmount } = renderWithAuth(manager, <LogoutProbe />);
    await flushPromises();

    flushSync(() => container.querySelector("button")!.click());
    await flushPromises();

    expect(manager.logout).toHaveBeenCalledTimes(1);
    expect(listener).toHaveBeenCalledTimes(1);
    window.removeEventListener(authSessionEndedEvent, listener);
    await unmount();
  });

  it("announces an authenticated refresh so authorization-scoped clients can re-establish context", async () => {
    const manager = stubManager(authenticatedSession());
    const listener = vi.fn();
    window.addEventListener(authSessionStartedEvent, listener);
    const { container, unmount } = renderWithAuth(manager, <RefreshButtonProbe />);
    await flushPromises();

    flushSync(() => container.querySelector("button")!.click());
    await flushPromises();

    expect(manager.refresh).toHaveBeenCalledTimes(1);
    expect(listener).toHaveBeenCalledTimes(1);
    window.removeEventListener(authSessionStartedEvent, listener);
    await unmount();
  });

  it("doesn't announce a sign-out when a refresh finds the session ended, so recovery drafts survive", async () => {
    const manager = stubManager(authenticatedSession());
    manager.refresh = vi.fn(async (): Promise<AuthSession> => ({ status: "anonymous", roles: [], permissions: [] }));
    const listener = vi.fn();
    window.addEventListener(authSessionEndedEvent, listener);
    const { container, unmount } = renderWithAuth(manager, <><RefreshButtonProbe /><SessionProbe /></>);
    await flushPromises();

    flushSync(() => container.querySelector("button")!.click());
    await flushPromises();

    expect(container.textContent).toContain("anonymous");
    expect(listener).not.toHaveBeenCalled();
    window.removeEventListener(authSessionEndedEvent, listener);
    await unmount();
  });

  it("exposes normalized session, permissions, and capabilities through hooks", async () => {
    const manager = stubManager(authenticatedSession());
    const { container, unmount } = renderWithAuth(manager, <AuthProbe />);

    await flushPromises();

    expect(container.textContent).toContain("Alice");
    expect(container.textContent).toContain("can-read");
    expect(container.textContent).toContain("foundation-owned");

    await unmount();
  });

  it("gates presentation without making Studio the authorization source of truth", async () => {
    const manager = stubManager(authenticatedSession());
    const { container, unmount } = renderWithAuth(manager, (
      <>
        <AuthGuard requires="workflows.read" fallback={<span>hidden-read</span>}>
          <span>shown-read</span>
        </AuthGuard>
        <AuthGuard requires="workflows.write" fallback={<span>hidden-write</span>}>
          <span>shown-write</span>
        </AuthGuard>
      </>
    ));

    await flushPromises();

    expect(container.textContent).toContain("shown-read");
    expect(container.textContent).toContain("hidden-write");
    expect(container.textContent).not.toContain("shown-write");

    await unmount();
  });

  it("starts login from route guards when the session is anonymous", async () => {
    const manager = stubManager({ status: "anonymous", roles: [], permissions: [] });
    const { container, unmount } = renderWithAuth(manager, (
      <RequireAuth fallback={<span>signing-in</span>}>
        <span>protected</span>
      </RequireAuth>
    ));

    await flushPromises();

    expect(container.textContent).toContain("signing-in");
    expect(manager.login).toHaveBeenCalledTimes(1);

    await unmount();
  });

  it("falls back to anonymous when initialization fails", async () => {
    vi.spyOn(console, "error").mockImplementation(() => undefined);
    const manager = stubManager({ status: "unknown", roles: [], permissions: [] });
    manager.initialize = vi.fn(async () => {
      throw new Error("bootstrap unavailable");
    });
    const { container, unmount } = renderWithAuth(manager, <SessionProbe />);

    await flushPromises();

    expect(container.textContent).toContain("anonymous");

    await unmount();
  });

  it("keeps authenticated session when capabilities fail after initialization", async () => {
    vi.spyOn(console, "error").mockImplementation(() => undefined);
    const manager = stubManager(authenticatedSession());
    manager.getCapabilities = vi.fn(async () => {
      throw new Error("capabilities unavailable");
    });
    const { container, unmount } = renderWithAuth(manager, <SessionProbe />);

    await flushPromises();

    expect(container.textContent).toContain("authenticated");

    await unmount();
  });

  it("clears capabilities when initialization resolves to anonymous", async () => {
    const authenticatedManager = stubManager(authenticatedSession());
    const anonymousManager = stubManager({ status: "anonymous", roles: [], permissions: [] });
    const container = document.createElement("div");
    document.body.appendChild(container);
    const root = createRoot(container);

    flushSync(() => {
      root.render(<AuthProvider manager={authenticatedManager}><AuthProbe /></AuthProvider>);
    });
    await flushPromises();
    expect(container.textContent).toContain("foundation-owned");

    flushSync(() => {
      root.render(<AuthProvider manager={anonymousManager}><AuthProbe /></AuthProvider>);
    });
    await flushPromises();

    expect(container.textContent).not.toContain("foundation-owned");

    flushSync(() => root.unmount());
    container.remove();
  });

  it("starts login only once for an anonymous session with equivalent inline login options", async () => {
    const manager = stubManager({ status: "anonymous", roles: [], permissions: [] });
    const container = document.createElement("div");
    document.body.appendChild(container);
    const root = createRoot(container);

    flushSync(() => {
      root.render(
        <AuthProvider manager={manager}>
          <RequireAuth fallback={<span>signing-in</span>} loginOptions={{ returnUrl: "/first" }}>
            <span>protected</span>
          </RequireAuth>
        </AuthProvider>
      );
    });
    await flushPromises();
    flushSync(() => {
      root.render(
        <AuthProvider manager={manager}>
          <RequireAuth fallback={<span>signing-in</span>} loginOptions={{ returnUrl: "/first" }}>
            <span>protected</span>
          </RequireAuth>
        </AuthProvider>
      );
    });
    await flushPromises();

    expect(manager.login).toHaveBeenCalledTimes(1);

    flushSync(() => root.unmount());
    container.remove();
  });

  it("restarts anonymous login when inline login options change", async () => {
    const manager = stubManager({ status: "anonymous", roles: [], permissions: [] });
    const loginDeferred = deferred<void>();
    manager.login = vi.fn(() => loginDeferred.promise);
    const container = document.createElement("div");
    document.body.appendChild(container);
    const root = createRoot(container);

    flushSync(() => {
      root.render(
        <AuthProvider manager={manager}>
          <RequireAuth fallback={<span>signing-in</span>} loginOptions={{ returnUrl: "/first" }}>
            <span>protected</span>
          </RequireAuth>
        </AuthProvider>
      );
    });
    await flushPromises();

    flushSync(() => {
      root.render(
        <AuthProvider manager={manager}>
          <RequireAuth fallback={<span>signing-in</span>} loginOptions={{ returnUrl: "/second" }}>
            <span>protected</span>
          </RequireAuth>
        </AuthProvider>
      );
    });
    await flushPromises();

    expect(manager.login).toHaveBeenCalledTimes(2);
    expect(manager.login).toHaveBeenNthCalledWith(1, { returnUrl: "/first" });
    expect(manager.login).toHaveBeenNthCalledWith(2, { returnUrl: "/second" });

    loginDeferred.resolve();
    await flushPromises();
    flushSync(() => root.unmount());
    container.remove();
  });

  it("updates auth context after successful inline login", async () => {
    let currentSession: AuthSession = { status: "anonymous", roles: [], permissions: [] };
    const manager = stubManager(currentSession);
    manager.getSession = vi.fn(() => currentSession);
    manager.initialize = vi.fn(async () => currentSession);
    manager.login = vi.fn(async () => {
      currentSession = authenticatedSession();
    });
    const { container, unmount } = renderWithAuth(manager, (
      <RequireAuth fallback={<span>signing-in</span>}>
        <AuthProbe />
      </RequireAuth>
    ));

    await flushPromises();
    await flushPromises();

    expect(container.textContent).toContain("Alice");
    expect(container.textContent).toContain("foundation-owned");

    await unmount();
  });

  it("keeps refreshed session when capabilities fail after refresh", async () => {
    vi.spyOn(console, "error").mockImplementation(() => undefined);
    const manager = stubManager(authenticatedSession());
    const getCapabilities = vi.fn<AuthProviderManager["getCapabilities"]>()
      .mockResolvedValueOnce(capabilities())
      .mockRejectedValueOnce(new Error("capabilities unavailable"));
    manager.getCapabilities = getCapabilities;
    const { container, unmount } = renderWithAuth(manager, <AuthorizationRefreshProbe />);

    await waitFor(
      () => getCapabilities.mock.calls.length === 2 && !container.textContent?.includes("foundation-owned"),
      "Expected capabilities to clear after refresh reload failed."
    );

    expect(container.textContent).toContain("authenticated");
    expect(container.textContent).not.toContain("foundation-owned");
    expect(manager.getCapabilities).toHaveBeenCalledTimes(2);

    await unmount();
  });

  it("ignores inline login results after the provider unmounts", async () => {
    let currentSession: AuthSession = { status: "anonymous", roles: [], permissions: [] };
    const manager = stubManager(currentSession);
    const loginDeferred = deferred<void>();
    manager.getSession = vi.fn(() => currentSession);
    manager.initialize = vi.fn(async () => currentSession);
    manager.login = vi.fn(async () => {
      await loginDeferred.promise;
      currentSession = authenticatedSession();
    });
    const { unmount } = renderWithAuth(manager, (
      <RequireAuth fallback={<span>signing-in</span>}>
        <AuthProbe />
      </RequireAuth>
    ));

    await flushPromises();
    await unmount();
    loginDeferred.resolve();
    await flushPromises();

    expect(manager.getCapabilities).not.toHaveBeenCalled();
  });

  it("does not let stale initialization overwrite a completed login", async () => {
    let currentSession: AuthSession = { status: "anonymous", roles: [], permissions: [] };
    const initializeDeferred = deferred<AuthSession>();
    const manager = stubManager(currentSession);
    manager.getSession = vi.fn(() => currentSession);
    manager.initialize = vi.fn(() => initializeDeferred.promise);
    manager.login = vi.fn(async () => {
      currentSession = authenticatedSession();
    });
    const { container, unmount } = renderWithAuth(manager, (
      <RequireAuth fallback={<SessionProbe />}>
        <SessionProbe />
      </RequireAuth>
    ));

    await flushPromises();
    await flushPromises();
    expect(container.textContent).toContain("authenticated");

    initializeDeferred.resolve({ status: "anonymous", roles: [], permissions: [] });
    await flushPromises();

    expect(container.textContent).toContain("authenticated");

    await unmount();
  });
});

function AuthProbe() {
  const session = useAuthSession();
  const permissions = usePermissions();
  const capabilities = useAuthCapabilities();

  return (
    <span>
      {session.displayName}
      {permissions.has("workflows.read") ? " can-read" : " cannot-read"}
      {capabilities?.ownershipMode}
    </span>
  );
}

function SessionProbe() {
  const session = useAuthSession();
  return <span>{session.status}</span>;
}

function AuthorizationRefreshProbe() {
  const session = useAuthSession();
  const capabilities = useAuthCapabilities();
  const { refresh } = useAuthContext();
  const refreshedRef = React.useRef(false);

  React.useEffect(() => {
    if (!capabilities || refreshedRef.current) {
      return;
    }

    refreshedRef.current = true;
    void refresh();
  }, [capabilities, refresh]);

  return <span>{session.status}{capabilities?.ownershipMode}</span>;
}

function renderWithAuth(manager: AuthProviderManager, children: React.ReactNode) {
  const container = document.createElement("div");
  document.body.appendChild(container);
  const root = createRoot(container);

  flushSync(() => {
    root.render(<AuthProvider manager={manager}>{children}</AuthProvider>);
  });

  return {
    container,
    unmount: async () => {
      flushSync(() => root.unmount());
      container.remove();
    }
  };
}

function LogoutProbe() {
  const { logout } = useAuthContext();
  return <button type="button" onClick={() => void logout()}>Log out</button>;
}

function RefreshButtonProbe() {
  const { refresh } = useAuthContext();
  return <button type="button" onClick={() => void refresh()}>Refresh</button>;
}

function stubManager(session: AuthSession): AuthProviderManager {
  let currentSession = session;

  return {
    getSession: vi.fn(() => currentSession),
    subscribe: () => () => undefined,
    getCapabilities: vi.fn(async () => capabilities()),
    initialize: vi.fn(async () => currentSession),
    login: vi.fn(async () => undefined),
    handleCallback: vi.fn(async () => currentSession),
    logout: vi.fn(async () => {
      currentSession = { status: "anonymous", roles: [], permissions: [] };
    }),
    getAccessToken: vi.fn(async () => "token"),
    refresh: vi.fn(async () => currentSession)
  };
}

function authenticatedSession(): AuthSession {
  return {
    status: "authenticated",
    subject: "alice",
    displayName: "Alice",
    roles: ["operator"],
    permissions: ["workflows.read"],
    provider: { id: "entra", kind: "external-oidc" }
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
    providers: [
      { id: "entra", kind: "external-oidc", enabled: true, isDefault: true }
    ]
  };
}

async function flushPromises() {
  await new Promise(resolve => setTimeout(resolve, 0));
}

async function waitFor(predicate: () => boolean, message: string) {
  for (let attempt = 0; attempt < 12; attempt += 1) {
    if (predicate()) return;
    await flushPromises();
  }

  throw new Error(message);
}

function deferred<T>() {
  let resolve!: (value: T | PromiseLike<T>) => void;
  let reject!: (reason?: unknown) => void;
  const promise = new Promise<T>((resolvePromise, rejectPromise) => {
    resolve = resolvePromise;
    reject = rejectPromise;
  });

  return { promise, resolve, reject };
}
