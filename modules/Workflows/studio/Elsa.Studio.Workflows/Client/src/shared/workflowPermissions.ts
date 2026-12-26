/** What the server asks for each kind of change to workflows. */
export const workflowPermissions = {
  manage: "workflows/design:manage",
  publish: "workflows/publishing:manage",
  run: "workflows/runtime:execute"
} as const;
