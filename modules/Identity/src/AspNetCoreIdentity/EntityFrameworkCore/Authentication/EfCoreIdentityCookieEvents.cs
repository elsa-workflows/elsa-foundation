using System.Security.Claims;
using Elsa.Foundation.Identity.Core.Authentication;
using Elsa.Foundation.Identity.Core.Authorization;
using Elsa.Foundation.Identity.Core.Iam;
using Elsa.Foundation.Identity.AspNetCoreIdentity.Models;
using Elsa.Persistence.Core.Contracts;
using Elsa.Persistence.Core.Models;
using Elsa.Primitives.Exceptions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;

namespace Elsa.Foundation.Identity.AspNetCoreIdentity.EntityFrameworkCore.Authentication;

/// <summary>
/// Rejects first-party cookies whose tenant or security stamp no longer resolves, or whose user is disabled, and
/// answers refused callers with 401 or 403.
/// </summary>
internal sealed class EfCoreIdentityCookieEvents(
    UserManager<AspNetCoreIdentityUser> userManager,
    IUserStore users,
    ITenantMembershipStore memberships,
    ITokenSubjectResolver subjects,
    IPersistenceAccessContextAccessor accessContextAccessor,
    IPersistenceAccessContextBinder accessContextBinder,
    IOptions<IdentityOptions> identityOptions, IAuthenticationSessionStore? sessions = null,
    ICanonicalUserSignInService? canonical = null) : CookieAuthenticationEvents
{
    public override async Task ValidatePrincipal(CookieValidatePrincipalContext context)
    {
        if (context.Principal?.Identity?.IsAuthenticated != true)
            return;

        if (!subjects.TryResolve(context.Principal, out var identity) || identity.UserId is null)
        { await RejectAsync(context); return; }
        var subject = identity.UserId;
        var tenantId = identity.TenantId;
        var stamp = context.Principal.FindFirstValue(identityOptions.Value.ClaimsIdentity.SecurityStampClaimType);
        if (string.IsNullOrWhiteSpace(subject) || string.IsNullOrWhiteSpace(tenantId) || string.IsNullOrWhiteSpace(stamp))
        {
            await RejectAsync(context);
            return;
        }

        if (accessContextAccessor.Current.Scope != new PersistenceScope(tenantId))
        {
            try { accessContextBinder.Bind(PersistenceAccessContext.Scoped(new PersistenceScope(tenantId))); }
            catch (InvalidOperationException) { await RejectAsync(context); return; }
        }

        var user = await userManager.FindByIdAsync(subject);
        if (user is null || !string.Equals(user.TenantId, tenantId, StringComparison.Ordinal) ||
            !string.Equals(await userManager.GetSecurityStampAsync(user), stamp, StringComparison.Ordinal) ||
            (await users.FindAsync(user.TenantId, user.Id, context.HttpContext.RequestAborted))?.Status != UserStatus.Active)
        { await RejectAsync(context); return; }
        var membership = await memberships.FindAsync(tenantId, subject, context.HttpContext.RequestAborted);
        if (membership is not null && membership.Status != TenantMembershipStatus.Active) { await RejectAsync(context); return; }
        var ids = context.Principal.FindAll(IdentityClaimTypes.SessionId).ToArray();
        if (sessions is not null || ids.Length != 0)
        {
            try
            {
                if (sessions is null || canonical is null || ids.Length != 1 || ids[0].Value.Length != 64 || !sessions.IsDurable)
                { await RejectAsync(context); return; }
                var session = await sessions.FindAsync(tenantId, ids[0].Value, context.HttpContext.RequestAborted);
                var now = DateTimeOffset.UtcNow;
                if (session is null || session.TenantId != tenantId || session.UserId != subject || session.RevokedAt is not null ||
                    session.CreatedAt > now || session.ExpiresAt <= now || !await canonical.ValidateSessionAsync(session, context.HttpContext.RequestAborted))
                    await RejectAsync(context);
            }
            // A rejection deletes the cookie, so an outage ends the request instead of the session.
            catch (Exception exception) when (!DatabaseFailures.IsTemporary(exception) &&
                !(exception is OperationCanceledException && context.HttpContext.RequestAborted.IsCancellationRequested))
            { await RejectAsync(context); }
        }
    }

    /// <summary>
    /// Answers 401, because Elsa's routes are called by scripts and other programs, which can't use a login page.
    /// Only a route that starts a sign-in redirects there, and says so with <see cref="IAllowCookieRedirectMetadata"/>.
    /// </summary>
    public override Task RedirectToLogin(RedirectContext<CookieAuthenticationOptions> context)
    {
        if (context.HttpContext.GetEndpoint()?.Metadata.GetMetadata<IAllowCookieRedirectMetadata>() is not null)
            return base.RedirectToLogin(context);

        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
        return Task.CompletedTask;
    }

    /// <summary>Answers 403, because Elsa has no page that tells a caller they lack permission.</summary>
    public override Task RedirectToAccessDenied(RedirectContext<CookieAuthenticationOptions> context)
    {
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        return Task.CompletedTask;
    }

    private static async Task RejectAsync(CookieValidatePrincipalContext context)
    {
        context.RejectPrincipal();
        await context.HttpContext.SignOutAsync(context.Scheme.Name);
    }
}
