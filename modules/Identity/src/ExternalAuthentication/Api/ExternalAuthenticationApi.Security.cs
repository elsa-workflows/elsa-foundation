using Elsa.Foundation.Identity.Core.Authentication;
using Elsa.Foundation.Identity.Core.Security;
using Elsa.Foundation.Identity.ExternalAuthentication.Core;
using Elsa.Foundation.Identity.Security;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Elsa.Foundation.Identity.ExternalAuthentication.Api;

public static partial class ExternalAuthenticationApi
{
    private static Task SecurityNotification(HttpContext context, string action, AuditEventOutcome outcome, string target, string result, string? sessionId = null,
        AuditEventCategory category = AuditEventCategory.CredentialLifecycle, string? actor = null, IReadOnlyCollection<string>? sessionRoles = null)
    {
        context.Items[typeof(AuditEvent)] = true;
        actor ??= context.RequestServices.GetRequiredService<ITokenSubjectResolver>().TryResolve(context.User, out var subject)
            ? subject.UserId ?? "external" : "anonymous";
        var detail = new Dictionary<string, string> { ["Result"] = result };
        if (sessionId is not null) detail["SessionId"] = sessionId;
        if (sessionRoles is { Count: > 0 }) detail["SessionRoles"] = string.Join(",", sessionRoles);
        if (Route(context, "key") is { Length: > 0 } connection) detail["Provider"] = connection;
        return context.RequestServices.GetRequiredService<AuditEventPublisher>()
            .PublishAsync(category, action, outcome, actor, target, Tenant(context), detail);
    }

    private static string Tenant(HttpContext context) =>
        context.RequestServices.GetRequiredService<IOptions<ExternalAuthenticationOptions>>().Value.TenantId;
}
