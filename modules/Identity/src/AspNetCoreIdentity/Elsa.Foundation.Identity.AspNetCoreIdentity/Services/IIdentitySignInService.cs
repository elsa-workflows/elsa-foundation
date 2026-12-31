using Elsa.Foundation.Identity.AspNetCoreIdentity.Models;
using Elsa.Foundation.Identity.Core.Authentication;

namespace Elsa.Foundation.Identity.AspNetCoreIdentity.Services;

/// <summary>
/// First-party password sign-in over ASP.NET Core Identity. Validates credentials, issues the Identity
/// cookie, and returns the resulting <see cref="AuthSession"/>.
/// </summary>
internal interface IIdentitySignInService
{
    /// <summary>
    /// Validates <paramref name="username"/>/<paramref name="password"/> (optionally scoped to
    /// <paramref name="tenantId"/>), signs the user in on the cookie scheme, and returns the session, or a
    /// failed result when the credentials are invalid.
    /// </summary>
    ValueTask<SignInOutcome> PasswordSignInAsync(string username, string password, string? tenantId, CancellationToken cancellationToken = default);
}

/// <summary>
/// The result of a first-party password sign-in attempt. <paramref name="Result"/> and <paramref name="User"/> are for the
/// audit event only: a caller who learns why a sign-in was refused learns which accounts exist.
/// </summary>
internal sealed record SignInOutcome(AuthSession? Session, AspNetCoreIdentityUser? User, string Result)
{
    public bool Succeeded => Session is not null;

    public static SignInOutcome Refused(string result, AspNetCoreIdentityUser? user = null) => new(null, user, result);

    public static SignInOutcome Success(AuthSession session, AspNetCoreIdentityUser user) => new(session, user, "signed-in");
}
