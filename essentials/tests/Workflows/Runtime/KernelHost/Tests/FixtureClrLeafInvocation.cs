using Elsa.Activities.Runtime.Core.Contracts;
using Elsa.Serialization.Core;
using Microsoft.Extensions.DependencyInjection;
using Declared = Elsa.Activities;
using Native = Kernel.Native;

namespace Elsa.Workflows.Runtime.KernelHost.Tests;

// Older simulator fixtures work with CLR aliases. Give their calls explicit factories before invoking the installed runner.
internal sealed class FixtureClrLeafInvocation(IWellKnownTypeRegistry types)
{
    private readonly RegisteredLeafInvocation _runner = new();

    internal string? Refusal(string alias) =>
        Resolve(alias) is { } type ? RegisteredLeafInvocation.Refusal(type)
            : $"{alias} is an activity this host does not know. Remove the node, or replace it with an activity this host runs.";

    internal ValueTask<Native.Transition> RunAsync(IServiceProvider services, Native.NativeHostedCall call,
        CancellationToken cancellationToken, bool appliesConnections = true, string? secretTenant = null)
    {
        if (Bind(ref call) is { } refusal) return ValueTask.FromResult(refusal);
        return _runner.RunAsync(services, call, cancellationToken, appliesConnections, secretTenant);
    }

    internal async ValueTask<Native.Transition> RunInScopeAsync(AsyncServiceScope scope, Native.NativeHostedCall call,
        CancellationToken cancellationToken, bool appliesConnections = true, string? secretTenant = null)
    {
        if (Bind(ref call) is not { } refusal)
            return await _runner.RunInScopeAsync(scope, call, cancellationToken, appliesConnections, secretTenant);
        await scope.DisposeAsync();
        return refusal;
    }

    private Native.Transition? Bind(ref Native.NativeHostedCall call)
    {
        if (call.ActivationRegistration is not null || call.CreateActivity is not null || call.PinnedVersion is not null) return null;
        if (Refusal(call.Activity) is { } reason)
            return new(Native.TransitionKind.Fault, Fault: new Native.ActivityFault("hosted.unavailable", reason));

        var type = Resolve(call.Activity)!;
        call = call with
        {
            CreateActivity = services => ActivatorUtilities.CreateInstance(services, type) switch
            {
                Declared.IActivityImplementation activity => activity,
                IActivity legacy => new LegacyActivitySource.LegacyImplementation(legacy),
                _ => throw new InvalidOperationException($"'{type.Name}' did not create an activity.")
            }
        };
        return null;
    }

    private Type? Resolve(string alias) => types.TryGetTypeOrDefault(alias, out var type) &&
        (typeof(IActivity).IsAssignableFrom(type) || typeof(Declared.IActivityImplementation).IsAssignableFrom(type)) &&
        type is { IsAbstract: false, IsInterface: false } ? type : null;
}
