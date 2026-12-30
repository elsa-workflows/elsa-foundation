import { expect, test, type Page } from "@playwright/test";
import { mkdir, writeFile } from "node:fs/promises";
import { resolve } from "node:path";
import axe from "axe-core";
import type { StudioBrandingConfig } from "../../src/essentials/Elsa.Studio.Hosting/Client/src/app/runtime";

const provider = "aspnetcore-identity";
const loginPage = "<!doctype html><title>Sign in</title><h1>Backend sign-in page</h1>";

/**
 * Answers the backend identity routes the shell's real auth wiring calls, with one local provider whose
 * challenge is the backend login page. Signing out flips the session to anonymous, as the backend does.
 */
async function mockIdentity(page: Page, options: { displayName?: string; signedIn?: boolean } = {}) {
  const state = { signedIn: options.signedIn ?? true, logoutCalls: [] as string[] };
  await page.route("**/_elsa/identity/**", async route => {
    const url = new URL(route.request().url());
    const path = url.pathname.replace("/_elsa/identity/", "");
    if (path === "bootstrap") {
      return route.fulfill({ json: { ownershipMode: "foundation-owned", providers: [
        { id: provider, kind: "local", displayName: "Elsa", isDefault: true, enabled: true, challenge: { url: "/_elsa/identity/login", method: "GET" } }
      ] } });
    }
    if (path === "session") {
      return state.signedIn
        ? route.fulfill({ json: { status: "authenticated", subject: "user-1", displayName: options.displayName ?? "Alice Admin", tenantId: "default", roles: [], permissions: ["*"], provider: { id: provider, kind: "local" } } })
        : route.fulfill({ status: 401 });
    }
    if (path === "capabilities") {
      return route.fulfill({ json: { ownershipMode: "foundation-owned", providers: [] } });
    }
    if (path === `logout/${provider}` && route.request().method() === "POST") {
      state.logoutCalls.push(url.pathname);
      state.signedIn = false;
      return route.fulfill({ status: 204 });
    }
    if (path === "login") {
      return route.fulfill({ contentType: "text/html", body: loginPage });
    }
    return route.fulfill({ status: 404 });
  });
  return state;
}

type UserMenuOptions = {
  theme?: "light" | "dark";
  displayName?: string;
  signedIn?: boolean;
  assistant?: boolean | "dense";
  account?: boolean;
  authEnabled?: boolean;
  branding?: StudioBrandingConfig;
};

async function openShell(page: Page, options: UserMenuOptions = {}) {
  const theme = options.theme ?? "light";
  const state = await mockIdentity(page, options);
  if (options.branding) await page.addInitScript(branding => {
    window.__ELSA_STUDIO_RUNTIME__ = { branding };
  }, options.branding);
  const query = new URLSearchParams({
    mode: "user-menu",
    theme,
    assistant: options.assistant === "dense" ? "dense" : options.assistant ? "1" : "0",
    auth: options.authEnabled === false ? "off" : "on",
    account: options.account === false ? "off" : "on"
  });
  await page.goto(`/dashboard?${query}`);
  await expect(page.locator("html")).toHaveAttribute("data-theme-mode", theme);
  await expect(page.locator(".main-frame")).toBeVisible();
  await page.evaluate(() => document.fonts.ready);
  return state;
}

const account = (page: Page, displayName = "Alice Admin") => page.getByRole("button", { name: `Account: ${displayName}` });

