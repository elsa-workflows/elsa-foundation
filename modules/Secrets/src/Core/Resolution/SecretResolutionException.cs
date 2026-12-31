namespace Elsa.Secrets.Core.Resolution;

/// <summary>A managed exchange could not open its field. The failure code excludes provider details and values.</summary>
public sealed class SecretResolutionException(SecretResolutionFailureCode failureCode) : InvalidOperationException("The secret could not be resolved.")
{
    public SecretResolutionFailureCode FailureCode { get; } = failureCode;
}
