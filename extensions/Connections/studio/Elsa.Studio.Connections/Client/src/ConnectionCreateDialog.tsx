import React, { useEffect, useId, useLayoutEffect, useMemo, useRef, useState } from "react";
import { describeApiError, notifyStudioNavigationGuardReleased, studioNavigationRequestedEvent, tryExtractValidationErrors, useStudioWorkspaceRetainedEffect, type StudioEndpointContext } from "@elsa-workflows/studio-sdk";
import { AdvancedSection, StudioDialog, StudioDialogFooter, StudioField } from "@elsa-workflows/studio-ui";
import { createConnection, updateConnection } from "./connectionsApi";
import type {
  AuthSchemeDescriptor,
  AuthSchemeField,
  ConnectionCredentialInput,
  ConnectionDescriptorsResponse,
  ConnectionMetadata,
  ConnectionSettingField,
  ConnectionTypeDescriptor,
  CreateConnectionRequest,
  UpdateConnectionRequest
} from "./connectionTypes";
import { ConnectionCredentialField, isEligibleSecret } from "./ConnectionCredentialField";

export function ConnectionCreateDialog({
  context,
  descriptors,
  initialConnection,
  onCancel,
  onCreated
}: {
  context: StudioEndpointContext;
  descriptors: ConnectionDescriptorsResponse;
  initialConnection?: ConnectionMetadata;
  onCancel(): void;
  onCreated(connection: ConnectionMetadata, canNotify: boolean): void;
}) {
  const isEdit = !!initialConnection;
  const [name, setName] = useState(() => initialConnection?.name ?? "");
  const [displayName, setDisplayName] = useState(() => initialConnection?.displayName ?? "");
  const [tags, setTags] = useState(() => initialConnection?.tags.join(", ") ?? "");
  const [typeName, setTypeName] = useState(() => initialConnection?.typeName ?? initialTypeName(descriptors));
  const [authScheme, setAuthScheme] = useState(() => {
    if (initialConnection) return initialConnection.authScheme;
    const baseType = initialTypeName(descriptors);
    return initialSchemeName(descriptors, baseType);
  });
  const [settings, setSettings] = useState<Record<string, string>>(() => initialConnection ? { ...initialConnection.settings } : {});
  const [credentialInputs, setCredentialInputs] = useState<Record<string, ConnectionCredentialInput>>(() => initialConnection ? buildInitialCredentials(initialConnection) : {});
  const [boundContext, setBoundContext] = useState(context);
  const [submitting, setSubmitting] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [fieldErrors, setFieldErrors] = useState<Record<string, string>>({});
  const [revealedSettings, setRevealedSettings] = useState<string[]>([]);
  const [touched, setTouched] = useState<Record<string, boolean>>({});
  const formRef = useRef<HTMLFormElement>(null);
  const errorRef = useRef<HTMLParagraphElement>(null);
  const operationScope = useMemo(() => ({ context, active: false, generation: 0 }), [context]);
  const currentScopeRef = useRef(operationScope);
  const submittingRef = useRef(false);
  const formId = useId();
  const firstField = useRef<HTMLElement | null>(null);
  const nameId = useId();
  const typeId = useId();
  const schemeId = useId();
  const serviceSettingsTitleId = useId();
  const authenticationTitleId = useId();
  const addressGuidanceId = useId();
  const placementErrorId = useId();
  currentScopeRef.current = operationScope;

  useStudioWorkspaceRetainedEffect(() => {
    operationScope.active = true;
    return () => {
      operationScope.active = false;
      operationScope.generation++;
    };
  }, [operationScope]);

  const content = JSON.stringify([name, displayName, tags, typeName, authScheme, settings, credentialInputs]);
  const [initialContent] = useState(content);
  const unsaved = submitting || content !== initialContent;
  useLayoutEffect(() => {
    if (!unsaved) return;
    const guard = (event: Event) => event.preventDefault();
    window.addEventListener(studioNavigationRequestedEvent, guard);
    window.addEventListener("beforeunload", guard);
    return () => {
      window.removeEventListener(studioNavigationRequestedEvent, guard);
      window.removeEventListener("beforeunload", guard);
    };
  }, [unsaved]);
  // A hidden dialog still holds its edits, so only its removal releases the guard.
  useStudioWorkspaceRetainedEffect(() => notifyStudioNavigationGuardReleased, []);

  const contextIsCurrent = boundContext === context;
  const visibleTypeName = contextIsCurrent ? typeName : initialTypeName(descriptors);
  const visibleAuthScheme = contextIsCurrent ? authScheme : initialSchemeName(descriptors, visibleTypeName);
  const selectedType: ConnectionTypeDescriptor | undefined = descriptors.types.find(type => type.name === visibleTypeName);
  const supportedSchemes = selectedType?.supportedSchemes ?? [];
  const availableSchemes = descriptors.schemes.filter(scheme => supportedSchemes.includes(scheme.name));
  const selectedScheme: AuthSchemeDescriptor | undefined = availableSchemes.find(scheme => scheme.name === visibleAuthScheme);
  const visibleSettings = contextIsCurrent ? settings : {};
  const visibleCredentials = contextIsCurrent ? credentialInputs : {};
  const typeSettings = selectedType?.settings ?? [];
  const sensitiveFields = selectedScheme?.fields.filter(field => field.sensitive) ?? [];
  const nonSensitiveSchemeFields = selectedScheme?.fields.filter(field => !field.sensitive) ?? [];
  const httpAddressFields = getHttpAddressFields(selectedType);
  const apiKeyFields = getBuiltInApiKeyFields(selectedType, selectedScheme);
  const effectivePlacement = apiKeyFields ? resolveApiKeyPlacement(visibleSettings[apiKeyFields.placement.name]) : null;
  const invalidPlacement = !!apiKeyFields && effectivePlacement === null;
  const advancedTypeFields = httpAddressFields
    ? typeSettings.filter(field =>
      (!field.required && field.name === httpAddressFields.allowedHosts.name)
      || (!field.required && isKnownHttpSetting(field, "allowInsecureHttp", "checkbox")))
    : [];
  const directTypeFields = typeSettings.filter(field => !advancedTypeFields.includes(field));
  const directSchemeFields = nonSensitiveSchemeFields.filter(field => {
    if (!apiKeyFields) return true;
    if (field.required) return true;
    return field.name !== apiKeyFields.headerName.name
      && field.name !== apiKeyFields.placement.name
      && field.name !== apiKeyFields.queryName.name;
  });
  const visibleAdvancedApiKeyNames = apiKeyFields
    ? [
      apiKeyFields.headerName.required ? null : (effectivePlacement === "header" || revealedSettings.includes(apiKeyFields.headerName.name)) ? apiKeyFields.headerName : null,
      apiKeyFields.queryName.required ? null : (effectivePlacement === "query" || revealedSettings.includes(apiKeyFields.queryName.name)) ? apiKeyFields.queryName : null
    ].filter((field): field is AuthSchemeDescriptor["fields"][number] => field !== null)
    : [];
  const advancedSettingNames = new Set([
    ...advancedTypeFields.map(field => field.name),
    ...(apiKeyFields && !apiKeyFields.placement.required ? [apiKeyFields.placement.name] : []),
    ...(apiKeyFields && !apiKeyFields.headerName.required ? [apiKeyFields.headerName.name] : []),
    ...(apiKeyFields && !apiKeyFields.queryName.required ? [apiKeyFields.queryName.name] : [])
  ]);
  const advancedSetCount = [...advancedSettingNames].filter(fieldName => !!visibleSettings[fieldName]?.trim()).length;
  const hasHttpAddress = !httpAddressFields
    || isSettingPresent(httpAddressFields.baseUrl, visibleSettings[httpAddressFields.baseUrl.name])
    || isSettingPresent(httpAddressFields.allowedHosts, visibleSettings[httpAddressFields.allowedHosts.name]);
  const showAddressGuidance = !!httpAddressFields
    && !httpAddressFields.baseUrl.required
    && !httpAddressFields.allowedHosts.required
    && !hasHttpAddress;
  const validRequiredSettings = typeSettings.filter(field => field.required).every(field => isSettingPresent(field, visibleSettings[field.name]));
  const validRequiredSchemeSettings = nonSensitiveSchemeFields.filter(field => field.required).every(field => isSettingPresent(field, visibleSettings[field.name]));
  const validCredentials = sensitiveFields.every(field => {
    const input = visibleCredentials[field.name] ?? defaultCredentialInput();
    if (input.source === "unchanged") return isEdit && !!initialConnection?.secretFieldNames.includes(field.name);
    if (input.source === "value") return !field.required || input.value.trim().length > 0;
    if (!input.existingSecretName) return !field.required;
    return input.selectedSecret?.name === input.existingSecretName
      && isEligibleSecret(input.selectedSecret);
  });
  const nameError = validateName(contextIsCurrent ? name : "");
  const visibleNameError = fieldErrors.name || (touched.name || name.trim() ? nameError : null);
  const advancedHasError = invalidPlacement || [...advancedSettingNames].some(key => !!fieldErrors[`settings.${key}`]);
  const canSubmit = contextIsCurrent
    && !!selectedType
    && !!selectedScheme
    && !nameError
    && Object.keys(fieldErrors).length === 0
    && validRequiredSettings
    && validRequiredSchemeSettings
    && hasHttpAddress
    && !invalidPlacement
    && validCredentials;

  useEffect(() => {
    if (!error || submitting) return;
    const invalid = formRef.current?.querySelector<HTMLElement>("[aria-invalid='true']");
    (invalid ?? errorRef.current)?.focus();
  }, [error, submitting]);

  useEffect(() => {
    if (boundContext === context) return;
    setBoundContext(context);
    setName(initialConnection?.name ?? "");
    setDisplayName(initialConnection?.displayName ?? "");
    setTags(initialConnection?.tags.join(", ") ?? "");
    const nextTypeName = initialConnection?.typeName ?? initialTypeName(descriptors);
    setTypeName(nextTypeName);
    setAuthScheme(initialConnection?.authScheme ?? initialSchemeName(descriptors, nextTypeName));
    setSettings(initialConnection ? { ...initialConnection.settings } : {});
    setCredentialInputs(initialConnection ? buildInitialCredentials(initialConnection) : {});
    setTouched({});
    setRevealedSettings([]);
    clearErrors();
    submittingRef.current = false;
    setSubmitting(false);
  }, [boundContext, context, descriptors, isEdit, initialConnection]);

  function clearErrors(field?: string) {
    setError(null);
    setFieldErrors(current => field
      ? Object.fromEntries(Object.entries(current).filter(([key]) => key !== field))
      : {});
  }

  function fieldError(key: string, requiredMessage?: string) {
    return fieldErrors[key] || (touched[key] ? requiredMessage : undefined);
  }

  function touch(key: string) {
    setTouched(current => ({ ...current, [key]: true }));
  }

  function resetCredentials() {
    setCredentialInputs({});
    setTouched({});
    setRevealedSettings([]);
    clearErrors();
  }

  function changeType(nextTypeName: string) {
    const nextType = descriptors.types.find(type => type.name === nextTypeName);
    setTypeName(nextTypeName);
    setAuthScheme(initialSchemeName(descriptors, nextTypeName, authScheme));
    setSettings({});
    resetCredentials();
    if (!nextType) setTypeName("");
  }

  function changeScheme(nextSchemeName: string) {
    setAuthScheme(nextSchemeName);
    setSettings({});
    resetCredentials();
  }

  function setCredentialInput(fieldName: string, input: ConnectionCredentialInput) {
    setCredentialInputs(current => ({ ...current, [fieldName]: input }));
    clearErrors(`secretFields.${fieldName}`);
  }

  async function submit(event: React.FormEvent) {
    event.preventDefault();
    if (!operationScope.active || submittingRef.current || !contextIsCurrent || !canSubmit) return;

    submittingRef.current = true;
    setSubmitting(true);
    clearErrors();
    const operationContext = context;
    const operationGeneration = operationScope.generation;
    const isCurrent = () => operationScope.active
      && currentScopeRef.current === operationScope
      && operationScope.generation === operationGeneration;
    let closed = false;
    try {
      if (!isCurrent()) return;

      const secretFields: CreateConnectionRequest["secretFields"] = {};
      for (const field of sensitiveFields) {
        const input = visibleCredentials[field.name] ?? defaultCredentialInput();
        if (input.source === "secret" && input.existingSecretName) {
          secretFields![field.name] = { sourceKind: "secret", existingSecretName: input.existingSecretName };
        } else if (input.source === "value" && input.value.trim()) {
          secretFields![field.name] = { value: input.value };
        }
      }
      const filteredSettings = Object.fromEntries(Object.entries(visibleSettings).filter(([, value]) => value.trim().length > 0));

      if (isEdit) {
        const updateRequest: UpdateConnectionRequest = {
          displayName: displayName.trim(),
          tags: tags.split(",").map(tag => tag.trim()).filter(Boolean),
          settings: filteredSettings,
          secretFields: secretFields!
        };
        const updated = await updateConnection(operationContext, name.trim(), updateRequest);
        if (currentScopeRef.current !== operationScope) return;

        closed = true;
        submittingRef.current = false;
        setSubmitting(false);
        onCreated(updated, isCurrent());
        if (isCurrent()) onCancel();
      } else {
        const request: CreateConnectionRequest = {
          name: name.trim(),
          typeName: visibleTypeName,
          authScheme: visibleAuthScheme,
          settings: filteredSettings,
          secretFields: secretFields!
        };
        const created = await createConnection(operationContext, request);
        if (currentScopeRef.current !== operationScope) return;

        closed = true;
        submittingRef.current = false;
        setSubmitting(false);
        onCreated(created, isCurrent());
        if (isCurrent()) onCancel();
      }
    } catch (cause) {
      const message = await describeApiError(cause);
      const validation = await tryExtractValidationErrors(cause);
      if (currentScopeRef.current === operationScope) {
        const knownKeys = ["name", ...typeSettings.map(field => `settings.${field.name}`),
          ...nonSensitiveSchemeFields.map(field => `settings.${field.name}`),
          ...sensitiveFields.map(field => `secretFields.${field.name}`)];
        const mapped: Record<string, string> = {};
        for (const [key, messages] of Object.entries(validation ?? {})) {
          const known = knownKeys.find(candidate => candidate.toLowerCase() === key.toLowerCase());
          if (known && messages.length) mapped[known] = messages.join(" ");
        }
        setRevealedSettings(current => [...new Set([...current,
          ...Object.keys(mapped).filter(key => key.startsWith("settings.")).map(key => key.slice("settings.".length))])]);
        setFieldErrors(mapped);
        setError(message || (isEdit ? "The connection could not be updated." : "The connection could not be created."));
      }
    } finally {
      if (!closed && currentScopeRef.current === operationScope) {
        submittingRef.current = false;
        setSubmitting(false);
      }
    }
  }

  function renderTypeSetting(field: ConnectionSettingField) {
    const id = `${nameId}-type-${safeId(field.name)}`;
    const isCheckbox = field.editorHint === "checkbox";
    const checked = visibleSettings[field.name] === "true";
    const isBaseUrl = httpAddressFields?.baseUrl.name === field.name;
    const isInsecureHttp = !!httpAddressFields
      && selectedType?.name === "http"
      && !field.required
      && isKnownHttpSetting(field, "allowInsecureHttp", "checkbox");
    const isAllowedHosts = httpAddressFields?.allowedHosts.name === field.name;
    const key = `settings.${field.name}`;
    const message = fieldError(key, field.required && !isSettingPresent(field, visibleSettings[field.name]) ? `${field.displayName} is required.` : undefined);

    return (
      <ConnectionSettingField key={field.name} id={id} checkbox={isCheckbox} label={<>{field.displayName}{field.required ? " (required)" : ""}</>}>
        <input
          id={id}
          type={isCheckbox ? "checkbox" : "text"}
          required={field.required && !isCheckbox}
          checked={isCheckbox ? checked : undefined}
          value={isCheckbox ? undefined : visibleSettings[field.name] ?? ""}
          placeholder={isAllowedHosts ? "api.example, *.googleapis.com" : undefined}
          aria-invalid={!!message || undefined}
          aria-describedby={[isBaseUrl && showAddressGuidance ? addressGuidanceId : "", message ? `${id}-error` : ""].filter(Boolean).join(" ") || undefined}
          onBlur={() => touch(key)}
          disabled={!contextIsCurrent || submitting}
          onChange={event => {
            setSettings(current => {
              if (isInsecureHttp && !event.target.checked) {
                return Object.fromEntries(Object.entries(current).filter(([name]) => name !== field.name));
              }
              return {
                ...current,
                [field.name]: isCheckbox ? String(event.target.checked) : event.target.value
              };
            });
            clearErrors(key);
          }}
        />
        {message ? <span id={`${id}-error`} className="connections-create-field-error">{message}</span> : null}
      </ConnectionSettingField>
    );
  }

  function renderSchemeSetting(field: AuthSchemeField) {
    if (apiKeyFields?.placement.name === field.name) return renderApiKeyPlacement(field);

    const id = `${nameId}-scheme-${safeId(field.name)}`;
    const key = `settings.${field.name}`;
    const message = fieldError(key, field.required && !isSettingPresent(field, visibleSettings[field.name]) ? `${field.displayName} is required.` : undefined);
    const placeholder = field.name === apiKeyFields?.headerName.name
      ? "Authorization"
      : field.name === apiKeyFields?.queryName.name ? "api_key" : undefined;
    return (
      <div className="connection-setting-field" key={field.name}><StudioField controlId={id} label={<>{field.displayName}{field.required ? " (required)" : ""}</>}>

        <input
          id={id}
          value={visibleSettings[field.name] ?? ""}
          placeholder={placeholder}
          required={field.required}
          autoComplete="off"
          aria-invalid={!!message || undefined}
          aria-describedby={message ? `${id}-error` : undefined}
          onBlur={() => touch(key)}
          disabled={!contextIsCurrent || submitting}
          onChange={event => {
            setSettings(current => ({ ...current, [field.name]: event.target.value }));
            clearErrors(key);
          }}
        />
        {message ? <span id={`${id}-error`} className="connections-create-field-error">{message}</span> : null}
      </StudioField></div>
    );
  }

  function renderApiKeyPlacement(field: AuthSchemeField) {
    const id = `${nameId}-scheme-${safeId(field.name)}`;
    const rawPlacement = visibleSettings[field.name];
    const key = `settings.${field.name}`;
    const message = fieldError(key) || (invalidPlacement ? "Choose Header or Query for this connection." : undefined);
    return (
      <div className="connection-setting-field" key={field.name}><StudioField controlId={id} label={<>{field.displayName}{field.required ? " (required)" : ""}</>}>

        <select
          id={id}
          required={field.required}
          value={effectivePlacement ?? rawPlacement ?? "header"}
          aria-invalid={!!message || undefined}
          aria-describedby={message ? placementErrorId : undefined}
          disabled={!contextIsCurrent || submitting}
          onChange={event => {
            setSettings(current => ({ ...current, [field.name]: event.target.value }));
            clearErrors(key);
          }}
        >
          {invalidPlacement ? <option value={rawPlacement}>Unsupported placement: {rawPlacement}</option> : null}
          <option value="header">Header</option>
          <option value="query">Query</option>
        </select>
        {message ? <span className="connections-create-field-error" id={placementErrorId}>{message}</span> : null}
      </StudioField></div>
    );
  }

  const authenticationSection = (
    <section className="connections-create-section" aria-labelledby={authenticationTitleId}>
      <h3 id={authenticationTitleId}>Authentication</h3>
      {directSchemeFields.map(renderSchemeSetting)}

      {sensitiveFields.map(field => (
        <ConnectionCredentialField
          key={`${typeName}:${authScheme}:${field.name}`}
          context={context}
          field={field}
          value={visibleCredentials[field.name] ?? defaultCredentialInput()}
          allowUnchanged={isEdit && initialConnection.secretFieldNames.includes(field.name)}
          disabled={!contextIsCurrent || submitting}
          error={fieldErrors[`secretFields.${field.name}`]}
          onChange={input => setCredentialInput(field.name, input)}
        />
      ))}
      {directSchemeFields.length === 0 && sensitiveFields.length === 0
        ? <p className="connections-create-section-empty">No additional authentication fields required.</p>
        : null}
    </section>
  );

  const serviceSettingsSection = (
    <>
      {directTypeFields.length > 0 ? (
        <section className="connections-create-section" aria-labelledby={serviceSettingsTitleId}>
          <h3 id={serviceSettingsTitleId}>Service settings</h3>
          {directTypeFields.map(renderTypeSetting)}
        </section>
      ) : typeSettings.length === 0 ? (
        <section className="connections-create-section" aria-labelledby={serviceSettingsTitleId}>
          <h3 id={serviceSettingsTitleId}>Service settings</h3>
          <p className="connections-create-section-empty">No additional service settings required.</p>
        </section>
      ) : null}

      {showAddressGuidance ? (
        <p className="connections-create-guidance" id={addressGuidanceId} role="note">
          Enter the Base URL above or configure Allowed hosts in More options.
        </p>
      ) : null}
    </>
  );

  return (
    <StudioDialog open title={isEdit ? "Edit connection" : "New connection"} closeLabel={isEdit ? "Close edit connection dialog" : "Close create connection dialog"}
      className="connections-create-shell" initialFocusRef={firstField} dismissDisabled={!contextIsCurrent || submitting} onClose={onCancel}
      description={isEdit ? "Update settings and credentials for this connection. Secret values are never shown here." : "Choose a service and how it authenticates. Secret values are never shown here."}
      footer={<StudioDialogFooter onCancel={onCancel} cancelDisabled={submitting} confirmDisabled={!canSubmit || submitting}
        confirmProps={{ form: formId }} confirmLabel={submitting ? (isEdit ? "Saving…" : "Creating…") : (isEdit ? "Save" : "Create")} />}>
      <form id={formId} ref={element => {
        formRef.current = element;
        firstField.current = element?.querySelector<HTMLElement>("input:not(:disabled), select:not(:disabled)") ?? null;
      }} aria-busy={submitting || undefined} onSubmit={event => void submit(event)}>
          <div className="connections-create-content">
            {error ? <p ref={errorRef} className="connections-create-error" role="alert" tabIndex={-1}>{error}</p> : null}
            <div className="connections-create-fields">
              <div className="connections-create-field connections-create-name"><StudioField controlId={nameId} label="Name">

                <input
                  id={nameId}
                  data-dialog-initial-focus={!isEdit}
                  required={!isEdit}
                  autoComplete="off"
                  readOnly={isEdit}
                  aria-invalid={!!visibleNameError || undefined}
                  aria-describedby={`${nameId}-help${visibleNameError ? ` ${nameId}-error` : ""}`}
                  onBlur={() => touch("name")}
                  disabled={isEdit || !contextIsCurrent || submitting}
                  value={contextIsCurrent ? name : ""}
                  onChange={event => {
                    setName(event.target.value);
                    clearErrors("name");
                  }}
                />
                <small id={`${nameId}-help`}>{isEdit ? "Name cannot be changed." : "Use letters, numbers, dots, dashes or underscores. Maximum 128 characters."}</small>
                {visibleNameError ? <span id={`${nameId}-error`} className="connections-create-field-error">{visibleNameError}</span> : null}
              </StudioField></div>
              {isEdit ? <>
                <div className="connections-create-field"><StudioField controlId={`${nameId}-display-name`} label="Display name">
                  <input id={`${nameId}-display-name`} value={contextIsCurrent ? displayName : ""}
                    disabled={!contextIsCurrent || submitting}
                    onChange={event => setDisplayName(event.target.value)} />
                </StudioField></div>
                <div className="connections-create-field"><StudioField controlId={`${nameId}-tags`} label="Tags">
                  <input id={`${nameId}-tags`} value={contextIsCurrent ? tags : ""}
                    aria-describedby={`${nameId}-tags-help`} disabled={!contextIsCurrent || submitting}
                    onChange={event => setTags(event.target.value)} />
                  <small id={`${nameId}-tags-help`}>Separate tags with commas.</small>
                </StudioField></div>
              </> : null}
              <div className="connections-create-field"><StudioField controlId={typeId} label="Type">

                <select
                  id={typeId}
                  required
                  value={visibleTypeName}
                  disabled={isEdit || !contextIsCurrent || submitting}
                  onChange={event => changeType(event.target.value)}
                >
                  {descriptors.types.map(type => <option key={type.name} value={type.name}>{type.displayName}</option>)}
                </select>
              </StudioField></div>
              <div className="connections-create-field"><StudioField controlId={schemeId} label="Auth scheme">

                <select
                  id={schemeId}
                  required
                  value={visibleAuthScheme}
                  disabled={isEdit || !contextIsCurrent || submitting || availableSchemes.length === 0}
                  onChange={event => changeScheme(event.target.value)}
                >
                  {availableSchemes.map(scheme => <option key={scheme.name} value={scheme.name}>{scheme.displayName}</option>)}
                </select>
              </StudioField></div>
            </div>

            {apiKeyFields ? <>{authenticationSection}{serviceSettingsSection}</> : <>{serviceSettingsSection}{authenticationSection}</>}

            {(advancedTypeFields.length > 0 || apiKeyFields && advancedSettingNames.size > 0) ? (
              <AdvancedSection
                label="More options"
                setCount={advancedSetCount}
                hasError={advancedHasError}
                allowCollapseWhenSet
              >
                <div className="connections-create-advanced-fields">
                  {advancedTypeFields.map(renderTypeSetting)}
                  {apiKeyFields && !apiKeyFields.placement.required ? renderApiKeyPlacement(apiKeyFields.placement) : null}
                  {visibleAdvancedApiKeyNames.map(renderSchemeSetting)}
                </div>
              </AdvancedSection>
            ) : null}
          </div>

      </form>
    </StudioDialog>
  );
}

