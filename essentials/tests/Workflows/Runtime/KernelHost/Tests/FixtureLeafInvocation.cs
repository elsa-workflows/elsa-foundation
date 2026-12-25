using Elsa.Serialization.Core;
using Microsoft.Extensions.DependencyInjection;
using Declared = Elsa.Activities;
using Native = Kernel.Native;

namespace Elsa.Workflows.Runtime.KernelHost.Tests;

// Simulator fixtures name an activity class by its key. Give their calls a factory before invoking the installed runner.
internal sealed class FixtureLeafInvocation(IWellKnownTypeRegistry types)
{
    private readonly RegisteredLeafInvocation _runner = new();

    internal string? Refusal(string key) => types.TryGetTypeOrDefault(key, out _) ? null
        : $"{key} is an activity this host does not know. Remove the node, or replace it with an activity this host runs.";

    internal ValueTask<Native.Transition> RunAsync(IServiceProvider services, Native.NativeHostedCall call,
        CancellationToken cancellationToken, bool appliesConnections = true, string? secretTenant = null) =>
        _runner.RunAsync(services, Bind(call), cancellationToken, appliesConnections, secretTenant);

    internal ValueTask<Native.Transition> RunInScopeAsync(AsyncServiceScope scope, Native.NativeHostedCall call,
        CancellationToken cancellationToken, bool appliesConnections = true, string? secretTenant = null) =>
        _runner.RunInScopeAsync(scope, Bind(call), cancellationToken, appliesConnections, secretTenant);

    private Native.NativeHostedCall Bind(Native.NativeHostedCall call) =>
        call.ActivationRegistration is null && call.CreateActivity is null && call.PinnedVersion is null && types.TryGetTypeOrDefault(call.Activity, out var type)
            ? call with { CreateActivity = services => (Declared.IActivityImplementation)ActivatorUtilities.CreateInstance(services, type) }
            : call;
}
