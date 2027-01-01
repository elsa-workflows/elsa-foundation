import { fileURLToPath } from "node:url"

const studio = fileURLToPath(new URL("../../../../studio/", import.meta.url))
const workflows = studio + "../modules/Workflows/studio/Elsa.Studio.Workflows/Client/src/"
const hosting = studio + "src/essentials/Elsa.Studio.Hosting/Client/"
export default {
  esbuild: { jsx: "automatic" },
  resolve: {
    alias: [
      { find: "@xyflow/react", replacement: workflows + "../node_modules/@xyflow/react" },
      { find: "@workflows", replacement: workflows },
      // The playground only offers the built-in Studio glyphs. Skip arbitrary extension icons.
      {
        find: "lucide-react/dynamicIconImports",
        replacement: fileURLToPath(new URL("./visual/icons.js", import.meta.url)),
      },
      {
        find: /^@codemirror\/(.*)$/,
        replacement: studio + "src/essentials/Elsa.Studio.CodeEditor/Client/node_modules/@codemirror/$1",
      },
      {
        find: /^((?:react|react-dom|lucide-react)(?:\/.*)?)$/,
        replacement: studio + "node_modules/$1",
      },
      { find: "@hosting", replacement: hosting + "src" },
      { find: "@fonts", replacement: hosting + "node_modules/@fontsource-variable" },
    ],
  },
  build: { target: "es2022" },
}
