/** What the server asks for each kind of change to secrets. */
export const secretPermissions = {
  write: "secrets:write",
  rotate: "secrets:update-value",
  test: "secrets:test",
  /** Also for revoking. */
  delete: "secrets:delete"
} as const;