async function readShellGeometry(page: Page) {
  return page.evaluate(() => {
    const dimensions = (element: HTMLElement) => {
      const rect = element.getBoundingClientRect();
      return {
        left: rect.left,
        right: rect.right,
        width: rect.width,
        top: rect.top,
        bottom: rect.bottom,
        height: rect.height,
        clientWidth: element.clientWidth,
        scrollWidth: element.scrollWidth,
        scrollLeft: element.scrollLeft
      };
    };
    const frame = document.querySelector<HTMLElement>(".main-frame")!;
    const actions = document.querySelector<HTMLElement>(".topbar-actions")!;
    const content = document.querySelector<HTMLElement>(".content")!;
    const bodyStyle = getComputedStyle(document.body);
    const describe = (selector: string) => {
      const element = document.querySelector<HTMLElement>(selector);
      return element ? dimensions(element) : null;
    };
    return {
      layout: {
        appearance: document.documentElement.getAttribute("data-theme-appearance"),
        fonts: document.fonts.status,
        body: { ...dimensions(document.body), margin: bodyStyle.margin, padding: bodyStyle.padding, overflow: bodyStyle.overflow },
        shell: dimensions(document.querySelector<HTMLElement>(".studio-shell")!),
        topbar: dimensions(document.querySelector<HTMLElement>(".topbar")!),
        visualViewport: { width: window.visualViewport?.width, offsetLeft: window.visualViewport?.offsetLeft }
      },
      document: { scrollX: window.scrollX, clientWidth: document.documentElement.clientWidth, scrollWidth: document.documentElement.scrollWidth },
      frame: dimensions(frame),
      actions: dimensions(actions),
      content: dimensions(content),
      controls: {
        assistant: describe(".topbar-actions .assistant-launcher"),
        github: describe('.topbar-actions a[aria-label="GitHub"]'),
        documentation: describe('.topbar-actions a[aria-label="Documentation"]'),
        appearance: describe('.topbar-actions [aria-label="Appearance"]'),
        account: describe(".topbar-actions .user-menu-button")
      }
    };
  });
}

async function attachShellGeometry(label: string, geometry: unknown, screenshot: Buffer) {
  await test.info().attach(`${label}-geometry.json`, { body: JSON.stringify(geometry, null, 2), contentType: "application/json" });
  await test.info().attach(`${label}.png`, { body: screenshot, contentType: "image/png" });
}

function expectHeaderToFit(geometry: Awaited<ReturnType<typeof readShellGeometry>>, width: number) {
  const diagnostic = JSON.stringify(geometry, null, 2);
  for (const element of [geometry.document, geometry.layout.shell, geometry.frame, geometry.actions]) {
    expect(element.scrollWidth, diagnostic).toBe(element.clientWidth);
  }
  for (const control of [geometry.frame, geometry.layout.topbar, ...Object.values(geometry.controls)]) {
    if (!control) continue;
    expect(control.left, diagnostic).toBeGreaterThanOrEqual(0);
    expect(control.right, diagnostic).toBeLessThanOrEqual(width);
  }
}

async function expectNoSeriousAxeViolations(page: Page) {
  await page.addScriptTag({ content: axe.source });
  const violations = await page.evaluate(async () => {
    const result = await (window as Window & {
      axe: { run: (context: object, options: object) => Promise<{ violations: Array<{ id: string; impact: string | null; help: string; nodes: unknown[] }> }> };
    }).axe.run({ include: [[".user-menu"], [".shell-menu-content"]] }, { resultTypes: ["violations"] });
    return result.violations.filter(violation => violation.impact === "critical" || violation.impact === "serious");
  });
  await test.info().attach("axe-critical-serious.json", { body: JSON.stringify(violations, null, 2), contentType: "application/json" });
  expect(violations).toEqual([]);
}

