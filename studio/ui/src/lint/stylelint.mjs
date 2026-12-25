/** The Stylelint rules for the styles of a Studio module. */
import rawColors from "./no-raw-color-literal.mjs";
import classes from "./studio-classes.mjs";
import tokens from "./studio-tokens.mjs";

export default {
  plugins: [rawColors, classes, tokens],
  rules: { "elsa/no-raw-color-literal": true, "elsa/studio-classes": true, "elsa/studio-tokens": true }
};
