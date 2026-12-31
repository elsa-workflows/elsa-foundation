import { defineModuleConfig } from "../../../../studio/vite.module.base";

import { resolve } from "node:path";

const config = defineModuleConfig({
  root: __dirname,
  outDir: "../wwwroot/_content/ElsaScript.Studio/studio/modules/elsascript"
});

// Use the versions installed by the locked Studio CodeEditor workspace.
export default {
  ...config,
  resolve: { ...config.resolve, alias: [{
    find: "@xyflow/react",
    replacement: resolve(__dirname, "../../../../modules/Workflows/studio/Elsa.Studio.Workflows/Client/node_modules/@xyflow/react")
  }, {
    find: /^@codemirror\/(autocomplete|commands|language|lint|state|view)$/,
    replacement: resolve(__dirname, "../../../../studio/src/essentials/Elsa.Studio.CodeEditor/Client/node_modules/@codemirror/$1")
  }] }
};