test.describe("shell user menu", () => {
  test.use({ viewport: { width: 1440, height: 900 }, deviceScaleFactor: 2 });

  test("names the signed-in user and offers Sign out", async ({ page }) => {
    await openShell(page);

    await expect(account(page)).toBeVisible();
    await account(page).click();

    const menu = page.getByRole("menu");
    await expect(menu).toContainText("Signed in as");
    await expect(menu).toContainText("Alice Admin");
    await expect(menu.getByRole("menuitem", { name: "Sign out" })).toBeVisible();
  });

  test("opens from the keyboard and returns focus on Escape", async ({ page }) => {
    await openShell(page);

    await account(page).focus();
    await page.keyboard.press("Enter");
    await expect(page.getByRole("menu")).toBeVisible();
    // The open menu hides the rest of the page from assistive tech, trigger included, so read it by class.
    await expect(page.locator(".user-menu-button:visible")).toHaveAttribute("aria-expanded", "true");
    await expect(page.getByRole("menuitem", { name: "Sign out" })).toBeFocused();

    await page.keyboard.press("Escape");
    await expect(page.getByRole("menu")).toHaveCount(0);
    await expect(account(page)).toBeFocused();
  });

  test("asks before signing out with unsaved work, and returns to the shell when the user keeps editing", async ({ page }) => {
    const state = await openShell(page);
    // Stands in for a screen with unsaved changes.
    await page.evaluate(() => window.addEventListener("beforeunload", event => event.preventDefault()));
    await account(page).click();
    await page.getByRole("menuitem", { name: "Sign out" }).click();

    const question = page.getByRole("dialog", { name: "Discard unsaved changes?" });
    await expect(question.getByRole("button", { name: "Keep editing" })).toBeFocused();
    await page.keyboard.press("Enter");

    await expect(question).toHaveCount(0);
    await expect(account(page)).toBeFocused();
    expect(state.logoutCalls).toEqual([]);
  });

  for (const width of [320, 360]) {
    test(`account action fits and preserves shell position at ${width}px`, async ({ page }) => {
      await page.setViewportSize({ width, height: 900 });
      await page.emulateMedia({ reducedMotion: "reduce" });
      const displayName = "Administrator";
      await openShell(page, { displayName, assistant: true });

      const before = await readShellGeometry(page);
      const beforeScreenshot = await page.screenshot();
      const accountBounds = await account(page, displayName).boundingBox();
      const launcherBounds = await page.locator(".assistant-launcher").boundingBox();
      expect(accountBounds).not.toBeNull();
      expect(launcherBounds).not.toBeNull();
      const launcher = page.locator(".assistant-launcher");
      await expect(launcher).toBeVisible();
      await expect(page.locator(".assistant-session-indicator")).toContainText("1 waiting");
      await page.mouse.click(launcherBounds!.x + launcherBounds!.width / 2, launcherBounds!.y + launcherBounds!.height / 2);
      await expect(launcher).toHaveAttribute("aria-expanded", "true");
      await page.mouse.click(launcherBounds!.x + launcherBounds!.width / 2, launcherBounds!.y + launcherBounds!.height / 2);
      await expect(launcher).toHaveAttribute("aria-expanded", "false");
      const afterAssistant = await readShellGeometry(page);
      const afterAssistantScreenshot = await page.screenshot();

      // Use a physical pointer at the button center; locator.click() can itself scroll an offscreen target.
      await page.mouse.click(Math.min(accountBounds!.x + accountBounds!.width / 2, width - 2), accountBounds!.y + accountBounds!.height / 2);
      await expect(page.getByRole("menuitem", { name: "Sign out" })).toBeVisible();
      const afterOpen = await readShellGeometry(page);
      await page.keyboard.press("Escape");
      await expect(page.getByRole("menu")).toHaveCount(0);
      await expect(account(page, displayName)).toBeFocused();
      const afterClose = await readShellGeometry(page);

      await attachShellGeometry(`account-scroll-${width}-before`, before, beforeScreenshot);
      await attachShellGeometry(`account-scroll-${width}-after-assistant`, afterAssistant, afterAssistantScreenshot);
      await attachShellGeometry(`account-scroll-${width}-after-close`, afterClose, await page.screenshot());

      const controls = Object.values(before.controls).filter((control): control is NonNullable<typeof control> => control !== null);
      const measuredOutcome = {
        allDirectControlsWithinViewport: controls.every(control => control.left >= 0 && control.right <= width),
        actionsHaveNoHorizontalOverflow: before.actions.scrollWidth === before.actions.clientWidth,
        frameHasNoHorizontalOverflow: before.frame.scrollWidth === before.frame.clientWidth,
        documentHasNoHorizontalOverflow: before.document.scrollWidth === before.document.clientWidth,
        documentScrollAfterAssistant: afterAssistant.document.scrollX,
        documentScrollAfterOpen: afterOpen.document.scrollX,
        documentScrollAfterEscape: afterClose.document.scrollX,
        frameScrollAfterAssistant: afterAssistant.frame.scrollLeft,
        contentLeftAfterAssistant: afterAssistant.content.left,
        frameScrollAfterOpen: afterOpen.frame.scrollLeft,
        frameScrollAfterEscape: afterClose.frame.scrollLeft,
        contentLeftAfterEscape: afterClose.content.left
      };
      expect(measuredOutcome, JSON.stringify({ before, afterOpen, afterClose }, null, 2)).toEqual({
        allDirectControlsWithinViewport: true,
        actionsHaveNoHorizontalOverflow: true,
        frameHasNoHorizontalOverflow: true,
        documentHasNoHorizontalOverflow: true,
        documentScrollAfterAssistant: before.document.scrollX,
        documentScrollAfterOpen: before.document.scrollX,
        documentScrollAfterEscape: before.document.scrollX,
        frameScrollAfterAssistant: before.frame.scrollLeft,
        contentLeftAfterAssistant: before.content.left,
        frameScrollAfterOpen: before.frame.scrollLeft,
        frameScrollAfterEscape: before.frame.scrollLeft,
        contentLeftAfterEscape: before.content.left
      });
      await page.getByRole("button", { name: "Appearance", exact: true }).focus();
      await page.keyboard.press("Tab");
      await expect(account(page, displayName)).toBeFocused();
    });
  }

  for (const width of [640, 641, 1024, 1025]) {
    test(`changes narrow header density at ${width}px`, async ({ page }) => {
      await page.setViewportSize({ width, height: 900 });
      await openShell(page, { displayName: "Administrator", assistant: true });
      const geometry = await readShellGeometry(page);
      expectHeaderToFit(geometry, width);
      // The account is at the foot of the area rail, or in the top bar when a phone has the areas at the bottom.
      await expect(page.locator(width > 640 ? ".shell-rail .user-menu-button" : ".topbar .user-menu-button")).toBeVisible();
      const accountBounds = await account(page, "Administrator").boundingBox();
      expect(accountBounds).not.toBeNull();
      expect(accountBounds!.x).toBeGreaterThanOrEqual(0);
      expect(accountBounds!.x + accountBounds!.width).toBeLessThanOrEqual(width);
    });
  }

  test("signs out with the keyboard at 320px", async ({ page }) => {
    await page.setViewportSize({ width: 320, height: 900 });
    const state = await openShell(page);
    await account(page).focus();
    await page.keyboard.press("Enter");
    await page.keyboard.press("End");
    await expect(page.getByRole("menuitem", { name: "Sign out", exact: true })).toBeFocused();
    await page.keyboard.press("Enter");
    await expect(page.getByRole("heading", { name: "Backend sign-in page" })).toBeVisible();
    expect(state.logoutCalls).toEqual([`/_elsa/identity/logout/${provider}`]);
  });

  test("reaches the last theme by scrolling on a phone in landscape", async ({ page }) => {
    await page.setViewportSize({ width: 640, height: 260 });
    await openShell(page);
    await page.getByRole("button", { name: "Appearance", exact: true }).click();
    const last = page.getByRole("menuitemradio").last();
    await expect(last).not.toBeInViewport({ ratio: 1 });
    await page.getByRole("menu").hover();
    await page.mouse.wheel(0, 600);
    await expect(last).toBeInViewport({ ratio: 1 });
  });

  test("fits a dense assistant status summary into a 320px top bar as an icon", async ({ page }) => {
    await page.setViewportSize({ width: 320, height: 900 });
    await openShell(page, { displayName: "Administrator", assistant: "dense" });
    const geometry = await readShellGeometry(page);
    await attachShellGeometry("dense-assistant-320", geometry, await page.screenshot());
    const indicator = page.locator(".assistant-session-indicator");
    await expect(indicator).toHaveAttribute("aria-label", "1 active or background assistant sessions, 2 waiting, 1 blocked, 1 failed, 3 pending proposals, 2 pending artifacts, 1 pending prompts, 1 child sessions");
    expect(geometry.controls.assistant).not.toBeNull();
    expectHeaderToFit(geometry, 320);
  });

  test("keeps the product links when the shell omits the account action", async ({ page }) => {
    await openShell(page, { account: false, assistant: true });
    await expect(page.locator(".user-menu-button")).toHaveCount(0);
    await expect(page.getByRole("link", { name: "GitHub" })).toHaveAttribute("href", "https://github.com/elsa-workflows/elsa-foundation");
    await expect(page.getByRole("link", { name: "Documentation" })).toHaveAttribute("href", "https://docs.elsaworkflows.io");
    expectHeaderToFit(await readShellGeometry(page), 1440);
  });

  test("switches the mode and the theme at 320px when sign-in is off", async ({ page }) => {
    await page.setViewportSize({ width: 320, height: 900 });
    await openShell(page, { authEnabled: false, assistant: true });
    expectHeaderToFit(await readShellGeometry(page), 320);
    await expect(page.locator(".user-menu-button")).toHaveCount(0);
    await page.getByRole("button", { name: "Appearance", exact: true }).click();
    for (const [name, appearance] of [["Dark", "dark"], ["High contrast", "high-contrast"], ["Light", "light"]]) {
      await page.getByRole("menuitemradio", { name }).click();
      await expect(page.getByRole("menuitemradio", { name })).toBeChecked();
      await expect(page.locator("html")).toHaveAttribute("data-theme-appearance", appearance);
    }
    await page.getByRole("group", { name: "Theme" }).getByRole("menuitemradio", { name: "Yellow" }).click();
    await expect(page.locator("html")).toHaveAttribute("data-studio-theme", "rose yellow");
    await page.keyboard.press("Escape");
    await expect(page.getByRole("button", { name: "Appearance", exact: true })).toBeFocused();
  });

  test("signs out through the provider and lands on the backend sign-in page", async ({ page }) => {
    const state = await openShell(page);

    await account(page).click();
    await page.getByRole("menuitem", { name: "Sign out" }).click();

    await expect(page.getByRole("heading", { name: "Backend sign-in page" })).toBeVisible();
    expect(state.logoutCalls).toEqual([`/_elsa/identity/logout/${provider}`]);
    const landed = new URL(page.url());
    expect(landed.pathname).toBe("/_elsa/identity/login");
    expect(new URL(landed.searchParams.get("returnUrl")!, landed.origin).pathname).toBe("/dashboard");
  });

  for (const theme of ["light", "dark"] as const) {
    test(`${theme}: the open menu has no serious accessibility violations`, async ({ page }) => {
      await openShell(page, { theme });
      await account(page).click();
      await expect(page.getByRole("menuitem", { name: "Sign out" })).toBeVisible();

      // Color contrast is part of the axe run, so this is also the legibility check for the mode.
      await expectNoSeriousAxeViolations(page);

      const shot = await page.screenshot({ clip: { x: 0, y: 660, width: 480, height: 240 } });
      await test.info().attach(`user-menu-${theme}.png`, { body: shot, contentType: "image/png" });
      if (process.env.USER_MENU_SCREENSHOT_DIR) {
        const dir = resolve(process.cwd(), process.env.USER_MENU_SCREENSHOT_DIR);
        await mkdir(dir, { recursive: true });
        await writeFile(resolve(dir, `user-menu-${theme}.png`), shot);
      }
    });
  }
});


