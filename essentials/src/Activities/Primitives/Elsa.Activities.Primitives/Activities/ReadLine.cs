extern alias ActivityContracts;

using Elsa.Activities.Runtime.Core.Attributes;
using Elsa.Activities.Runtime.Core.Models;
using Elsa.Primitives.Models;
using Contracts = ActivityContracts::Elsa.Activities;

namespace Elsa.Activities.Primitives.Activities;

/// <summary>
/// Reads a single line of text from the console and surfaces it as the activity result.
/// The read counterpart of <see cref="WriteLine"/>: it pulls one line from
/// <see cref="Console.ReadLine"/> and returns one atomic <see cref="ReadLineResult"/> so downstream
/// activities can bind to its stable <c>Result</c> projection.
/// </summary>
/// <remarks>
/// CAVEAT — server-side semantics: a true interactive read isn't meaningful when the workflow runs
/// headless (there is no attached console). This activity mirrors the simplest sensible behavior:
/// <see cref="Console.ReadLine"/> returns <c>null</c> on a closed/redirected stdin, which is surfaced as
/// a <c>null</c> result rather than blocking. Hosts that need genuine interactive input should suspend
/// on a bookmark instead; that durable-input pattern is out of scope for this leaf parity port.
/// </remarks>
[Activity(ActivityType, Icon = Icon)]
public sealed class ReadLine : Activity<ReadLineResult>
{
    private const string ActivityType = "Elsa.ReadLine";
    private const string Icon = "TextCursorInput";
    private const string KernelRefusal = "This host has no interactive console for Read Line. Choose an input or a form instead.";

    internal static Contracts.ActivityRegistration Register()
    {
        var type = typeof(ReadLine);
        var text = TypeReferenceFactory.FromClrType(typeof(string), TypeAliasConvention.CanonicalAlias);
        var result = TypeReferenceFactory.FromClrType(typeof(ReadLineResult), TypeAliasConvention.CanonicalAlias);
        var output = new Contracts.ActivityOutputDescriptor("Result", text.Alias, "line", IsRequired: false)
        {
            CollectionKind = text.CollectionKind.ToString(),
            DisplayName = nameof(ReadLineResult.Line),
            IsNullable = true
        };
        var descriptor = new Contracts.ActivityDescriptor(ActivityType, ActivityTypeMetadata.GetRegisteredVersion(type),
            Contracts.ActivityKind.Leaf, [], [output], [], [], Structure: null, IsTrigger: false,
            Contracts.SideEffectProfile.External, EffectFree: false, WaitsOnTimerOnly: false, Background: null,
            new Contracts.ActivityPresentation(nameof(ReadLine), Icon: Icon))
        {
            Result = new Contracts.ActivityResultDescriptor(result.Alias, result.CollectionKind.ToString())
        };
        return new(type, descriptor, static _ => throw new InvalidOperationException(KernelRefusal), unavailable: KernelRefusal);
    }

    protected override ValueTask<ActivityTransition<ReadLineResult>> ExecuteAsync(ActivityExecutionContext context) =>
        ValueTask.FromResult(ActivityTransition.Complete(new ReadLineResult(Console.ReadLine())));
}

/// <summary>The atomic result of reading one line from standard input.</summary>
public sealed record ReadLineResult
{
    public ReadLineResult(string? line) => Line = line;

    /// <summary>The line read, or <c>null</c> when standard input is exhausted.</summary>
    [Output(Key = "Result", Path = "line", IsRequired = false)]
    public string? Line { get; }
}
