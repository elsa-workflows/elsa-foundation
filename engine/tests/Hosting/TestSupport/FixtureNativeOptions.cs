using Elsa.Workflows.Engine.Serving;
using Elsa.Primitives.Models;
using Microsoft.Extensions.DependencyInjection;
using Native = Elsa.Workflows.Engine.Model;

namespace Elsa.Workflows.Engine.Hosting.TestSupport;

public sealed class FixtureNativeOptions : Native.NativeExecutionOptions
{
    private static readonly RegisteredLeafInvocation Runner = new();
    private Func<Native.NativeHostedCall, CancellationToken, ValueTask<Native.Transition>>? _other;

    public FixtureNativeOptions()
    {
        base.RunRegisteredLeaf = InvokeAsync;
        ReadBackgroundTimeout = value => BoundedTimeout.TryParse(value, BoundedTimeout.OneDay, out var timeout) ? timeout : null;
        HostedComposites = new InstalledComposites(Compiled.InstalledServices().GetRequiredService<IServiceScopeFactory>());
    }

    /// <summary>Receives the console lines of a run, so tests that run at the same time do not share the process console.</summary>
    public TextWriter? ConsoleOutput { get; init; }

    /// <summary>
    /// Runs the activities a test registers itself, and those that take a test's own script engine, HTTP client or logger.
    /// Every other shipped activity runs from the installed modules, whatever this is.
    /// </summary>
    public new Func<Native.NativeHostedCall, CancellationToken, ValueTask<Native.Transition>>? RunRegisteredLeaf
    {
        init => _other = value;
    }

    // A test that observes one of these gives it a script engine, HTTP client or logger of its own.
    private static bool TakesTestServices(string activity) =>
        activity is Compiled.Types.RunJavaScript or Compiled.Types.SendHttpRequest or "Elsa.Log";

    private ValueTask<Native.Transition> InvokeAsync(Native.NativeHostedCall call, CancellationToken cancellationToken)
    {
        if (ConsoleOutput is not null && call.Activity is Compiled.Types.WriteLine)
        {
            ConsoleOutput.WriteLine(Native.Values.To<string>(call.Inputs["text"]));
            return ValueTask.FromResult(new Native.Transition(Native.TransitionKind.Complete));
        }

        return _other is not null && (TakesTestServices(call.Activity) || !Compiled.IsInstalled(call.Activity))
            ? _other(call, cancellationToken)
            : Runner.RunInScopeAsync(Compiled.InstalledServices().GetRequiredService<IServiceScopeFactory>().CreateAsyncScope(),
                call, cancellationToken, appliesConnections: false);
    }
}