function initialTypeName(descriptors: ConnectionDescriptorsResponse) {
  return descriptors.types.some(type => type.name === "http") ? "http" : descriptors.types[0]?.name ?? "";
}

function initialSchemeName(descriptors: ConnectionDescriptorsResponse, typeName: string, preferredName?: string) {
  const supported = descriptors.types.find(type => type.name === typeName)?.supportedSchemes ?? [];
  if (preferredName && supported.includes(preferredName)) return preferredName;
  return descriptors.schemes.find(scheme => supported.includes(scheme.name))?.name ?? "";
}

export function resolveApiKeyPlacement(value?: string): "header" | "query" | null {
  if (!value || value.trim().length === 0) return "header";
  const placement = value.toLowerCase();
  return placement === "header" || placement === "query" ? placement : null;
}

function getHttpAddressFields(type?: ConnectionTypeDescriptor) {
  if (type?.name !== "http") return undefined;
  const baseUrl = findUniqueField(type.settings, "baseUrl");
  const allowedHosts = findUniqueField(type.settings, "allowedHosts");
  if (!isKnownHttpSetting(baseUrl, "baseUrl", "url") || !isKnownHttpSetting(allowedHosts, "allowedHosts", "text")) return undefined;
  return { baseUrl, allowedHosts };
}

