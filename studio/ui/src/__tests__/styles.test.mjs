import { globSync, readFileSync } from "node:fs";
import { dirname, resolve } from "node:path";
import { fileURLToPath } from "node:url";
import { expect, it } from "vitest";

const src = resolve(dirname(fileURLToPath(import.meta.url)), "..");

function imported(file) {
  return [file, ...[...readFileSync(file, "utf8").matchAll(/@import "(\.[^"]+)"/g)].flatMap(match => imported(resolve(dirname(file), match[1])))];
}

// Test pages load a component's own stylesheet through its module. A real host loads only styles.css.
it("publishes the stylesheet of every component", () => {
  const published = imported(resolve(src, "styles.css"));
  expect(globSync("**/*.css", { cwd: src }).map(file => resolve(src, file)).filter(file => !published.includes(file))).toEqual([]);
});
