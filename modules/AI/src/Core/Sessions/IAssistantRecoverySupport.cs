
namespace Elsa.AI.Core.Sessions;

/// <summary>
/// Preview: what a host restart does to this composition's assistant sessions, as bootstrap reports it. Overridable, at most
/// one; normally not replaced, because only the default can see whether the default session owner participates with every
/// default lifecycle service over a fencing record store.
/// </summary>
public interface IAssistantRecoverySupport
{
    /// <summary>One of the <see cref="AssistantRecoveryModes"/> values.</summary>
    string Describe();
}

/// <summary>Preview: the values of <see cref="IAssistantRecoverySupport.Describe"/> and of the bootstrap <c>recovery</c> field.</summary>
public static class AssistantRecoveryModes
{
    /// <summary>A store other than the in-memory default backs a supported composition: sessions are recovered after a restart.</summary>
    public const string Durable = "durable";
    /// <summary>The in-memory default: sessions survive reloads while the process lives, and a restart ends them.</summary>
    public const string ProcessLifetime = "processLifetime";
    /// <summary>The composition cannot recover its sessions, or its support could not be evaluated.</summary>
    public const string Unsupported = "unsupported";
}