function getBuiltInApiKeyFields(type?: ConnectionTypeDescriptor, scheme?: AuthSchemeDescriptor) {
  if (type?.name !== "http" || scheme?.name !== "api-key") return undefined;
  const headerName = findUniqueField(scheme.fields, "headerName");
  const placement = findUniqueField(scheme.fields, "placement");
  const queryName = findUniqueField(scheme.fields, "queryName");
  const apiKey = findUniqueField(scheme.fields, "apiKey");
  if (!isKnownApiKeyTextField(headerName, "headerName")
    || !isKnownApiKeyTextField(placement, "placement")
    || !isKnownApiKeyTextField(queryName, "queryName")
    || placement.required === true
    || !apiKey?.sensitive
    || apiKey.editorHint !== "password"
    || apiKey.required !== true) return undefined;
  return { headerName, placement, queryName };
}

function findUniqueField<T extends { name: string }>(fields: readonly T[], name: string) {
  const matching = fields.filter(field => field.name === name);
  return matching.length === 1 ? matching[0] : undefined;
}

function isKnownHttpSetting(field: ConnectionSettingField | undefined, name: string, editorHint: string): field is ConnectionSettingField {
  return field?.name === name && field.editorHint === editorHint;
}

function isKnownApiKeyTextField(field: AuthSchemeField | undefined, name: string): field is AuthSchemeField {
  return field?.name === name && field.sensitive === false && field.editorHint === "text";
}

