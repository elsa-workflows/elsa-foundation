namespace Elsa.Secrets.Core.Stores;

public sealed class SecretTestResult
{
    public bool Succeeded { get; set; }
    public string Code { get; set; } = "ok";
    public string? Message { get; set; }

    public static SecretTestResult Success() => new() { Succeeded = true, Code = "ok", Message = "Secret resolved successfully." };

    public static SecretTestResult Failure(string code, string message) => new() { Succeeded = false, Code = code, Message = message };
}
