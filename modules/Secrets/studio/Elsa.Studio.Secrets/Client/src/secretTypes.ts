export type SecretStatus = "active" | "retired" | "expired" | "revoked" | "deleted";

export const statusLabel = (status: SecretStatus) => status.charAt(0).toUpperCase() + status.slice(1);
const statusTones = { active: "success", retired: "warning", expired: "warning", revoked: "danger", deleted: "danger" } as const;
export const statusTone = (status: SecretStatus) => statusTones[status];

export interface SecretMetadata {
  id: string;
  name: string;
  displayName: string;
  description?: string | null;
  typeName: string;
  storeName: string;
  scope?: string | null;
  tags: string[];
  status: SecretStatus;
  currentVersion?: number | null;
  createdAt: string;
  updatedAt?: string | null;
  expiresAt?: string | null;
}

export interface ListSecretsResponse {
  items: SecretMetadata[];
  totalCount: number;
}

export interface SecretTypeDescriptor {
  name: string;
  displayName: string;
  description?: string | null;
  editorHint?: string | null;
  supportedStoreNames: string[];
}

export interface SecretStoreDescriptor {
  name: string;
  displayName: string;
  description?: string | null;
  // Named flags arrive as one comma-separated string. Unrecognized bits serialize as a number.
  capabilities: string | number;
  isReadOnly: boolean;
}

export interface SecretScopeDescriptor {
  name: string;
  displayName: string;
  description?: string | null;
  source?: string | null;
}

export interface SecretDescriptorsResponse {
  types: SecretTypeDescriptor[];
  stores: SecretStoreDescriptor[];
  scopes?: SecretScopeDescriptor[];
}

export interface CreateSecretRequest {
  name: string;
  displayName?: string;
  description?: string;
  typeName: string;
  storeName: string;
  scope?: string;
  tags?: string[];
  value?: string;
  configurationKey?: string;
  expiresAt?: string;
  metadata?: Record<string, unknown>;
}

export interface UpdateSecretRequest {
  displayName: string;
  description?: string;
}

export interface RotateSecretRequest {
  value?: string;
  configurationKey?: string;
  expiresAt?: string;
  metadata?: Record<string, unknown>;
}

export interface SecretTestResponse {
  succeeded: boolean;
  code: string;
  message?: string | null;
}

export interface SecretReference {
  name: string;
  typeName?: string | null;
  scope?: string | null;
}

export interface SecretPickerResponse {
  items: SecretMetadata[];
  hasMore: boolean;
  canCreateInline: boolean;
}

export interface SecretPickerRequest {
  search?: string;
  typeNames?: string[];
  storeNames?: string[];
  scope?: string;
  activeOnly?: boolean;
}
