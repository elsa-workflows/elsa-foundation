/** Smoke test for the `elsa/studio-tokens` rule. Run with `node stylelint/studio-tokens.test.mjs`. */
/* global console, URL */
import assert from "node:assert/strict";
import stylelint from "stylelint";

const config = { plugins: ["./stylelint/studio-tokens.mjs"], rules: { "elsa/studio-tokens": true } };

// [css, expected number of findings, label]
const cases = [
  [".a { color: var(--studio-text); }", 0, "a shared token passes"],
  [".a { color: var(--studio-unknown); }", 1, "an unknown token is flagged"],
  [".a { color: var(--studio-unknown, red); }", 0, "an unknown token with a fallback passes"],
  [".a { --studio-own: 1px; width: var(--studio-own); }", 0, "a token the file defines passes"],
  [".a { color: var(--studio-warning); }", 1, "a fill as text color is flagged"],
  [".a { color: var(--studio-warning-fg); }", 0, "its text partner passes"],
  [".a { background: var(--studio-warning); }", 0, "a fill as background passes"],
  [".a { --a-tone: var(--studio-danger); } .b { color: var(--a-tone); }", 1, "a fill behind a variable is flagged"]
];

for (const [code, expected, label] of cases) {
  const { results } = await stylelint.lint({ code, config, cwd: new URL("..", import.meta.url).pathname });
  assert.equal(results[0].warnings.length, expected, label);
}
console.log(`${cases.length} cases passed.`);
