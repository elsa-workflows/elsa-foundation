import assert from "node:assert/strict";
import { join, resolve } from "node:path";
import { test } from "node:test";
import { ESLint } from "eslint";

const repoRoot = resolve(import.meta.dirname, "../../..");
const eslint = new ESLint({ cwd: repoRoot, overrideConfigFile: join(repoRoot, "studio/eslint.config.js") });
const sdk = "studio/src/essentials/Elsa.Studio.Hosting/Client/src/sdk/";

async function refusals(code, path = "extensions/Sample/studio/Elsa.Studio.Sample/Client/src/sample.ts") {
  const [result] = await eslint.lintText(code, { filePath: join(repoRoot, path) });
  assert.ok(!result.messages.some(message => message.fatal), JSON.stringify(result.messages));
  return result.messages.filter(message => message.ruleId === "no-restricted-syntax").length;
}

for (const code of [
  'export const x = crypto.subtle.digest("SHA-256", bytes);',
  'export const x = globalThis.crypto["subtle"].digest("SHA-256", bytes);',
  "export const { subtle } = crypto;",
  'export const { "subtle": digests } = crypto;',
  'import { sha256Hex } from "./sha256"; sha256Hex("");',
  'import { createHash } from "node:crypto"; createHash("sha256");',
  'export { sha256 } from "@noble/hashes/sha2";',
  'import sha from "js-sha256"; sha("");',
  'export const x = import("crypto-js/sha256");'
]) test(`refuses ${code}`, async () => assert.ok(await refusals(code) > 0));

for (const code of [
  'import { hashJson } from "@elsa-workflows/studio-sdk"; export const x = hashJson({});',
  "export const x = crypto.randomUUID();",
  "export const x = crypto.getRandomValues(new Uint8Array(16));",
  'export const tone = "subtle";',
  "export const subtle = 0.5;"
]) test(`accepts ${code}`, async () => assert.equal(await refusals(code), 0));

test("covers JavaScript files", async () =>
  assert.ok(await refusals('import { createHash } from "node:crypto"; createHash("");', "studio/ui/src/sample.mjs") > 0));

test("covers the SDK, except the module that defines the JSON hash", async () => {
  const code = 'import { sha256Hex } from "./sha256"; sha256Hex("");';
  assert.ok(await refusals(code, `${sdk}index.ts`) > 0);
  assert.equal(await refusals(code, `${sdk}jsonHashInput.ts`), 0);
});

test("leaves tests alone", async () =>
  assert.equal(await refusals('import { createHash } from "node:crypto"; createHash("");', `${sdk}__tests__/sample.test.ts`), 0));
