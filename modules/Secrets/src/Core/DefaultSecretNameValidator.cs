namespace Elsa.Secrets.Core;

internal sealed class DefaultSecretNameValidator : ISecretNameValidator
{
    public bool IsValid(string? name, out string? error)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            error = "Secret name is required.";
            return false;
        }

        var trimmedName = name.Trim();

        if (trimmedName.Length > SecretNameConstraints.MaximumLength)
        {
            error = $"Secret name cannot exceed {SecretNameConstraints.MaximumLength} characters.";
            return false;
        }

        if (!SecretNameConstraints.HasValidCharacters(trimmedName))
        {
            error = "Secret name may contain only letters, numbers, dot, dash, underscore, and colon.";
            return false;
        }

        error = null;
        return true;
    }

    public string Normalize(string name) => name.Trim().ToLowerInvariant();
}
