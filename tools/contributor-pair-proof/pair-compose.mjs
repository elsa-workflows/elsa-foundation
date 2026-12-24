import assert from "node:assert/strict";
import { createHash } from "node:crypto";
import { readFile } from "node:fs/promises";

// docker/compose/docker-compose.images.yml at 48bfcea5f5bc8c05189e9b5f334064e8408ffcba.
// This historical Workbench requires the aggregate Runtime EF settings from that revision.
const fixture = new URL("./fixtures/48bfcea5.compose.yml.fixture", import.meta.url);
const sha256 = "7ec385b7faa20fe55d25b0c034ada70ff890d774d4f8a71116297536a20f6b60";

function replaceExactlyOnce(source, before, after, label) {
  const count = source.split(before).length - 1;
  assert.equal(count, 1, `pinned Compose ${label} changed; review it before using this proof`);
  return source.replace(before, after);
}

export async function createPairCompose(projectName, images) {
  const bytes = await readFile(fixture);
  return isolatePairCompose(bytes, projectName, images);
}

export function isolatePairCompose(bytes, projectName, images) {
  assert.equal(createHash("sha256").update(bytes).digest("hex"), sha256,
    "published-pair Compose fixture changed; verify it against the pinned revision before running");
  let isolated = bytes.toString("utf8");
  isolated = replaceExactlyOnce(isolated, "name: elsa-stack", `name: ${projectName}`, "project name");
  isolated = replaceExactlyOnce(isolated, "image: elsaworkflows/elsa-workbench:latest", `image: ${images.workbench.ref}`, "Workbench image");
  isolated = replaceExactlyOnce(isolated, "image: elsaworkflows/elsa-studio:latest", `image: ${images.studio.ref}`, "Studio image");
  isolated = replaceExactlyOnce(isolated, '- "13000:8080"', '- "127.0.0.1:13000:8080"', "Workbench loopback port");
  isolated = replaceExactlyOnce(isolated, '- "14000:8080"', '- "127.0.0.1:14000:8080"', "Studio loopback port");
  return isolated;
}
