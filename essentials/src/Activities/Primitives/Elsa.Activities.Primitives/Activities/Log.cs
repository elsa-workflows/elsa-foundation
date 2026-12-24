extern alias ActivityContracts;

using System.Text.Json;
using Elsa.Activities.Runtime.Core;
using Elsa.Activities.Runtime.Core.Attributes;
using Elsa.Activities.Runtime.Core.Models;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Registered = ActivityContracts::Elsa.Activities;

namespace Elsa.Activities.Primitives.Activities;

/// <summary>
/// Writes one entry to the host's logging: a level, a category, a message template with its values, and a scope of
/// attributes (spec 1254). The destination is the host's concern: an operator routes a category in the host's logging
/// configuration.
/// </summary>
/// <remarks>
/// <para>
/// The inputs mirror Elsa 3's <c>Elsa.Log</c> (the <c>Elsa.Logging</c> module) so a ported step converts. Elsa 3's named
/// sinks have no counterpart: there is no sinks input.
/// </para>
/// <para>
/// A step never fails because writing fails (FR-008): Elsa 3 queued the entry and a worker wrote it, so a failing
/// destination could not fail a workflow there either.
/// </para>
/// </remarks>
// Not BackgroundExecutionSafe and no side-effect profile (spec 1254 FR-011): the entry leaves the workflow, so the
// fail-safe defaults apply. A crash before the next commit runs the step again and writes the entry twice.
// The message, values, attributes and category are written out of the workflow, so a secret binding is refused there.
[RefusesSecretBinding("message", SecretBindingRefusalReason.EchoedToOutput)]
[RefusesSecretBinding("arguments", SecretBindingRefusalReason.EchoedToOutput)]
[RefusesSecretBinding("attributes", SecretBindingRefusalReason.EchoedToOutput)]
[RefusesSecretBinding("category", SecretBindingRefusalReason.EchoedToOutput)]
[Activity("Elsa.Log", Icon = "ScrollText")]
[ActivityOutcome("Done")]
public sealed class Log(ILoggerFactory? loggerFactory = null) : Activity<ActivityUnit>, Registered.IActivity
{
    // A host that registers no logging has no destination: the step then writes nothing and completes.
    private readonly ILoggerFactory _loggerFactory = loggerFactory ?? NullLoggerFactory.Instance;

    /// <summary>The logger category used when <see cref="Category"/> is unset or blank.</summary>
    public const string DefaultCategory = "Process";

    /// <summary>The scope key that holds the workflow execution's id on every entry.</summary>
    public const string WorkflowInstanceIdAttribute = "WorkflowInstanceId";

    /// <summary>The message. With <see cref="Arguments"/> it is a template whose placeholders (<c>{OrderId}</c>) take their values.</summary>
    [ActivityInput(Key = "message", Description = "The message to write. With arguments, placeholders such as {OrderId} take their values.", Order = 0)]
    [Registered.ActivityInput(Key = "message")]
    public string? Message { get; set; }

    /// <summary>The entry's level. Defaults to Information.</summary>
    [ActivityInput(Key = "level", Description = "The level of the entry.", Order = 10, UIHint = ActivityInputUIHints.Dropdown, DefaultValue = "Information")]
    [Registered.ActivityInput(Key = "level")]
    [ActivityInputOption("Trace", LogLevel.Trace)]
    [ActivityInputOption("Debug", LogLevel.Debug)]
    [ActivityInputOption("Information", LogLevel.Information)]
    [ActivityInputOption("Warning", LogLevel.Warning)]
    [ActivityInputOption("Error", LogLevel.Error)]
    [ActivityInputOption("Critical", LogLevel.Critical)]
    public LogLevel Level { get; set; } = LogLevel.Information;

    /// <summary>The logger category, which the host's logging configuration routes and filters on. Defaults to <see cref="DefaultCategory"/>.</summary>
    [ActivityInput(Key = "category", Description = "The logger category. The host's logging configuration routes and filters on it.", Order = 20, DefaultValue = DefaultCategory)]
    [Registered.ActivityInput(Key = "category")]
    public string? Category { get; set; }

    /// <summary>The values for the message's placeholders: a list fills them by position, an object by name.</summary>
    [ActivityInput(Key = "arguments", Description = "Values for the placeholders in the message: a list fills them by position, an object by name.", Order = 30)]
    [Registered.ActivityInput(Key = "arguments")]
    public JsonElement? Arguments { get; set; }

    /// <summary>Key/value pairs written with the entry as a logging scope.</summary>
    [ActivityInput(Key = "attributes", Description = "Key/value pairs written with the entry.", Order = 40)]
    [Registered.ActivityInput(Key = "attributes")]
    public IReadOnlyDictionary<string, JsonElement>? Attributes { get; set; }

    /// <summary>Writes the entry and completes with <c>Done</c>, also when writing fails.</summary>
    protected override ValueTask<ActivityTransition<ActivityUnit>> ExecuteAsync(ActivityExecutionContext context)
    {
        WriteEntry(context.WorkflowExecutionId);
        return ValueTask.FromResult(ActivityTransition.Complete(ActivityUnit.Value));
    }

    ValueTask<Registered.ActivityTransition> Registered.IActivity.ExecuteAsync(Registered.ActivityExecutionContext context)
    {
        WriteEntry(context.RunId);
        return ValueTask.FromResult(new Registered.ActivityTransition(Registered.ActivityTransitionKind.Complete,
            JsonSerializer.SerializeToElement(ActivityUnit.Value)));
    }

    private void WriteEntry(string runId)
    {
        try
        {
            Write(runId);
        }
        catch (Exception failure)
        {
            Report(failure);
        }
    }

    private void Write(string runId)
    {
        var logger = _loggerFactory.CreateLogger(string.IsNullOrWhiteSpace(Category) ? DefaultCategory : Category);
        if (!logger.IsEnabled(Level))
            return;

        var message = Message ?? string.Empty;
        var scope = new Dictionary<string, object?>(StringComparer.Ordinal);
        if (Attributes is not null)
            foreach (var (key, value) in Attributes)
                scope[key] = LogTemplate.Value(value);
        scope[WorkflowInstanceIdAttribute] = runId;

        using (logger.BeginScope(scope))
#pragma warning disable CA2254 // The template is the author's message, by design.
            logger.Log(Level, message, LogTemplate.Values(message, Arguments));
#pragma warning restore CA2254
    }

    // The report names the failure's type only: the entry's own message, values and attributes stay out of it.
    private void Report(Exception failure)
    {
        try
        {
            _loggerFactory.CreateLogger<Log>().LogError("A Log step could not write its entry: {FailureType}.", failure.GetType().FullName);
        }
        catch (Exception)
        {
            // The report is best effort: a Log step never fails its workflow.
        }
    }
}
