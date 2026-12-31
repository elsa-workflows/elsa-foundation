using Elsa.Connections.Core;
using Elsa.Connections.Core.AuthenticationSchemes;
using Elsa.Connections.Core.Authorization;
using Elsa.Connections.Core.Credentials;
using Elsa.Connections.Core.Management;
using Elsa.Connections.Core.Types;
using Elsa.Connections.Credentials;
using Elsa.Connections.NamedCredentials;
using Elsa.Secrets.Core.Management;

namespace Elsa.Connections.Management;

/// <summary>Checks where a create or update request takes its credentials from: an inline value, an existing secret or a named credential.</summary>
internal sealed class CredentialSources(
    ConnectionSecrets secrets,
    IConnectionPermissionGate permissionGate,
    NamedCredentialLimits namedCredentials)
{
    /// <summary>Checks the shape only, so it can run before the permission gate.</summary>
    public static void ValidateShape(IDictionary<string, ConnectionSecretFieldInput> inputs)
    {
        if (inputs is null)
            throw new ArgumentException("Connection credential fields cannot be null.", "secretFields");
        foreach (var (fieldName, input) in inputs)
        {
            if (input is null)
                throw InvalidCredentialSource(fieldName);

            var hasExistingSecret = !string.IsNullOrWhiteSpace(input.ExistingSecretName);
            var hasValue = !string.IsNullOrWhiteSpace(input.Value);
            var hasNamedCredential = !string.IsNullOrWhiteSpace(input.NamedCredentialName);
            var sourceKind = input.SourceKind?.Trim();

            if (string.IsNullOrWhiteSpace(sourceKind))
            {
                if (hasNamedCredential || (hasExistingSecret && hasValue))
                    throw InvalidCredentialSource(fieldName);

                continue;
            }

            if (string.Equals(sourceKind, ConnectionCredentialSourceKinds.Secret, StringComparison.OrdinalIgnoreCase))
            {
                if (hasNamedCredential || (hasExistingSecret && hasValue) || (!hasExistingSecret && !hasValue))
                    throw InvalidCredentialSource(fieldName);
                continue;
            }

            if (string.Equals(sourceKind, ConnectionCredentialSourceKinds.NamedCredential, StringComparison.OrdinalIgnoreCase))
            {
                if (!hasNamedCredential || hasExistingSecret || hasValue)
                    throw InvalidCredentialSource(fieldName);
                continue;
            }

            throw InvalidCredentialSource(fieldName);
        }
    }

    /// <summary>A connection without a credential its scheme requires could never authenticate, so it is not created.</summary>
    public static void EnsureRequiredPresent(AuthSchemeDescriptor scheme, IDictionary<string, ConnectionSecretFieldInput> inputs)
    {
        foreach (var field in scheme.Fields)
        {
            if (field is { Sensitive: true, Required: true } && !(inputs.TryGetValue(field.Name, out var input) && CarriesCredential(input)))
                throw new ArgumentException($"Connection credential field '{field.Name}' is required by scheme '{scheme.Name}'.", "secretFields");
        }
    }

    /// <summary>False for a field that was sent empty.</summary>
    public static bool CarriesCredential(ConnectionSecretFieldInput input)
    {
        if (!string.IsNullOrWhiteSpace(input.Value) || !string.IsNullOrWhiteSpace(input.ExistingSecretName))
            return true;

        return !string.IsNullOrWhiteSpace(input.NamedCredentialName) &&
            string.Equals(input.SourceKind?.Trim(), ConnectionCredentialSourceKinds.NamedCredential, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Binding a credential the request does not carry itself takes the bind-secret permission.</summary>
    public async ValueTask EnsureMayBindAsync(
        string tenantId,
        IDictionary<string, ConnectionSecretFieldInput> inputs,
        CancellationToken cancellationToken)
    {
        foreach (var input in inputs.Values)
        {
            var bindsExisting = !string.IsNullOrWhiteSpace(input.ExistingSecretName) ||
                (!string.IsNullOrWhiteSpace(input.NamedCredentialName) &&
                 string.Equals(input.SourceKind?.Trim(), ConnectionCredentialSourceKinds.NamedCredential, StringComparison.OrdinalIgnoreCase));
            if (bindsExisting)
            {
                await permissionGate.EnsureBindSecretAsync(tenantId, cancellationToken);
                return;
            }
        }
    }

    /// <summary>Check all references before any write. Only a matching managed record can retain ownership.</summary>
    public async Task<IReadOnlySet<string>> ValidateBindingsAsync(
        string tenantId,
        IDictionary<string, ConnectionSecretFieldInput> inputs,
        ConnectionDefinition? previous,
        CancellationToken cancellationToken)
    {
        var retained = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (fieldName, input) in inputs)
        {
            if (string.IsNullOrWhiteSpace(input.ExistingSecretName))
                continue;

            var name = input.ExistingSecretName.Trim();
            if (ConnectionSecrets.IsGrant(name))
                throw new ArgumentException("The tokens of a connection cannot be used as a connection credential.", nameof(inputs));

            var ownerId = previous is not null && OwnedSecrets.IsOwned(previous.SecretFields, fieldName, name)
                ? previous.IncarnationId
                : null;
            var binding = await secrets.Credentials.CheckBindingAsync(tenantId, name, ownerId, cancellationToken);
            if (binding == SecretBinding.Unavailable)
                throw new ArgumentException("The selected secret is unavailable for connection credentials.", nameof(inputs));

            if (binding == SecretBinding.Owned)
                retained.Add(fieldName);
        }

        return retained;
    }

    /// <summary>
    /// Refuses a connection whose named credentials the settings of the host don't let it use. A field in
    /// <paramref name="inputs"/> replaces the stored one.
    /// </summary>
    public void EnsureNamedCredentialsAllowed(
        string tenantId,
        IConnectionTypeProvider type,
        IAuthenticationSchemeProvider scheme,
        IDictionary<string, string> settings,
        IDictionary<string, ConnectionSecretField> stored,
        IDictionary<string, ConnectionSecretFieldInput> inputs)
    {
        var snapshot = new Dictionary<string, string>(settings, StringComparer.OrdinalIgnoreCase);
        var replaced = inputs.Where(input => CarriesCredential(input.Value)).ToDictionary(input => input.Key, input => input.Value.NamedCredentialName);
        var kept = stored.Where(field => !replaced.ContainsKey(field.Key)).Select(field => KeyValuePair.Create(field.Key, field.Value.NamedCredentialName));
        foreach (var (fieldName, credentialName) in kept.Concat(replaced))
        {
            if (!string.IsNullOrWhiteSpace(credentialName) &&
                namedCredentials.Refusal(credentialName, tenantId, ConnectionDestinations.Of(fieldName, type, scheme, snapshot)) is { } refusal)
                throw new ArgumentException(refusal, "secretFields");
        }
    }

    private static ArgumentException InvalidCredentialSource(string fieldName) =>
        new($"Connection credential field '{fieldName}' must specify exactly one supported source.", "secretFields");
}
