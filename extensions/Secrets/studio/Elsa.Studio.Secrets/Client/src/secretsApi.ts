import type { StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import type {
  CreateSecretRequest,
  ListSecretsResponse,
  RotateSecretRequest,
  SecretDescriptorsResponse,
  SecretMetadata,
  SecretPickerRequest,
  SecretPickerResponse,
  SecretTestResponse,
  UpdateSecretRequest
} from "./secretTypes";
import type { SecretBrowse } from "./secretNavigation";

// Paths match the module-owned routes in Elsa.Secrets.Api.
const basePath = "/secrets";

export const secretPageSize = 100;

/** The start of the query key of every list of secrets, whatever its search and filters. */
export const secretListKey = (context: StudioEndpointContext) => ["secrets", context.baseUrl];

export async function listSecrets(context: StudioEndpointContext, browse: SecretBrowse, page: number) {
  const parameters = new URLSearchParams({ page: String(page), pageSize: String(secretPageSize) });
  const filters = { search: browse.search.trim(), typeName: browse.type, storeName: browse.store, scope: browse.scope, status: browse.status };
  for (const [name, value] of Object.entries(filters)) if (value) parameters.set(name, value);
  return context.http.getJson<ListSecretsResponse>(`${basePath}?${parameters.toString()}`);
}

export async function getSecret(context: StudioEndpointContext, name: string) {
  return context.http.getJson<SecretMetadata>(`${basePath}/${encodeURIComponent(name)}`);
}

export async function createSecret(context: StudioEndpointContext, request: CreateSecretRequest) {
  return context.http.postJson<SecretMetadata>(basePath, request);
}

export async function updateSecret(context: StudioEndpointContext, name: string, request: UpdateSecretRequest) {
  return context.http.putJson<SecretMetadata>(`${basePath}/${encodeURIComponent(name)}`, request);
}

export async function rotateSecret(context: StudioEndpointContext, name: string, request: RotateSecretRequest) {
  return context.http.postJson<SecretMetadata>(`${basePath}/${encodeURIComponent(name)}/rotate`, request);
}

export async function testSecret(context: StudioEndpointContext, name: string) {
  return context.http.postJson<SecretTestResponse>(`${basePath}/${encodeURIComponent(name)}/test`, {});
}

export async function revokeSecret(context: StudioEndpointContext, name: string) {
  return context.http.postJson<SecretMetadata>(`${basePath}/${encodeURIComponent(name)}/revoke`, {});
}

export async function deleteSecret(context: StudioEndpointContext, name: string) {
  await context.http.deleteJson<unknown>(`${basePath}/${encodeURIComponent(name)}`);
}

export async function getSecretDescriptors(context: StudioEndpointContext) {
  return context.http.getJson<SecretDescriptorsResponse>(`${basePath}/descriptors`);
}

export async function pickSecrets(context: StudioEndpointContext, request: SecretPickerRequest | string = {}, typeNames: string[] = []) {
  const normalized = typeof request === "string" ? { search: request } : request;
  return context.http.postJson<SecretPickerResponse>(`${basePath}/picker`, {
    search: normalized.search ?? "",
    typeNames: normalized.typeNames ?? typeNames,
    storeNames: normalized.storeNames ?? [],
    ...(normalized.scope ? { scope: normalized.scope } : {}),
    activeOnly: normalized.activeOnly ?? true
  });
}
