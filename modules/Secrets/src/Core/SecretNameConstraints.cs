using Elsa.Secrets.Core.Management;

namespace Elsa.Secrets.Core;

/// <summary>Portable persistence bounds for case-preserving secret names and their normalized identities.</summary>
public static class SecretNameConstraints
{
    public const int MaximumLength = 256;

    /// <summary>The longest identifier the deleted row can hold in its tombstone column.</summary>
    public const int MaximumIdLength = 64;

    /// <summary>
    /// The most characters a secret's tenant id, normalized name and id may have together. A store keys a deleted
    /// secret by all three, its id being the tombstone that frees the name, and 450 UTF-16 characters are the 900
    /// bytes SQL Server allows a clustered key. A generated id is an 11-character
    /// <see cref="Elsa.Primitives.Identity.ShortIdentityGenerator"/> id, so a tenant id and a name may have 439 between them.
    /// </summary>
    public const int MaximumKeyLength = 450;

    public static void Validate(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new InvalidSecretException("A secret name is required.");
        if (name.Length > MaximumLength)
            throw new InvalidSecretException($"A secret name cannot exceed {MaximumLength} characters.");

        if (!HasValidCharacters(name))
        {
            throw new InvalidSecretException(
                "A secret name must be trimmed and contain only letters, numbers, dot, dash, underscore, and colon.");
        }
    }

    /// <summary>Checks that a record's ID can serve as its tombstone when the secret is deleted.</summary>
    public static void ValidateRecordId(string id)
    {
        ArgumentNullException.ThrowIfNull(id);
        if (!IsValidId(id))
            throw new ArgumentException(IdRequirement, nameof(id));
    }

    /// <summary>
    /// Refuses a new secret whose tenant id, name and id together exceed <see cref="MaximumKeyLength"/>. Checked when a
    /// secret is created, on every provider, so a secret created since this bound can always be deleted: on SQL Server the
    /// row its delete writes would otherwise be refused.
    /// </summary>
    public static void ValidateKeyLength(string tenantId, string name, string id)
    {
        if (!IsValidId(id))
            throw new InvalidOperationException(IdRequirement);

        var available = MaximumKeyLength - tenantId.Length - id.Length;
        if (name.Length <= available)
            return;

        throw new InvalidSecretException(
            $"Secret name cannot exceed {Math.Max(available, 0)} characters in this tenant: a secret's tenant id, name " +
            $"and id together cannot exceed {MaximumKeyLength} characters, or the secret could not be deleted.");
    }

    private static bool IsValidId(string id) => !string.IsNullOrWhiteSpace(id) && id.Length <= MaximumIdLength;

    private static string IdRequirement => $"A secret identifier must be non-blank and at most {MaximumIdLength} characters long.";

    internal static bool HasValidCharacters(string name) =>
        name.All(character => char.IsAsciiLetterOrDigit(character) || character is '.' or '-' or '_' or ':');
}
