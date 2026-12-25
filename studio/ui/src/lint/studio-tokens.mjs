/**
 * Stylelint rule `elsa/studio-tokens`. It reports
 *   - `var(--studio-x)` without a fallback when neither `tokens.css` nor the same file defines
 *     `--studio-x`: the browser drops such a declaration without a warning;
 *   - a fill token as text color, such as `color: var(--studio-warning)`, directly or through a variable of the
 *     same file: the fill is too light to read, its `-fg` partner is made for text.
 */
/* global URL */
import { readFileSync } from "node:fs";
import stylelint from "stylelint";

const { createPlugin, utils } = stylelint;
const ruleName = "elsa/studio-tokens";
const messages = utils.ruleMessages(ruleName, {
  unknown: token => `"${token}" is not a Studio design token.`,
  fill: token => `"${token}" is a fill. Use "${token}-fg" for text.`
});

const shared = new Set([...readFileSync(new URL("../tokens.css", import.meta.url), "utf8").matchAll(/(--studio-[\w-]+)\s*:/g)].map(match => match[1]));
const fills = ["success", "warning", "danger"].map(tone => `--studio-${tone}`);

const variable = value => /^var\((--[\w-]+)\)$/.exec(value)?.[1];

const rule = primary => (root, result) => {
  if (!utils.validateOptions(result, ruleName, { actual: primary })) return;
  const own = new Map();
  root.walkDecls(/^--/, ({ prop, value }) => { own.set(prop, [...own.get(prop) ?? [], variable(value)]); });
  const fillBehind = (name, seen = []) => fills.includes(name) ? name
    : seen.includes(name) ? undefined
    : own.get(name)?.map(alias => fillBehind(alias, [...seen, name])).find(Boolean);
  root.walkDecls(declaration => {
    const report = (word, message) => utils.report({ ruleName, result, node: declaration, word, message });
    for (const [, token] of declaration.value.matchAll(/var\(\s*(--studio-[\w-]+)\s*\)/g))
      if (!shared.has(token) && !own.has(token)) report(token, messages.unknown(token));
    const name = declaration.prop === "color" ? variable(declaration.value) : undefined;
    const fill = fillBehind(name);
    if (fill) report(name, messages.fill(fill));
  });
};
rule.ruleName = ruleName;
rule.messages = messages;

export default createPlugin(ruleName, rule);
