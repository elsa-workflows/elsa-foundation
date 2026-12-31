namespace Elsa.PacedCalls.Core;

/// <summary>What one attempt brought back.</summary>
public sealed record CallResult(CallResultKind Kind, string? Response, string? Reason)
{
    /// <summary>Whether the endpoint gave a final answer, which also shows that it is up.</summary>
    public bool IsAnswer => Kind is CallResultKind.Accepted or CallResultKind.Rejected;

    /// <summary>For logs, so without the response.</summary>
    public override string ToString() => Reason is null ? $"{Kind}" : $"{Kind}: {Reason}";

    public static CallResult Accepted(string? response) => new(CallResultKind.Accepted, response, null);
    public static CallResult Rejected(string reason, string? response = null) => new(CallResultKind.Rejected, response, reason);
    public static CallResult Invalid(string reason) => new(CallResultKind.Invalid, null, reason);
    public static CallResult Unavailable(string reason) => new(CallResultKind.Unavailable, null, reason);
    public static CallResult Unknown(string reason) => new(CallResultKind.Unknown, null, reason);
}

public enum CallResultKind
{
    /// <summary>The endpoint did what was asked.</summary>
    Accepted,

    /// <summary>The endpoint refused the call itself, so sending it again makes no sense.</summary>
    Rejected,

    /// <summary>The handler didn't send the call, because it can't be right. The call ends as rejected.</summary>
    Invalid,

    /// <summary>The endpoint certainly did nothing with the call: it was down, overloaded or unreachable.</summary>
    Unavailable,

    /// <summary>The call left, and nobody knows whether the endpoint acted on it: a timeout or a connection lost halfway.</summary>
    Unknown
}