function defaultCredentialInput(): ConnectionCredentialInput {
  return { source: "secret", existingSecretName: "" };
}

function buildInitialCredentials(connection: ConnectionMetadata): Record<string, ConnectionCredentialInput> {
  const credentials: Record<string, ConnectionCredentialInput> = {};
  for (const fieldName of connection.secretFieldNames) {
    credentials[fieldName] = { source: "unchanged" };
  }
  return credentials;
}

function isSettingPresent(field: { editorHint: string }, value?: string) {
  return field.editorHint === "checkbox" ? value === "true" : !!value?.trim();
}

function validateName(value: string) {
  const normalized = value.trim().toLowerCase();
  if (!normalized) return "Name is required.";
  if (normalized.length > 128) return "Use at most 128 characters for Name.";
  if (!/^[a-z0-9._-]+$/.test(normalized)) return "Use letters, numbers, dots, dashes or underscores. Spaces are not allowed.";
  return null;
}

function safeId(value: string) {
  return value.replace(/[^a-zA-Z0-9_-]/g, "-");
}

function ConnectionSettingField({ id, checkbox, label, children }: { id: string; checkbox: boolean; label: React.ReactNode; children: React.ReactNode }) {
  return checkbox ? <div className="connection-setting-field"><label htmlFor={id}>{label}</label>{children}</div>
    : <StudioField className="connection-setting-field" controlId={id} label={label}>{children}</StudioField>;
}