test.describe("host branding resource links", () => {
  test("uses configured help/privacy destinations and visible product name", async ({ page }) => {
    await openShell(page, { branding: { productName: "Northstar Studio", subtitle: "Private workspace", helpUrl: "https://support.northstar.example/help", privacyUrl: "/privacy" } });
    await expect(page.locator(".shell-brand")).toHaveAttribute("aria-label", "Northstar Studio");
    await expect(page.getByRole("link", { name: "Help", exact: true })).toHaveAttribute("href", "https://support.northstar.example/help");
    await expect(page.getByRole("link", { name: "Privacy", exact: true })).toHaveAttribute("href", "/privacy");
    await expect(page.getByRole("link", { name: "GitHub", exact: true })).toHaveCount(0);
    await expect(page.getByRole("link", { name: "Documentation", exact: true })).toHaveCount(0);
  });

  test("lists the links in search on a phone, and leaves out empty ones", async ({ page }) => {
    await page.setViewportSize({ width: 320, height: 900 });
    await openShell(page, { branding: { helpUrl: "https://support.northstar.example/help", privacyUrl: "" } });
    await expect(page.locator(".topbar-actions > a")).toHaveCount(0);
    await page.getByRole("button", { name: "Search or jump to a page", exact: true }).click();
    await page.getByRole("combobox", { name: "Page", exact: true }).fill("help");
    await expect(page.getByRole("option")).toHaveText([/^Help/]);
  });

  test("hides rejected configured links instead of restoring product links", async ({ page }) => {
    await openShell(page, { branding: { helpUrl: "javascript:alert(1)", privacyUrl: "//untrusted.example/privacy" } });
    await expect(page.locator(".topbar-actions > a")).toHaveCount(0);
  });
});
