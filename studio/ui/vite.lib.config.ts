import { releaseInventory } from "../vite.release-inventory";
import { resolve } from "node:path";
import { defineConfig } from "vite";
import react from "@vitejs/plugin-react";
import dts from "vite-plugin-dts";

/**
 * Builds the published `@elsa-workflows/studio-ui` package. Workspace consumers use `src/` directly.
 *
 * `rollupTypes` takes its entry point from `publishConfig.types` in package.json, so that field must stay:
 * the top-level `types` points at `src/` for workspace consumers.
 */
export default defineConfig({
  plugins: [releaseInventory("npm"),
    react(),
    dts({
      rollupTypes: true,
      insertTypesEntry: true,
      tsconfigPath: resolve(__dirname, "tsconfig.json"),
      exclude: ["**/__tests__/**"]
    })
  ],
  define: {
    "process.env.NODE_ENV": JSON.stringify("production")
  },
  build: {
    outDir: "dist",
    emptyOutDir: true,
    sourcemap: true,
    lib: {
      entry: resolve(__dirname, "src/index.ts"),
      formats: ["es"],
      fileName: () => "index.js"
    },
    rollupOptions: {
      external: ["react", "react/jsx-runtime", "react-dom", "@elsa-workflows/studio-sdk"]
    }
  }
});
