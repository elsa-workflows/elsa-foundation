/** What the server asks for each kind of request about workflows. */
export const workflowPermissions = {
  read: "workflows/design:read",
  manage: "workflows/design:manage",
  readPublishing: "workflows/publishing:read",
  publish: "workflows/publishing:manage",
  readRuntime: "workflows/runtime:read",
  run: "workflows/runtime:execute"
} as const;
