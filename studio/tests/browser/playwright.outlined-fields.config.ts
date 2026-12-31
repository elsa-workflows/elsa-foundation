import { defineConfig } from "@playwright/test";
const evidence = process.env.OUTLINED_EVIDENCE ?? "outlined-report";
const port = Number(process.env.OUTLINED_PORT ?? "4197");
if (!Number.isInteger(port) || port < 1024 || port > 65535) throw new Error("Use an owned unprivileged Outlined gallery port.");
const baseURL = `http://127.0.0.1:${port}`;
export default defineConfig({
  testDir: ".", testMatch: "outlined-fields.spec.ts", workers: 1, retries: 0,
  metadata: { outlinedCases: 6, outlinedBaseURL: baseURL },
  outputDir: `${evidence}/results`,
  reporter: [["line"], ["json", { outputFile: `${evidence}/playwright.json` }], ["html", { outputFolder: `${evidence}/html`, open: "never" }]],
  use: { baseURL, viewport: { width: 1100, height: 1000 }, trace: "retain-on-failure" },
  // Listener or entry readiness does not prove its static dependency graph has settled.
  webServer: { command: `pnpm exec vite --config vite.outlined-fields.config.ts --port ${port} --strictPort`, url: `${baseURL}/__outlined-ready`, reuseExistingServer: false }
});
