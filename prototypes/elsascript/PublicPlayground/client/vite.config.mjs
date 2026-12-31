import { fileURLToPath } from "node:url"

const studio = fileURLToPath(new URL("../../../../studio/", import.meta.url))
const hosting = studio + "src/essentials/Elsa.Studio.Hosting/Client/"
export default {
  resolve: {
    alias: [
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
