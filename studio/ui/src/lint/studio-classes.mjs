/**
 * Stylelint rule `elsa/studio-classes`: a module may not style or build on a `.studio-*` class. Those classes are
 * internal to `@elsa-workflows/studio-ui` and change without notice; its components and `--studio-*` variables don't.
 */
import stylelint from "stylelint";

const { createPlugin, utils } = stylelint;
const ruleName = "elsa/studio-classes";
const messages = utils.ruleMessages(ruleName, {
  internal: name => `"${name}" is internal to @elsa-workflows/studio-ui. Use a component option, or a class of your own.`
});

const rule = primary => (root, result) => {
  if (!utils.validateOptions(result, ruleName, { actual: primary })) return;
  root.walkRules(node => {
    const name = /\.studio-[\w-]+/.exec(node.selector)?.[0];
    if (name) utils.report({ ruleName, result, node, word: name, message: messages.internal(name) });
  });
};
rule.ruleName = ruleName;
rule.messages = messages;

export default createPlugin(ruleName, rule);
