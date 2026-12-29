import React from "react";
import { StudioField } from "@elsa-workflows/studio-ui";
import type { StudioBackendProfile } from "@elsa-workflows/studio-sdk";

export type BackendValues = Pick<StudioBackendProfile, "name" | "baseUrl" | "environment"> & { authenticationProfile: string };

const hasName = (values: BackendValues) => values.name.trim() !== "";
function addressProblem({ baseUrl }: BackendValues) {
  if (!/^https?:\/\/[^/]/i.test(baseUrl) || !URL.canParse(baseUrl)) return "Enter an address that starts with http:// or https://.";
  const url = new URL(baseUrl);
  if (url.username || url.password) return "Leave the user name and password out of the address. Studio asks you to sign in when you connect.";
  return url.search || url.hash ? "Leave out the part of the address after ? or #." : undefined;
}
export const isValidBackend = (values: BackendValues) => hasName(values) && !addressProblem(values);

/** The values a user keeps about a backend, the same for a new and for a saved one. */
export function BackendFields({ values, onChange, authenticationProfiles, showInvalid, addressLocked = false, nameRef }: {
  values: BackendValues;
  onChange(values: BackendValues): void;
  authenticationProfiles: string[];
  /** Set once a save was refused because of these values. */
  showInvalid: boolean;
  addressLocked?: boolean;
  nameRef?: React.Ref<HTMLInputElement>;
}) {
  return <>
    <StudioField label="Name (required)" errorRole="alert" error={showInvalid && !hasName(values) ? "Enter a name." : undefined}>
      <input ref={nameRef} required maxLength={80} value={values.name} onChange={event => onChange({ ...values, name: event.target.value })} />
    </StudioField>
    <StudioField label="Address (required)" errorRole="alert" error={showInvalid ? addressProblem(values) : undefined}
      description={addressLocked ? "Connect to another backend to change this address." : "The full address of the Elsa server, with its path if it has one."}>
      <input required type="url" maxLength={2048} readOnly={addressLocked} value={values.baseUrl} onChange={event => onChange({ ...values, baseUrl: event.target.value })} />
    </StudioField>
    <StudioField label="Environment" description="Studio asks before it connects to a production backend.">
      <select value={values.environment} onChange={event => onChange({ ...values, environment: event.target.value as BackendValues["environment"] })}>
        <option>Development</option><option>Test</option><option>Production</option>
      </select>
    </StudioField>
    {authenticationProfiles.length ? <StudioField label="Authentication">
      <select value={values.authenticationProfile} onChange={event => onChange({ ...values, authenticationProfile: event.target.value })}>
        <option value="">Ask the backend</option>
        {authenticationProfiles.map(id => <option key={id}>{id}</option>)}
      </select>
    </StudioField> : null}
  </>;
}
