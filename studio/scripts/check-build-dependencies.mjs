import console from "node:console";
import { readFileSync, statSync } from "node:fs";
import { join } from "node:path";
import process from "node:process";

const packages = JSON.parse(readFileSync(0, "utf8"));
const missingReact = packages.filter(({ path }) => {
  const { scripts, dependencies, devDependencies, peerDependencies } = JSON.parse(
    readFileSync(join(path, "package.json"), "utf8"),
  );
  if (!scripts?.build || !(dependencies?.react || devDependencies?.react || peerDependencies?.react)) {
    return false;
  }

  // Inspect the package's own link so a parent node_modules cannot mask a broken install.
  const jsxRuntime = join(path, "node_modules", "react", "jsx-runtime.js");
  return !statSync(jsxRuntime, { throwIfNoEntry: false })?.isFile();
});

if (missingReact.length > 0) {
  console.error("Studio build cannot find the local React JSX runtime in:");
  for (const { name } of missingReact) {
    console.error(`  ${name}`);
  }
  console.error("Run `pnpm install --frozen-lockfile` from `studio/` and retry the build.");
  process.exitCode = 1;
}
