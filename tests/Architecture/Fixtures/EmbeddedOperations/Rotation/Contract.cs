using System;
using System.Threading;
using System.Threading.Tasks;
using Elsa.Architecture.Tests;

namespace Rotation;

[AttributeUsage(AttributeTargets.Method)]
internal sealed class RequirePermissionAttribute(string permission) : Attribute
{
    public string Permission { get; } = permission;
}

[AttributeUsage(AttributeTargets.Method)]
internal sealed class AllowAnonymousAttribute : Attribute;

[AttributeUsage(AttributeTargets.Interface)]
internal sealed class GenerateTryAttribute : Attribute;

[GenerateTry]
public partial interface ISecretAdministration
{
    [RequirePermission("secrets.rotate")]
    Task<string> RotateAsync(RotationInput input, CancellationToken cancellationToken);
}
