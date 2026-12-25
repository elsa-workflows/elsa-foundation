/** The ESLint rules for the screens of a Studio module. The project itself sets up the TypeScript parser. */
const components = { button: "StudioButton", dialog: "StudioDialog", table: "StudioCollectionPage or StudioDataGrid" };

const useStudioComponents = {
  meta: {
    type: "suggestion", schema: [],
    messages: { raw: "Use {{component}} from @elsa-workflows/studio-ui instead of <{{element}}>." }
  },
  create: context => ({
    JSXOpeningElement({ name }) {
      if (name.type === "JSXIdentifier" && Object.hasOwn(components, name.name))
        context.report({ node: name, messageId: "raw", data: { element: name.name, component: components[name.name] } });
    }
  })
};

export default {
  files: ["**/*.{jsx,tsx}"],
  ignores: ["**/__tests__/**", "**/*.{test,spec}.{jsx,tsx}"],
  plugins: { elsa: { rules: { "use-studio-components": useStudioComponents } } },
  rules: { "elsa/use-studio-components": "error" }
};
