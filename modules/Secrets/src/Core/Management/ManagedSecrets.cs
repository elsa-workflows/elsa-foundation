using Elsa.Secrets.Core.Stores;
using Elsa.Secrets.Core.Types;

namespace Elsa.Secrets.Core.Management;

/// <summary>A field of a particular instance of an owner. Recreating the owner changes its identity.</summary>
public sealed record ManagedSecretField(string TenantId, string OwnerName, string OwnerId, string FieldName)
{
    /// <summary>The label for a new credential. Its storage key is always derived from the owner and field.</summary>
    public string? DisplayName { get; init; }
}

/// <summary>Information needed for a conditional update. Never contains the value.</summary>
public sealed class ManagedSecretState
{
    internal ManagedSecretState(SecretMetadata secret)
    {
        if (string.IsNullOrWhiteSpace(secret.Id) || string.IsNullOrWhiteSpace(secret.Revision))
            throw new SecretStoreConfigurationException("Managed credential updates require a secret identity and revision.");

        SecretId = secret.Id;
        Revision = secret.Revision;
    }

    public string SecretId { get; }
    public string Revision { get; }
}

public enum SecretBinding
{
    Unavailable,
    External,
    Owned
}

/// <summary>
/// A host-selected integration. Binding distinguishes an owned field from an external reference.
/// Writes derive their own target and compare the stored owner's identity when changing an existing value.
/// </summary>
public sealed class ManagedSecrets
{
    private readonly string _prefix;
    private readonly ISecretAdministration _owned;
    private readonly ISecretAdministration _references;
    private readonly TimeProvider _clock;
    private readonly ManagedSecretExchanges _exchanges;
    private readonly string _storeName;
    private readonly string? _runtimeField;

    internal ManagedSecrets(string prefix, ISecretAdministration owned, ISecretAdministration references, TimeProvider clock, ManagedSecretExchanges exchanges, string storeName, string? runtimeField)
    {
        _prefix = prefix;
        _owned = owned;
        _references = references;
        _clock = clock;
        _exchanges = exchanges;
        _storeName = storeName;
        _runtimeField = runtimeField;
    }

    public async Task<SecretBinding> CheckBindingAsync(
        string tenantId, string name, string? previousOwnerId, CancellationToken cancellationToken = default)
    {
        var secret = await _references.FindAsync(tenantId, name, cancellationToken);
        if (secret is not { Status: SecretStatus.Active, CurrentVersion: not null } ||
            secret.TenantId != tenantId ||
            !string.Equals(secret.TypeName, SecretTypeNames.Text, StringComparison.OrdinalIgnoreCase) ||
            secret.ExpiresAt <= _clock.GetUtcNow())
            return SecretBinding.Unavailable;

        return !string.IsNullOrWhiteSpace(previousOwnerId) && secret.OwnerId == previousOwnerId
            ? SecretBinding.Owned
            : SecretBinding.External;
    }

    public string NameOf(ManagedSecretField field)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(field.OwnerId);
        ArgumentException.ThrowIfNullOrWhiteSpace(field.OwnerName);
        ArgumentException.ThrowIfNullOrWhiteSpace(field.FieldName);
        if (field.OwnerName.Contains(':'))
            throw new ArgumentException("An owner name cannot contain the field separator.", nameof(field));

        return $"{_prefix}:{field.OwnerName.Trim().ToLowerInvariant()}:{field.FieldName.Trim()}";
    }

    public async Task<ManagedSecretState?> FindAsync(ManagedSecretField field, CancellationToken cancellationToken = default)
    {
        var name = NameOf(field);
        var current = await _owned.FindAsync(field.TenantId, name, cancellationToken);
        if (current is null)
            return null;
        if (current.TenantId != field.TenantId || current.OwnerId != field.OwnerId)
            throw new SecretNameInUseException(name);

        return new ManagedSecretState(current);
    }

    public Task<PendingSecretCreation> CreatePendingAsync(ManagedSecretField field, string value, CancellationToken cancellationToken = default) =>
        _owned.CreatePendingAsync(field.TenantId, CreateRequest(field, value), cancellationToken);

    public async Task CreateAsync(ManagedSecretField field, string value, CancellationToken cancellationToken = default) =>
        await _owned.CreateAsync(field.TenantId, CreateRequest(field, value), cancellationToken);

    /// <summary>Authorize the eventual write now, while the initiating principal is present.</summary>
    public async Task BeginExchangeAsync(ManagedSecretField source, int ownerVersion, string targetField,
        string value, DateTimeOffset expiresAt, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(ownerVersion);
        if (expiresAt <= _clock.GetUtcNow())
            throw new ArgumentOutOfRangeException(nameof(expiresAt));

        var target = source with { FieldName = targetField };
        var name = NameOf(target);
        var tenant = source.TenantId;
        if (string.Equals(name, NameOf(source), StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("The destination must differ from the temporary field.", nameof(targetField));

        var current = await _owned.FindAsync(tenant, name, cancellationToken);
        if (current is not null && (current.TenantId != tenant || current.OwnerId != source.OwnerId ||
                current.Status != SecretStatus.Active || current.CurrentVersion is null))
            throw new SecretNameInUseException(name);

        var write = new PendingSecretWrite(name, current?.Id, current?.CurrentVersion, ownerVersion);
        await _owned.CreateAsync(tenant, CreateRequest(source, value, expiresAt, write), cancellationToken);
    }

    /// <summary>Consume a still-current authorization before contacting the external service.</summary>
    public Task<SecretExchange> ClaimExchangeAsync(ManagedSecretField source, int ownerVersion, string targetField,
        CancellationToken cancellationToken = default) =>
        _exchanges.ClaimAsync(source, NameOf(source), ownerVersion, NameOf(source with { FieldName = targetField }), cancellationToken);

    /// <summary>Open only the runtime field selected by the host. A write is conditional on the value read here.</summary>
    public Task<SecretExchange> OpenRuntimeFieldAsync(ManagedSecretField field, CancellationToken cancellationToken = default)
    {
        if (_runtimeField is null || field.FieldName != _runtimeField)
            throw new InvalidOperationException("The integration does not own this runtime field.");

        return _exchanges.OpenRuntimeFieldAsync(field, NameOf(field), _storeName, cancellationToken);
    }

    /// <summary>Replace only the exact record observed by <see cref="FindAsync"/>. Expiry alone is not a write.</summary>
    public async Task RotateAsync(ManagedSecretField field, string value, ManagedSecretState expected, CancellationToken cancellationToken = default) =>
        await _owned.RotateAsync(field.TenantId, NameOf(field), new RotateSecretRequest
        {
            ExpectedOwnerId = field.OwnerId,
            ExpectedSecretId = expected.SecretId,
            ExpectedRevision = expected.Revision,
            Value = value
        }, cancellationToken);

    public Task<bool> DeleteAsync(ManagedSecretField field, CancellationToken cancellationToken = default) =>
        _owned.DeleteAsync(field.TenantId, NameOf(field), field.OwnerId, cancellationToken);

    private CreateSecretRequest CreateRequest(ManagedSecretField field, string value, DateTimeOffset? expiresAt = null, PendingSecretWrite? write = null) =>
        new()
        {
            Name = NameOf(field),
            OwnerId = field.OwnerId,
            PendingWrite = write,
            DisplayName = field.DisplayName,
            TypeName = SecretTypeNames.Text,
            StoreName = _storeName,
            ExpiresAt = expiresAt,
            Value = value,
            Tags = write is null ? [$"owned-by-{_prefix}", field.OwnerName] : []
        };
}
