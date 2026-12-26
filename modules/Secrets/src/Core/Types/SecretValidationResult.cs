namespace Elsa.Secrets.Core.Types;

public sealed class SecretValidationResult
{
    public bool Succeeded { get; set; }
    public string? Error { get; set; }

    public static SecretValidationResult Success() => new() { Succeeded = true };

    public static SecretValidationResult Failure(string error) => new() { Succeeded = false, Error = error };
}
