using Elsa.Activities.Primitives;
using Elsa.Activities.Runtime.Core.Models;
using Microsoft.Extensions.DependencyInjection;
using Native = Kernel.Native;

namespace Elsa.Workflows.Runtime.KernelHost.Tests;

internal static partial class Compiled
{
    internal static readonly ServiceProvider PrimitiveServices = new ServiceCollection().BuildServiceProvider();

    internal static readonly IReadOnlyDictionary<string, Elsa.Activities.ActivityRegistration> PrimitiveRegistrations = ReadPrimitiveRegistrations();

    private static IReadOnlyDictionary<string, Elsa.Activities.ActivityRegistration> ReadPrimitiveRegistrations()
    {
        var declarations = new ServiceCollection();
        new ActivitiesPrimitivesFeature().ConfigureServices(declarations);
        using var provider = declarations.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var installed = scope.ServiceProvider.GetServices<Elsa.Activities.ActivityRegistration>();
        var legacy = new LegacyActivitySource(scope.ServiceProvider.GetServices<RuntimeActivityRegistration>()
            .Where(item => item.ActivityType == typeof(Elsa.Activities.Primitives.Activities.Fault)), PrimitiveServices);
        return installed.Concat(legacy.Activities())
            .Where(item => item.Descriptor.Type is Types.WriteLine or Types.WriteLines or Types.Fault or Types.Inline or Types.Break)
            .ToDictionary(item => item.Descriptor.Type, StringComparer.Ordinal);
    }
}

internal sealed class FixtureNativeOptions : Native.NativeExecutionOptions
{
    private static readonly RegisteredLeafInvocation PrimitiveRunner = new();
    private Func<Native.NativeHostedCall, CancellationToken, ValueTask<Native.Transition>>? _other;

    public FixtureNativeOptions()
    {
        base.RunRegisteredLeaf = InvokeAsync;
        ReadBackgroundTimeout = Native.TestWf.ReadTimeout;
    }

    internal new Func<Native.NativeHostedCall, CancellationToken, ValueTask<Native.Transition>>? RunRegisteredLeaf
    {
        init => _other = value;
    }

    private ValueTask<Native.Transition> InvokeAsync(Native.NativeHostedCall call, CancellationToken cancellationToken)
    {
        if (Compiled.PrimitiveRegistrations.TryGetValue(call.Activity, out var primitive))
        {
            if (ConsoleOutput is not null && call.Activity is Compiled.Types.WriteLine or Compiled.Types.WriteLines)
            {
                // These standalone tests own a writer. Keep their output isolated without redirecting the process console.
                Native.ILeaf leaf = call.Activity == Compiled.Types.WriteLine
                    ? new Native.WriteLine { Text = Native.Values.To<string>(call.Inputs["text"]) }
                    : new Native.WriteLines { Lines = call.Inputs["Lines"] };
                var context = new Native.ActivityContext(new(call.Instance), call.Frame, call.Node, call.Attempt,
                    cancellationToken, call.IterationPath, call.EffectKey) { ConsoleOutput = ConsoleOutput };
                return leaf.ExecuteAsync(context);
            }

            return PrimitiveRunner.RunInScopeAsync(Compiled.PrimitiveServices.CreateAsyncScope(),
                call with { CreateActivity = call.CreateActivity ?? primitive.Create }, cancellationToken, appliesConnections: false);
        }

        return _other?.Invoke(call, cancellationToken) ??
            ValueTask.FromResult(new Native.Transition(Native.TransitionKind.Fault,
                Fault: new Native.ActivityFault("hosted.unavailable", $"This host runs no installed .NET activities, so '{call.Activity}' cannot run.")));
    }
}
