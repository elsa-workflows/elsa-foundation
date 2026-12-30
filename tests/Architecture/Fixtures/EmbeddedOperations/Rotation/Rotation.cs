using System;
using System.Threading;
using System.Threading.Tasks;
using Elsa.Architecture.Tests;

namespace Rotation;

internal sealed class RotationPolicy(RotationProbe probe)
{
    internal RotationGrant Check(string permission, RotationInput input)
    {
        probe.Checks++;
        if (probe.Subject is null)
            return RotationGrant.Unauthenticated;
        if (probe.Permission != permission)
            return RotationGrant.Denied;
        if (!probe.Owns(input.Id))
            throw new RotationNotFoundException();
        return RotationGrant.Granted;
    }
}

internal interface IRotationImplementation
{
    Task<string> RotateAsync(RotationInput input, CancellationToken cancellationToken);
}

internal sealed class DefaultRotation(RotationProbe probe) : IRotationImplementation
{
    public Task<string> RotateAsync(RotationInput input, CancellationToken cancellationToken) =>
        probe.WriteAsync("default", input, cancellationToken);
}

internal sealed class ReplacementRotation(RotationProbe probe) : IRotationImplementation
{
    public Task<string> RotateAsync(RotationInput input, CancellationToken cancellationToken) =>
        probe.WriteAsync("replacement", input, cancellationToken);
}
