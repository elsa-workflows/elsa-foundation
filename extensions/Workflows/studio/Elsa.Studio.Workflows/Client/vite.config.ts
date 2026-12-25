import { resolve } from "node:path";
import { defineModuleConfig } from "../../../../../studio/vite.module.base";
import { mergeConfig } from "vite";

export default mergeConfig(
  defineModuleConfig({
    root: __dirname,
    outDir: "../wwwroot/studio/modules/workflows",
    extraExternals: ["@tanstack/react-query"]
  }),
  {
    // Appended to the shared Studio setup: a longer default for vi.waitFor in this module's tests only.
    test: { setupFiles: [resolve(__dirname, "src/testing/waitForDefault.setup.ts")] },
    build: {
      manifest: true,
      cssCodeSplit: true,
      rollupOptions: {
        output: {
          // Keep the rich editor deferred and each downloaded chunk within the module budget.
          manualChunks(id) {
            if (id.includes("/@codemirror/view/")) return "code-editor-view";
          }
        }
      }
    }
  }
);
