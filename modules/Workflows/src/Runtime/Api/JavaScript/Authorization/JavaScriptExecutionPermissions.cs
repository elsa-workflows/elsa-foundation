using Elsa.Foundation.Identity.Core.Authorization;

namespace Elsa.Workflows.Runtime.Api.JavaScript.Authorization;

internal static class JavaScriptExecutionPermissions
{
    public const string Execute = "workflows/runtime/javascript:execute";
}

internal sealed class JavaScriptExecutionPermissionContributor : IPermissionContributor
{
    public string OwnerId => JavaScriptExecutionApi.OwnerId;

    public IEnumerable<Permission> Contribute() =>
    [
        new(JavaScriptExecutionPermissions.Execute, "Execute JavaScript", "Workflows", "Execute JavaScript through the runtime API.")
    ];
}
