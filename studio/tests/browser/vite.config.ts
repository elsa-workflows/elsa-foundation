import { defineConfig, searchForWorkspaceRoot } from "vite";
import react from "@vitejs/plugin-react";
import { resolve } from "node:path";
import { minimalLogEntries } from "./minimalStudioData";
import { backendStreamProbe } from "./backendStreamProbe";

export default defineConfig({
  root: __dirname,
  // Keep the fixture optimizer separate from package builds and other Vite entry points.
  // Sharing their cache invalidates dependency URLs in already-open browser sessions.
  cacheDir: resolve(__dirname, "../../node_modules/.vite/browser"),
  plugins: [react(), {
    name: "outlined-fixture-readiness",
    configureServer(server) {
      let ready: Promise<void> | undefined;
      server.middlewares.use(async (request, response, next) => {
        if (request.url !== "/__outlined-ready") return next();
        ready ??= (async () => {
          const entry = await server.transformRequest("/outlinedFieldsFixture.tsx");
          if (!entry) throw new Error("The Outlined fixture entry could not be transformed.");
          // Vite schedules static-import warmups after transforming the entry. Its public idle
          // boundary includes those transforms; listener/entry readiness alone does not.
          await server.waitForRequestsIdle();
        })();
        try {
          await ready;
          response.writeHead(200, { "Content-Type": "text/plain" });
          response.end("Outlined fixture dependency graph ready");
        } catch (error) {
          server.config.logger.error(String(error));
          response.writeHead(503, { "Content-Type": "text/plain" });
          response.end("Outlined fixture dependency graph unavailable");
        }
      });
    }
  }, {
    name: "minimal-log-browser-witness",
    configureServer(server) {
      server.middlewares.use(backendStreamProbe);
      server.middlewares.use((request, response, next) => {
        const url = new URL(request.url ?? "/", "http://fixture");
        if (!url.pathname.startsWith("/_elsa/studio/diagnostics/structured-logs/")) return next();
        if (url.pathname.endsWith("/stream")) {
          response.writeHead(200, { "Content-Type": "text/event-stream", "Cache-Control": "no-cache" });
          response.write(": connected\n\n");
          const heartbeat = setInterval(() => response.write(": heartbeat\n\n"), 15_000);
          response.on("close", () => clearInterval(heartbeat));
          return;
        }
        response.setHeader("Content-Type", "application/json");
        if (url.pathname.endsWith("/sources")) return response.end(JSON.stringify([{ id: "server", displayName: "Server" }, { id: "studio", displayName: "Studio" }]));
        if (url.pathname.endsWith("/recent")) {
          const category = url.searchParams.get("category") ?? "";
          return response.end(JSON.stringify(category === "empty" ? [] : minimalLogEntries.filter(entry => !category || entry.category.includes(category))));
        }
        next();
      });
    }
  }],
  optimizeDeps: {
    // A first-use optimizer reload discards in-flight mocked authoring sessions.
    include: ["@microsoft/signalr"],
    // Optimized together with lucide-react, it splits that package into a file per icon, and every page loads all 1,500.
    exclude: ["lucide-react/dynamicIconImports"]
  },
  resolve: {
    alias: {
      "@elsa-workflows/studio-sdk": resolve(__dirname, "../../src/essentials/Elsa.Studio.Hosting/Client/src/sdk/index.ts"),
      "@elsa-workflows/studio-ui/styles.css": resolve(__dirname, "../../ui/src/styles.css"),
      "@elsa-workflows/studio-ui/internal/useNoticeTimer": resolve(__dirname, "../../ui/src/feedback/useNoticeTimer.ts"),
      "@elsa-workflows/studio-ui": resolve(__dirname, "../../ui/src/index.ts"),
      "@elsa-workflows/studio-code-editor": resolve(__dirname, "../../src/essentials/Elsa.Studio.CodeEditor/Client/src/index.ts"),
      "@microsoft/signalr": resolve(__dirname, "../../../modules/ConsoleStream/studio/Elsa.Studio.ConsoleStream/Client/node_modules/@microsoft/signalr"),
      "@xyflow/react": resolve(__dirname, "../../../modules/Workflows/studio/Elsa.Studio.Workflows/Client/node_modules/@xyflow/react")
    }
  },
  server: {
    fs: {
      allow: [searchForWorkspaceRoot(__dirname), resolve(__dirname, "../../../modules")]
    },
    host: "127.0.0.1",
    port: Number(process.env.STUDIO_BROWSER_PORT ?? 4179),
    strictPort: true
  }
});
