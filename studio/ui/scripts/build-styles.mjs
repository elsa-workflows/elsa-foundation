/**
 * Emits the published stylesheets of `@elsa-workflows/studio-ui`: `dist/styles.css` is
 * `src/styles.css` with its imports inlined, `dist/tokens.css` holds the design tokens alone. The lint rules
 * go beside them, because they read the tokens from there, and so does the page check for tests.
 */
import { copyFileSync, cpSync, readFileSync, writeFileSync } from "node:fs";
import { dirname, resolve } from "node:path";

const packageRoot = resolve(import.meta.dirname, "..");

function inlineImports(path) {
  return readFileSync(path, "utf8").replace(/^@import "(\.\/[^"\n]+\.css)";$/gm,
    (_, imported) => inlineImports(resolve(dirname(path), imported)));
}

copyFileSync(resolve(packageRoot, "src/tokens.css"), resolve(packageRoot, "dist/tokens.css"));
writeFileSync(resolve(packageRoot, "dist/styles.css"), inlineImports(resolve(packageRoot, "src/styles.css")));
for (const folder of ["lint", "testing"]) {
  cpSync(resolve(packageRoot, "src", folder), resolve(packageRoot, "dist", folder), { recursive: true, filter: path => !path.endsWith("__tests__") });
}
