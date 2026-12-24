import { expect, test, type Page } from "@playwright/test";
import { isFieldUnobscured } from "../visibleContent";

const fixtures = [
  {
    id: "secret",
    path: "/secret-scopes.html?overlay=list",
    opener: "New secret",
    dialog: "New secret",
    field: "Technical name",
    empty: "No secrets yet"
  },
  {
    id: "connection",
    path: "/connection-secrets.html",
    opener: "New connection",
    dialog: "New connection",
    field: "Name",
    empty: "No connections yet"
  }
] as const;

const appearances = [
  { id: "porcelain-light", query: "theme=porcelain&mode=light", theme: "builtin:porcelain", mode: "light" },
  { id: "graphite-dark", query: "theme=graphite&mode=dark", theme: "builtin:graphite", mode: "dark" }
] as const;

const viewports = [
  { id: "desktop", width: 1440, height: 900 },
  { id: "narrow", width: 390, height: 844 }
] as const;

async function openEmptyCreate(page: Page, fixture: typeof fixtures[number], query: string) {
  const url = fixture.path.includes("?") ? `${fixture.path}&${query}` : `${fixture.path}?${query}`;
  await page.goto(url);
  const empty = page.locator(".studio-collection-empty");
  await expect(empty.getByRole("heading", { name: fixture.empty, exact: true })).toBeVisible();
  await page.locator(".studio-page-header").getByRole("button", { name: fixture.opener, exact: true }).click();
  const dialog = page.getByRole("dialog", { name: fixture.dialog, exact: true });
  await expect(dialog).toBeVisible();
  return { dialog, empty };
}

function isolationAtField(field: HTMLElement) {
  const dialog = field.closest<HTMLElement>('[role="dialog"]');
  const empty = document.querySelector<HTMLElement>(".studio-collection-empty");
  const overlay = document.querySelector<HTMLElement>(".studio-dialog-overlay");
  const rect = field.getBoundingClientRect();
  const hit = document.elementFromPoint(rect.left + Math.min(8, rect.width / 2), rect.top + Math.min(8, rect.height / 2));
  const enter = dialog?.getAnimations().find((animation): animation is CSSAnimation =>
    animation instanceof CSSAnimation && animation.animationName === "studio-dialog-in");
  const from = enter?.effect instanceof KeyframeEffect ? enter.effect.getKeyframes()[0] : undefined;
  return {
    dialogOpacity: dialog ? Number(getComputedStyle(dialog).opacity) : 0,
    overlay: Boolean(overlay),
    overlayIsolation: overlay ? getComputedStyle(overlay).isolation : "",
    dialogIsolation: dialog ? getComputedStyle(dialog).isolation : "",
    emptyPointerEvents: empty ? getComputedStyle(empty).pointerEvents : "",
    hitDialog: Boolean(hit?.closest('[role="dialog"]')),
    hitEmpty: Boolean(hit?.closest(".studio-collection-empty")),
    enterOpacityFrom: from && "opacity" in from ? String(from.opacity ?? "") : ""
  };
}

for (const fixture of fixtures) {
  for (const viewport of viewports) {
    for (const appearance of appearances) {
      test(`${fixture.dialog} covers the empty list at ${viewport.id} ${appearance.id}`, async ({ page }, info) => {
        await page.setViewportSize({ width: viewport.width, height: viewport.height });
        await page.emulateMedia({ colorScheme: appearance.mode, reducedMotion: "no-preference" });
        const { dialog, empty } = await openEmptyCreate(page, fixture, appearance.query);
        await expect(page.locator("html")).toHaveAttribute("data-theme", appearance.theme);
        await expect(page.locator("html")).toHaveAttribute("data-theme-mode", appearance.mode);

        const field = dialog.getByLabel(fixture.field, { exact: true });
        await expect(field).toBeVisible();
        const shotName = `${fixture.id}-${viewport.id}-${appearance.id}.png`;
        const firstPaint = await page.screenshot({ animations: "allow" });
        await info.attach(`first-paint-${shotName}`, { body: firstPaint, contentType: "image/png" });
        const shot = await page.screenshot({ animations: "disabled" });
        await info.attach(shotName, { body: shot, contentType: "image/png" });
        const shotDir = process.env.DIALOG_ISOLATION_SHOTS;
        if (shotDir) {
          await page.screenshot({ path: `${shotDir}/first-paint-${shotName}`, animations: "allow" });
          await page.screenshot({ path: `${shotDir}/${shotName}`, animations: "disabled" });
        }

        await expect(page.locator(".studio-dialog-overlay")).toHaveCount(1);
        await expect(empty).toHaveCSS("pointer-events", "none");
        const isolation = await field.evaluate(isolationAtField);
        expect(isolation.overlay, JSON.stringify(isolation)).toBe(true);
        expect(isolation.overlayIsolation).toBe("isolate");
        expect(isolation.dialogIsolation).toBe("isolate");
        expect(isolation.dialogOpacity).toBe(1);
        expect(isolation.enterOpacityFrom === "" || isolation.enterOpacityFrom === "1").toBe(true);
        expect(isolation.emptyPointerEvents).toBe("none");
        expect(isolation.hitDialog).toBe(true);
        expect(isolation.hitEmpty).toBe(false);
        expect(await field.evaluate(isFieldUnobscured)).toBe(true);
      });
    }
  }
}
