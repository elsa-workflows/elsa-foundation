import React from "react";
import { flushSync } from "react-dom";
import { createRoot, type Root } from "react-dom/client";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { UserMenu } from "../app/components/UserMenu";
import { DialogHost } from "../app/feedback/DialogHost";
import { ShellFrame } from "../app/shell/ShellFrame";
import { StudioAuthBoundary } from "../app/auth/studioAuth";
import type { AuthProviderManager, AuthSession } from "../sdk";

/** Runs an update synchronously, then yields so the auth provider's async session work and effects settle. */
async function act(update: () => void) {
  flushSync(update);
  for (let tick = 0; tick < 3; tick++) {
    await new Promise(resolve => setTimeout(resolve, 0));
  }
}

const alice: AuthSession = { status: "authenticated", subject: "user-1", displayName: "Alice Admin", roles: [], permissions: [] };

describe("shell user menu", () => {
  let container: HTMLDivElement;
  let root: Root;
  let session: AuthSession;
  let manager: AuthProviderManager;

  beforeEach(() => {
    localStorage.clear();
    container = document.createElement("div");
    document.body.append(container);
    root = createRoot(container);
    session = alice;
    manager = {
      getSession: vi.fn(() => session),
      subscribe: () => () => undefined,
      getCapabilities: vi.fn(async () => ({ ownershipMode: "foundation-owned" as const, providers: [] })),
      initialize: vi.fn(async () => session),
      login: vi.fn(async () => undefined),
      handleCallback: vi.fn(async () => session),
      logout: vi.fn(async () => {
        session = { status: "anonymous", roles: [], permissions: [] };
      }),
      getAccessToken: vi.fn(async () => "token"),
      refresh: vi.fn(async () => session)
    };
  });

  afterEach(async () => {
    await act(() => root.unmount());
    container.remove();
    document.body.innerHTML = "";
  });

  async function renderShell(authManager: AuthProviderManager | null) {
    await act(() => root.render(
      <StudioAuthBoundary manager={authManager}>
        <ShellFrame accountAction={<UserMenu />} navigation={[]} panels={[]} path="/" title="Home" onNavigate={() => {}}>
          <div>content</div>
        </ShellFrame>
        <DialogHost />
      </StudioAuthBoundary>
    ));
  }

  const trigger = () => container.querySelector<HTMLButtonElement>(".user-menu-button");
  const modes = () => [...document.querySelectorAll<HTMLElement>('[role="menu"] [role="menuitemradio"]')];
  const signOutItem = () => document.querySelector<HTMLElement>('[role="menu"] [role="menuitem"]');

  /** Opens the menu from the keyboard, as Radix does for Enter on its trigger. */
  async function openMenu() {
    await act(() => trigger()!.dispatchEvent(new KeyboardEvent("keydown", { key: "Enter", bubbles: true })));
  }

  it("offers only the appearance when sign-in is off", async () => {
    await renderShell(null);
    expect(trigger()!.getAttribute("aria-label")).toBe("Appearance");

    await openMenu();

    expect(modes().map(mode => mode.textContent)).toEqual(["System", "Light", "Dark", "High contrast"]);
    expect(signOutItem()).toBeNull();
  });

  it("switches the appearance and stays open", async () => {
    await renderShell(manager);
    await openMenu();

    await act(() => modes()[2].click());

    expect(document.documentElement.getAttribute("data-theme-mode")).toBe("dark");
    expect(modes().map(mode => mode.getAttribute("aria-checked"))).toEqual(["false", "false", "true", "false"]);
  });

  it("names the signed-in user and opens the account menu from the keyboard", async () => {
    await renderShell(manager);

    expect(trigger()!.getAttribute("aria-label")).toBe("Account: Alice Admin");
    expect(trigger()!.getAttribute("aria-haspopup")).toBe("menu");

    await openMenu();

    expect(trigger()!.getAttribute("aria-expanded")).toBe("true");
    expect(document.querySelector('[role="menu"]')!.textContent).toContain("Signed in asAlice Admin");
    expect(signOutItem()!.textContent).toBe("Sign out");
    expect(document.activeElement).toBe(modes()[0]);
  });

  it("falls back to the subject when the session carries no display name", async () => {
    session = { ...alice, displayName: null };
    await renderShell(manager);

    expect(trigger()!.getAttribute("aria-label")).toBe("Account: user-1");
  });

  it("takes whole code points for the avatar initials, so a non-BMP first letter is not split", async () => {
    session = { ...alice, displayName: "\u{1D49C}da Lovelace" };
    await renderShell(manager);

    expect(trigger()!.textContent).toBe("\u{1D49C}L");
  });

  it("signs out through the provider, then hands the anonymous session to the login redirect", async () => {
    await renderShell(manager);
    await openMenu();

    await act(() => signOutItem()!.dispatchEvent(new KeyboardEvent("keydown", { key: "Enter", bubbles: true })));

    expect(manager.logout).toHaveBeenCalledTimes(1);
    // RequireAuth answers the anonymous session by starting the provider's challenge, the backend login page.
    expect(manager.login).toHaveBeenCalledTimes(1);
    expect(trigger()).toBeNull();
    expect(container.textContent).toContain("Signing in");
  });

  it("keeps the menu open and reports a failed sign-out", async () => {
    vi.spyOn(console, "error").mockImplementation(() => undefined);
    manager.logout = vi.fn(async () => {
      throw new Error("Sign-out failed with 500.");
    });
    await renderShell(manager);
    await openMenu();

    await act(() => signOutItem()!.click());

    expect(document.querySelector('[role="alert"]')!.textContent).toBe("Sign-out failed. Try again.");
    expect(signOutItem()!.hasAttribute("data-disabled")).toBe(false);
    expect(manager.login).not.toHaveBeenCalled();
    expect(trigger()).not.toBeNull();
  });

  describe("with unsaved changes on a screen", () => {
    const holdPage = (event: Event) => event.preventDefault();
    beforeEach(() => window.addEventListener("beforeunload", holdPage));
    afterEach(() => window.removeEventListener("beforeunload", holdPage));

    const question = () => document.querySelector<HTMLElement>('[role="dialog"]');
    const answer = (label: string) => act(() => [...question()!.querySelectorAll("button")].find(button => button.textContent === label)!.click());

    it("asks before signing out, and stays signed in when the user keeps editing", async () => {
      await renderShell(manager);
      await openMenu();

      await act(() => signOutItem()!.click());

      expect(question()!.textContent).toContain("Discard unsaved changes?");
      expect(document.querySelector('[role="menu"]')).toBeNull();
      expect(manager.logout).not.toHaveBeenCalled();

      await answer("Keep editing");

      expect(question()).toBeNull();
      expect(manager.logout).not.toHaveBeenCalled();
      expect(container.textContent).toContain("content");
      expect(document.activeElement).toBe(trigger());
    });

    it("signs out when the user discards the changes", async () => {
      await renderShell(manager);
      await openMenu();
      await act(() => signOutItem()!.click());

      await answer("Discard changes");

      expect(manager.logout).toHaveBeenCalledTimes(1);
      expect(manager.login).toHaveBeenCalledTimes(1);
    });

    it("reports a sign-out that fails after the user discarded the changes", async () => {
      vi.spyOn(console, "error").mockImplementation(() => undefined);
      manager.logout = vi.fn(async () => {
        throw new Error("Sign-out failed with 500.");
      });
      await renderShell(manager);
      await openMenu();
      await act(() => signOutItem()!.click());

      await answer("Discard changes");

      expect(document.querySelector('[role="alert"]')!.textContent).toBe("Sign-out failed. Try again.");
      expect(container.textContent).toContain("content");
    });
  });
});
