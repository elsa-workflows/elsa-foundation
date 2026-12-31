using System;

namespace Elsa.Foundation.Identity.Core.Authorization;

/// <summary>Declare the implementation contract and the policy used by the generated service.</summary>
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
