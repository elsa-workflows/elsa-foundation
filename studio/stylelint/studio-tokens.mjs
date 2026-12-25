/**
 * Local stylelint rule: `elsa/studio-tokens`. It reports
 *   - `var(--studio-x)` without a fallback when neither `@elsa-workflows/studio-ui` nor the same file defines
 *     `--studio-x`: the browser drops such a declaration without a warning;
 *   - a fill token as text color, such as `color: var(--studio-warning)`, directly or through a variable of the
 *     same file: the fill is too light to read, its `-fg` partner is made for text.
 * See `docs/design-tokens.md`.
 */
/* global URL */
import { globSync, readFileSync } from "node:fs";
import stylelint from "stylelint";

const { createPlugin, utils } = stylelint;
const ruleName = "elsa/studio-tokens";
const messages = utils.ruleMessages(ruleName, {
  unknown: token => `"${token}" is not a Studio design token. See docs/design-tokens.md.`,
  fill: token => `"${token}" is a fill. Use "${token}-fg" for text.`
});

const ui = new URL("../ui/src/", import.meta.url);
const shared = new Set(globSync("**/*.css", { cwd: ui })
  .flatMap(file => [...readFileSync(new URL(file, ui), "utf8").matchAll(/(--studio-[\w-]+)\s*:/g)].map(match => match[1])));

const variable = value => /^var\((--[\w-]+)\)$/.exec(value)?.[1];

const rule = primary => (root, result) => {
  if (!utils.validateOptions(result, ruleName, { actual: primary })) return;
  const own = new Set();
  const fills = new Map(["success", "warning", "danger"].map(tone => [`--studio-${tone}`, `--studio-${tone}`]));
  root.walkDecls(/^--/, ({ prop, value }) => {
    own.add(prop);
    const fill = fills.get(variable(value));
    if (fill) fills.set(prop, fill);
  });
  root.walkDecls(declaration => {
    const report = (word, message) => utils.report({ ruleName, result, node: declaration, word, message });
    for (const [, token] of declaration.value.matchAll(/var\(\s*(--studio-[\w-]+)\s*\)/g))
      if (!shared.has(token) && !own.has(token)) report(token, messages.unknown(token));
    const name = declaration.prop === "color" ? variable(declaration.value) : undefined;
    if (fills.has(name)) report(name, messages.fill(fills.get(name)));
  });
};
rule.ruleName = ruleName;
rule.messages = messages;

export default createPlugin(ruleName, rule);
