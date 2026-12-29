import axe from "axe-core";
import { expect, test, type Page } from "@playwright/test";

const feed = { name: "nuget.org", serviceIndex: "https://api.nuget.org/v3/index.json", trust: "Trusted", includeAll: false, includePatterns: ["Acme.*", "Elsa.Extensions.*"], directory: { watch: true, debounceWindow: "00:00:01" } };
const module = {
  id: "Elsa.Studio.Secrets", displayName: "Secrets", version: "4.0.0", status: "available", compatibility: "compatible", contributions: [{ id: "secrets", type: "http", label: "HTTP endpoints", status: "active" }],
  diagnostics: [{ source: "Elsa.Studio.Secrets", status: "warning", reason: "The module was made for an older version of Studio and may miss some features." }], manifest: { entry: "/_content/Elsa.Studio.Secrets/module.js", styles: [], capabilities: [] }
};
const registry = {
  modules: [module, { ...module, id: "Elsa.Studio.Workflows", displayName: "Workflows", status: "disabled", diagnostics: [] }],
  packages: [{ id: "Acme.Studio.Extensions.With.A.Long.Name", version: "1.0.0-preview.1234", feedName: "nuget.org", sourceName: "", installPath: "/app/packages/acme.studio.extensions", dependencies: [{ id: "Elsa.Studio.Core", versionRange: "[4.0.0, )", group: "net10.0" }] }],
  dropFolderPackages: [{ fileName: "Acme.Studio.Extensions.With.A.Long.Name.1.0.0-preview.1234.nupkg", size: 123456, lastWriteTimeUtc: "2026-01-01T00:00:00Z" }],
  feeds: [feed, { ...feed, name: "local", serviceIndex: null, directoryPath: "/app/packages", trust: "Untrusted", includeAll: true }],
  retentionPolicy: { status: "Supported", keepNewestInactiveVersionsPerPackage: 1 },
  capabilities: { canUploadPackages: true, canManageFeeds: true, canPrunePackages: true, canReconcile: true, canManageRetentionPolicy: true }, diagnostics: []
};
const report = {
  mode: "Preview", status: "Preview", rootLabel: "default", rootIdentity: {}, enrollmentEpoch: 1, retention: {}, protectionKnowledge: "Known", inventoryComplete: true, diagnostics: [], inventoryIssues: [],
  candidates: [{ install: { packageId: "Acme.Widget", version: "1.0.0" }, classification: "Eligible", reasons: [], physicalOutcome: null }]
};

async function open(page: Page, path: string, theme: string) {
  // A button fades from busy to enabled, and halfway its colors have too little contrast for axe.
  await page.emulateMedia({ reducedMotion: "reduce" });
  await page.route("**/_elsa/module-management/registry", route => route.fulfill({ json: registry }));
  await page.route("**/_elsa/module-management/prune", route => route.fulfill({ json: report }));
  await page.goto(`/module-management.html?theme=${theme}&open=${encodeURIComponent(path)}`);
}

async function expectGoodLayout(page: Page, name: string) {
  expect(await page.evaluate(() => Math.max(...Array.from(document.querySelectorAll("section, footer"), element => element.getBoundingClientRect().right)) - innerWidth)).toBeLessThanOrEqual(0);
  await page.addScriptTag({ content: axe.source });
  const violations = await page.evaluate(async () => (await (window as unknown as { axe: typeof axe }).axe.run(document, { runOnly: ["wcag2a", "wcag2aa"] })).violations.map(item => `${item.id}: ${item.nodes.map(node => node.target).join(", ")}`));
  expect(violations).toEqual([]);
  await page.screenshot({ path: test.info().outputPath(`${name}.png`), fullPage: true });
}

for (const [theme, width] of [["light", 320], ["dark", 1280]] as const) {
  test.describe(`${theme}, ${width} px`, () => {
    test.use({ viewport: { width, height: 900 } });

    test("the modules list and a module fit the screen", async ({ page }) => {
      await open(page, "/settings/modules?host=studio", theme);
      await expect(page.getByRole("row")).toHaveCount(4);
      await expectGoodLayout(page, "modules");
      await page.getByText("Secrets", { exact: true }).click();
      await expect(page.getByRole("heading", { name: "Problems" })).toBeVisible();
      await page.getByRole("button", { name: "Manifest" }).click();
      await expectGoodLayout(page, "module");
    });

    test("package feeds, with a cleanup preview and the feed dialog, fit the screen", async ({ page }) => {
      await open(page, "/settings/package-feeds?host=studio", theme);
      await page.getByRole("button", { name: "Preview cleanup" }).click();
      await expect(page.getByRole("button", { name: "Delete 1 version" })).toBeVisible();
      await expectGoodLayout(page, "package-feeds");
      await page.getByRole("button", { name: "New feed" }).click();
      await page.getByRole("button", { name: "Create" }).click();
      await expect(page.getByText("Enter a name.")).toBeVisible();
      await expectGoodLayout(page, "new-feed");
    });
  });
}
