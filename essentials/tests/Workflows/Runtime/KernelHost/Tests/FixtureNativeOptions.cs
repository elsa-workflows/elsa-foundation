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
        var primitives = new LegacyActivitySource(declarations.Select(item => item.ImplementationInstance).OfType<RuntimeActivityRegistration>()
            .Where(item => !item.UseNativeTwin && item.ActivityType.Name is "WriteLine" or "WriteLines" or "Fault" or "Inline" or "Break"), PrimitiveServices);
        return primitives.Activities().ToDictionary(item => item.Descriptor.Type, StringComparer.Ordinal);
    }
}

internal sealed class FixtureNativeOptions : Native.NativeExecutionOptions
{
    private static readonly RegisteredLeafInvocation PrimitiveRunner = new(null);
    private Func<Native.NativeHostedCall, CancellationToken, ValueTask<Native.Transition>>? _other;

    public FixtureNativeOptions() => base.RunRegisteredLeaf = InvokeAsync;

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
