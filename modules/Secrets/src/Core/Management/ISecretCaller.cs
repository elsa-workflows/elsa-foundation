namespace Elsa.Secrets.Core.Management;

/// <summary>Provides the trusted host identity for audit attribution. A background operation may have no actor.</summary>
public interface ISecretCaller
{
    string? ActorId { get; }
}
