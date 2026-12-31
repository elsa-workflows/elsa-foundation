namespace Elsa.Foundation.Identity.Core.Authorization;

public enum OperationAuthorization
{
    Forbidden,
    AuthenticationRequired,
    Granted
}

public sealed class AuthenticationRequiredException() : UnauthorizedAccessException("Authentication is required.");
public sealed class PermissionDeniedException() : UnauthorizedAccessException("The operation is forbidden.");

public static class OperationAuthorizationExtensions
{
    public static bool IsGranted(this OperationAuthorization decision) => decision switch
    {
        OperationAuthorization.Granted => true,
        OperationAuthorization.AuthenticationRequired or OperationAuthorization.Forbidden => false,
        _ => throw new ArgumentOutOfRangeException(nameof(decision))
    };

    public static void Demand(this OperationAuthorization decision)
    {
        if (decision.IsGranted())
            return;

        if (decision == OperationAuthorization.AuthenticationRequired)
            throw new AuthenticationRequiredException();

        throw new PermissionDeniedException();
    }
}

/// <summary>Only a granted call has a value. An exception from the operation still propagates.</summary>
public sealed class AuthorizationAttempt<T>
{
    private readonly T? _value;

    private AuthorizationAttempt(OperationAuthorization status, T? value) => (Status, _value) = (status, value);

    public OperationAuthorization Status { get; }
    public T Value => Status.IsGranted() ? _value! : throw new InvalidOperationException("The operation did not run.");

    public static AuthorizationAttempt<T> Granted(T value) => new(OperationAuthorization.Granted, value);

    public static AuthorizationAttempt<T> Rejected(OperationAuthorization status) =>
        status.IsGranted() ? throw new ArgumentException("Expected a refusal.", nameof(status)) : new(status, default);
}
