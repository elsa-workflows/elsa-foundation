using System.Security.Claims;
using Elsa.Foundation.Identity;
using Elsa.Foundation.Identity.Authorization;
using Elsa.Foundation.Identity.Core.Authorization;
using Elsa.Foundation.Identity.Core.Iam;
using Elsa.Foundation.Identity.Core.Ownership;
using Elsa.Workflows.Runtime.Api.Services;
using Elsa.Workflows.Runtime.Api.UserTasks;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Core.UserTasks;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;
using Xunit;

namespace Elsa.Workflows.Runtime.Api.Tests;

public sealed class SessionRoleAuthorizationTests
{
    /// <summary>Otherwise someone whose role comes from the identity provider sees a run, but not its history.</summary>
    [Fact]
    public async Task History_checks_the_stored_user_together_with_the_roles_of_the_session()
    {
        var history = new RuntimeHistoryOccurrenceAuthorization(Request("investigator"), Validator(), new Everything(), new InvestigatorsOnly());
        var run = new WorkflowExecutionState("run", new("artifact", "definition", "version", "1", "hash"), WorkflowExecutionStatus.Completed, null,
            DateTimeOffset.UnixEpoch, null, null, null, null, null, "default", new Dictionary<string, string>());

        Assert.NotNull(await history.BindAsync(run, "request", default));
    }

    [Fact]
    public async Task User_tasks_count_a_role_of_the_session_as_a_group_and_for_every_permission()
    {
        var task = new UserTaskRecord("task", "default", "run", "invocation", "node", "key", "Approve", null, null, "investigator", null,
            [], [], null, default, UserTaskStatus.Open, 1, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, []);
        var access = Access("investigator");

        var actor = await access.GetActorAsync();
        Assert.Equal("investigator", Assert.Single(actor.GroupIds));
        Assert.True(actor.CanRead);
        await access.AuthorizeAsync(task, "act");

        // A role that no longer exists is not a group.
        Assert.Empty((await Access("deleted").GetActorAsync()).GroupIds);
    }

    private static TaskRequestAccess Access(string sessionRole)
    {
        var directory = new Directory();
        return new(Request(sessionRole), Validator(), directory, directory, directory, new InvestigatorsOnly());
    }

    private static HttpContextAccessor Request(string sessionRole) => new()
    {
        HttpContext = new DefaultHttpContext
        {
            User = new(new ClaimsIdentity(
            [
                new(IdentityClaimTypes.Normalized, "v1"), new(IdentityClaimTypes.TenantId, "default"),
                new(IdentityClaimTypes.UserId, "ada"), new(IdentityClaimTypes.SessionRole, sessionRole)
            ], "trusted"))
        }
    };

    private static NormalizedPrincipalValidator Validator() =>
        new(Options.Create(new FoundationIdentityOptions { NormalizedAuthenticationTypes = new HashSet<string> { "trusted" } }));

    /// <summary>One active user without saved roles, and one role.</summary>
    private sealed class Directory : IUserStore, IRoleStore, ITenantMembershipStore
    {
        ValueTask<UserRecord?> IUserStore.FindAsync(string tenantId, string userId, CancellationToken cancellationToken) =>
            ValueTask.FromResult<UserRecord?>(new(userId, tenantId, userId, null, userId, UserStatus.Active, ResourceOwnership.Foundation, new HashSet<string>(), new HashSet<string>()));
        ValueTask<RoleRecord?> IRoleStore.FindAsync(string tenantId, string roleId, CancellationToken cancellationToken) =>
            ValueTask.FromResult(roleId == "investigator" ? new RoleRecord(roleId, tenantId, "Investigator", null, new HashSet<string>(), false) : null);
        ValueTask<TenantMembershipRecord?> ITenantMembershipStore.FindAsync(string tenantId, string userId, CancellationToken cancellationToken) =>
            ValueTask.FromResult<TenantMembershipRecord?>(null);
        public ValueTask<UserRecord?> FindByEmailAsync(string tenantId, string email, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public ValueTask<IReadOnlyList<RoleRecord>> ListAsync(string tenantId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public ValueTask SaveAsync(UserRecord user, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public ValueTask SaveAsync(RoleRecord role, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public ValueTask SaveAsync(TenantMembershipRecord membership, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public ValueTask<bool> SetStatusAsync(string tenantId, string userId, UserStatus status, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public ValueTask<bool> DeleteAsync(string tenantId, string userId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private sealed class InvestigatorsOnly : ICurrentSubjectPermissionAuthorizer
    {
        public ValueTask<CurrentSubjectPermissionResult> AuthorizeAsync(CurrentSubjectPermissionRequest request, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(request.SessionRoleIds.Contains("investigator") ? CurrentSubjectPermissionResult.Granted : CurrentSubjectPermissionResult.Denied("no role"));
    }

    private sealed class Everything : IPermissionAuthorizationService
    {
        public ValueTask<PermissionEvaluationResult> AuthorizeAsync(PermissionEvaluationContext context, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(PermissionEvaluationResult.Success);
    }
}
