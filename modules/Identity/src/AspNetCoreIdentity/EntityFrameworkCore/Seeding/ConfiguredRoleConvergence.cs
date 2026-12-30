using Elsa.Foundation.Identity.AspNetCoreIdentity.Models;
using Elsa.Foundation.Identity.AspNetCoreIdentity.Seeding;
using Elsa.Foundation.Identity.Core.Authentication;
using Elsa.Foundation.Identity.Core.Iam;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.Foundation.Identity.AspNetCoreIdentity.EntityFrameworkCore.Seeding;

/// <summary>
/// Gives each role in the settings exactly the permissions it has there. A role that is no longer in the settings stays
/// stored, because users may still have it, but it loses all its permissions.
/// </summary>
internal sealed class ConfiguredRoleConvergence(
    IdentitySeedCoordinator coordinator,
    IPagedRoleStore roles,
    IRevisionAwareRoleStore revisions,
    IPagedUserStore users,
    ITenantMembershipStore memberships,
    IUserSecurityStampStore<AspNetCoreIdentityUser> accounts,
    IServiceScopeFactory scopes)
{
    public async Task EnsureAsync(string tenantId, IReadOnlyList<ConfiguredRole> configured, CancellationToken cancellationToken)
    {
        var stored = new List<RoleRecord>();
        await foreach (var role in AllAsync((page, token) => roles.ListPageAsync(tenantId, page, token), cancellationToken)) stored.Add(role);

        foreach (var role in configured)
        {
            if (stored.Any(other => other.Id != role.Id && string.Equals(other.Name, role.Name, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException($"Role '{role.Name}' in the settings has the name of another role in the database.");
            await EnsureAsync(new(role.Id, tenantId, role.Name, role.Description, role.Permissions.ToHashSet(StringComparer.OrdinalIgnoreCase), System: true), cancellationToken);
        }

        foreach (var removed in stored.Where(role => ConfiguredRole.Owns(role) && configured.All(other => other.Id != role.Id)))
            await EnsureAsync(removed with { Permissions = new HashSet<string>(), System = true }, cancellationToken);
    }

    private Task EnsureAsync(RoleRecord role, CancellationToken cancellationToken) =>
        coordinator.ConvergeAsync($"role '{role.Name}'", async () =>
        {
            var stored = await revisions.FindWithRevisionAsync(role.TenantId, role.Id, cancellationToken);
            var current = stored?.Record;
            var same = current is not null && current.Name == role.Name && current.Description == role.Description && role.Permissions.SetEquals(current.Permissions);
            if (same && current!.System) return IdentitySeedCoordinator.Settled;

            // A session and its tokens keep the permissions of the sign-in, so a role that loses some also ends them. The
            // role is saved first, or someone could sign in again with the old permissions. Until the sessions have ended
            // it is not a System role yet, so that a start after a failure ends them again.
            var revision = stored?.Revision;
            if (current is not null && (!current.System || !role.Permissions.IsSupersetOf(current.Permissions)))
            {
                if (!same || current.System)
                {
                    var saved = await revisions.SaveWithRevisionAsync(role with { System = false }, revision, cancellationToken);
                    if (saved.Status is not IamRevisionSaveStatus.Saved) return IdentitySeedCoordinator.Attempt<bool>.Retry;
                    revision = saved.Revision;
                }
                await EndSessionsAsync(role, cancellationToken);
            }

            if ((await revisions.SaveWithRevisionAsync(role, revision, cancellationToken)).Status is not IamRevisionSaveStatus.Saved)
                return IdentitySeedCoordinator.Attempt<bool>.Retry;
            return IdentitySeedCoordinator.Settled;
        }, cancellationToken);

    private async Task EndSessionsAsync(RoleRecord role, CancellationToken cancellationToken)
    {
        await foreach (var user in AllAsync((page, token) => users.ListPageAsync(role.TenantId, page, cancellationToken: token), cancellationToken))
        {
            if (!Has(user.RoleIds) && !Has((await memberships.FindAsync(role.TenantId, user.Id, cancellationToken))?.RoleIds)) continue;

            await coordinator.ConvergeAsync("the end of a user's sessions", async () =>
            {
                if (await accounts.FindByIdAsync(user.Id, cancellationToken) is not { } account) return IdentitySeedCoordinator.Settled;
                // Not through UserManager: it validates the whole user, and an old name must not keep a session alive.
                await accounts.SetSecurityStampAsync(account, Guid.NewGuid().ToString("n"), cancellationToken);
                var result = await accounts.UpdateAsync(account, cancellationToken);
                if (result.Succeeded) return IdentitySeedCoordinator.Settled;
                if (result.Errors.Any(error => error.Code == nameof(IdentityErrorDescriber.ConcurrencyFailure))) return IdentitySeedCoordinator.Attempt<bool>.Retry;
                throw new InvalidOperationException($"The sessions of a user with role '{role.Name}' could not be ended: {string.Join("; ", result.Errors.Select(error => error.Code))}");
            }, cancellationToken);
            await coordinator.ConvergeAsync("the end of a user's tokens", () => RevokeTokensAsync(TokenSubject.ForUser(role.TenantId, user.Id), cancellationToken), cancellationToken);
        }

        bool Has(IEnumerable<string>? roleIds) => roleIds?.Contains(role.Id, StringComparer.OrdinalIgnoreCase) == true;
    }

    private async Task<IdentitySeedCoordinator.Attempt<bool>> RevokeTokensAsync(TokenSubject subject, CancellationToken cancellationToken)
    {
        // The token store of a scope keeps what it read, so each attempt needs its own.
        await using var scope = scopes.CreateAsyncScope();
        try
        {
            if (scope.ServiceProvider.GetService<ITokenService>() is { } tokens) await tokens.RevokeSubjectAsync(subject, cancellationToken);
            return IdentitySeedCoordinator.Settled;
        }
        catch (InvalidOperationException exception)
        {
            // Another node that starts, or a refresh, changed one of these tokens first.
            throw new IdentityRevisionConflictException(exception.Message);
        }
    }

    private static async IAsyncEnumerable<T> AllAsync<T>(Func<IamPageRequest, CancellationToken, ValueTask<IamPage<T>>> read,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        for (var skip = 0; ; skip += IamPageRequest.MaximumTake)
        {
            var page = await read(new(skip, IamPageRequest.MaximumTake), cancellationToken);
            foreach (var item in page.Items) yield return item;
            if (page.Items.Count < IamPageRequest.MaximumTake) yield break;
        }
    }
}
