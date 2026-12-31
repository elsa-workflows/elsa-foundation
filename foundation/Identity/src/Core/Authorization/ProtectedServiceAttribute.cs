using System;

namespace Elsa.Foundation.Identity.Core.Authorization;

/// <summary>
/// Declare the implementation contract and policy for a protected service.
/// The generator runs only when building Elsa's own source. Referencing the package alone generates no authorization checks.
/// </summary>
[AttributeUsage(AttributeTargets.Interface, Inherited = false)]
public sealed class ProtectedServiceAttribute(Type implementation, Type policy) : Attribute
{
    public Type Implementation { get; } = implementation;
    public Type Policy { get; } = policy;
}

[AttributeUsage(AttributeTargets.Method, Inherited = false)]
public sealed class RequiresPermissionAttribute(string permission) : Attribute
{
    public string Permission { get; } = permission;
}

[AttributeUsage(AttributeTargets.Method, Inherited = false)]
public sealed class AllowAnonymousOperationAttribute : Attribute;

[AttributeUsage(AttributeTargets.Method, Inherited = false)]
public sealed class GenerateTryAttribute : Attribute;
