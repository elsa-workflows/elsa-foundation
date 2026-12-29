using Elsa.Workflows.Engine.Serving;
using Elsa.Serialization.Core;
using Microsoft.Extensions.DependencyInjection;
using Declared = Elsa.Activities;
using Native = Elsa.Workflows.Engine.Model;

namespace Elsa.Workflows.Engine.Hosting.Tests;

// These tests name an activity class by its key. Give their calls a registration before invoking the installed runner.
internal sealed class FixtureLeafInvocation(IWellKnownTypeRegistry types)
{
    private readonly RegisteredLeafInvocation _runner = new();

    internal ValueTask<Native.Transition> RunAsync(IServiceProvider services, Native.NativeHostedCall call,
        CancellationToken cancellationToken, bool appliesConnections = true, string? secretTenant = null) =>
        _runner.RunAsync(services, Bind(call), cancellationToken, appliesConnections, secretTenant);

    internal ValueTask<Native.Transition> RunInScopeAsync(AsyncServiceScope scope, Native.NativeHostedCall call,
        CancellationToken cancellationToken, bool appliesConnections = true, string? secretTenant = null) =>
        _runner.RunInScopeAsync(scope, Bind(call), cancellationToken, appliesConnections, secretTenant);

    private Native.NativeHostedCall Bind(Native.NativeHostedCall call) =>
        call.ActivationRegistration is null && types.TryGetTypeOrDefault(call.Activity, out var type)
            ? call with { ActivationRegistration = Registration(call.Activity, type, services => (Declared.IActivityImplementation)ActivatorUtilities.CreateInstance(services, type)) }
            : call;

    /// <summary>A registration of a leaf for a call that no mapped workflow made, so its descriptor declares nothing.</summary>
    internal static Declared.ActivityRegistration Registration(string key, Type type, Func<IServiceProvider, Declared.IActivityImplementation> create) =>
        new(type, new(key, "1.0.0", Declared.ActivityKind.Leaf, [], [], ["Done"], [], null, false,
            Declared.SideEffectProfile.External, false, false, null, new(key)), create);
}
