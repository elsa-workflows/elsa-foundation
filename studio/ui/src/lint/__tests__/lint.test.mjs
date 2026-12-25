// @vitest-environment node
import { Linter } from "eslint";
import stylelint from "stylelint";
import { expect, it } from "vitest";
import eslintPreset from "../eslint.mjs";
import stylelintPreset from "../stylelint.mjs";

// Each case: CSS, the number of findings, why.
const colors = [
  [".a { color: var(--studio-text); }", 0, "token reference passes"],
  [".a { color: var(--studio-text, #123456); }", 0, "literal as var() fallback passes"],
  [
    ".a { background: color-mix(in srgb, var(--studio-accent) 10%, transparent); }",
    0,
    "color-mix over tokens passes",
  ],
  [
    ".a { background: linear-gradient(180deg, var(--a), var(--b)); }",
    0,
    "gradient of tokens passes",
  ],
  [
    ".a { background: linear-gradient(180deg, #fff, #000); }",
    1,
    "gradient with raw hex stops is flagged",
  ],
  [".a { color: transparent; border-color: currentColor; }", 0, "keywords pass"],
  [".a { color: #ff0000; }", 1, "bare hex is flagged"],
  [".a { background: rgba(0, 0, 0, 0.5); }", 1, "bare rgba() is flagged"],
  [".a { color: oklch(0.5 0.1 20); }", 1, "bare oklch() is flagged"],
  [
    ".a { box-shadow: 0 0 0 3px color-mix(in srgb, var(--x) 18%, transparent), 0 14px 30px rgba(0,0,0,.2); }",
    1,
    "trailing raw rgba() in a multi-part box-shadow is flagged",
  ],
  [
    ":root { --otel-surface: oklch(1 0 0); }",
    0,
    "custom-property alias definitions are not paint props (private-alias-block pattern)",
  ],
  [".a { width: 100px; margin: 10px; }", 0, "non-colour properties pass"],
];

const tokens = [
  [".a { color: var(--studio-text); }", 0, "a shared token passes"],
  [".a { color: var(--studio-unknown); }", 1, "an unknown token is flagged"],
  [".a { color: var(--studio-unknown, red); }", 0, "an unknown token with a fallback passes"],
  [".a { --studio-own: 1px; width: var(--studio-own); }", 0, "a token the file defines passes"],
  [".a { color: var(--studio-warning); }", 1, "a fill as text color is flagged"],
  [".a { color: var(--studio-warning-fg); }", 0, "its text partner passes"],
  [".a { background: var(--studio-warning); }", 0, "a fill as background passes"],
  [".a { --a-tone: var(--studio-danger); } .b { color: var(--a-tone); }", 1, "a fill behind a variable is flagged"],
  [".a { --a-tone: var(--a-base); --a-base: var(--studio-danger); color: var(--a-tone); }", 1, "a fill behind a later variable is flagged"],
  [".a { --a: var(--b); --b: var(--a); color: var(--a); }", 0, "variables that point at each other pass"],
  [".a { color: var(--studio-toast-tone); }", 1, "a variable inside one shared component is flagged"]
];

const classes = [
  [".my-page .studio-button { margin: 0; }", 1, "restyling a component is flagged"],
  [".my-page { margin: 0; }", 0, "an own class passes"]
];

it.each([
  ...colors.map(entry => ["elsa/no-raw-color-literal", ...entry]),
  ...tokens.map(entry => ["elsa/studio-tokens", ...entry]),
  ...classes.map(entry => ["elsa/studio-classes", ...entry])
])("%s: %s", async (rule, code, findings) => {
  const { results } = await stylelint.lint({ code, config: { ...stylelintPreset, rules: { [rule]: true } } });
  expect(results[0].warnings).toHaveLength(findings);
});

it("asks for the shared component instead of a raw button or table", () => {
  const lint = code => new Linter().verify(code, [{ languageOptions: { parserOptions: { ecmaFeatures: { jsx: true } } } }, eslintPreset], "Page.jsx");
  expect(lint("const page = <button>Save</button>;").map(finding => finding.message)).toEqual([
    "Use StudioButton from @elsa-workflows/studio-ui instead of <button>."]);
  expect(lint("const page = <StudioButton>Save</StudioButton>;")).toEqual([]);
});
