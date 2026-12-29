using Elsa.Activities;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa3.Mapping.Tests.Support;

/// <summary>Installs the Elsa 4 test activities that declare the Elsa 3 types they replace.</summary>
internal static class ReplacingTestActivities
{
    public static void Register(IServiceCollection services) => services
        .AddActivity<SendInvoiceActivity>()
        .AddActivity<FirstSharedClaimActivity>()
        .AddActivity<SecondSharedClaimActivity>()
        .AddActivity<WriteLineClaimActivity>()
        .AddActivity<PossibleBreakAliasActivity>()
        .AddActivity<RetryOrderActivity>()
        .AddActivity<LookupRecordsActivity>()
        .AddActivity<RecordReceivedActivity>()
        .AddActivity<JsonOrderImportActivity>();
}

public abstract class ReplacingTestActivity : Activity<ActivityUnit>
{
    protected override ValueTask<ActivityTransition> ExecuteAsync(ActivityExecutionContext context) =>
        ValueTask.FromResult(Complete(ActivityUnit.Value));
}

/// <summary>A rebuilt custom activity: replaces Elsa 3 <c>Acme.SendInvoice</c>.</summary>
[Activity($"Tests.{nameof(SendInvoiceActivity)}"), Version("1.0.0")]
[ReplacesActivityType("Acme.SendInvoice")]
public sealed class SendInvoiceActivity : ReplacingTestActivity
{
    [ActivityInput]
    public string? Customer { get; set; }

    [ActivityInput]
    public decimal Amount { get; set; }
}

/// <summary>One of two activities claiming the same Elsa 3 type.</summary>
[Activity($"Tests.{nameof(FirstSharedClaimActivity)}"), Version("1.0.0")]
[ReplacesActivityType("Acme.Shared")]
public sealed class FirstSharedClaimActivity : ReplacingTestActivity;

/// <summary>The other activity claiming the same Elsa 3 type.</summary>
[Activity($"Tests.{nameof(SecondSharedClaimActivity)}"), Version("1.0.0")]
[ReplacesActivityType("Acme.Shared")]
public sealed class SecondSharedClaimActivity : ReplacingTestActivity;

/// <summary>Claims a built-in Elsa 3 type, which the built-in map keeps.</summary>
[Activity($"Tests.{nameof(WriteLineClaimActivity)}"), Version("1.0.0")]
[ReplacesActivityType("Elsa.WriteLine")]
public sealed class WriteLineClaimActivity : ReplacingTestActivity;

/// <summary>A custom alias whose declared boundary includes native Break and cannot be proved safe.</summary>
[Activity($"Tests.{nameof(PossibleBreakAliasActivity)}"), Version("1.0.0")]
[ReplacesActivityType("Acme.PossibleBreak")]
[ActivityOutcome("Done"), ActivityOutcome("Break")]
public sealed class PossibleBreakAliasActivity : ReplacingTestActivity;

/// <summary>A rebuilt custom activity whose input declares a default: replaces Elsa 3 <c>Acme.RetryOrder</c> (#3293).</summary>
[Activity($"Tests.{nameof(RetryOrderActivity)}"), Version("1.0.0")]
[ReplacesActivityType("Acme.RetryOrder")]
public sealed class RetryOrderActivity : ReplacingTestActivity
{
    [ActivityInput(DefaultValue = "3", DefaultSyntax = "Literal")]
    public int Retries { get; set; } = 3;

    [ActivityInput]
    public string? Note { get; set; }
}

/// <summary>A ported custom non-trigger: replaces Elsa 3 <c>Acme.LookupRecords</c> (#6312).</summary>
[Activity($"Tests.{nameof(LookupRecordsActivity)}"), Version("1.0.0")]
[ReplacesActivityType("Acme.LookupRecords")]
public sealed class LookupRecordsActivity : ReplacingTestActivity;

/// <summary>A ported custom trigger: replaces Elsa 3 <c>Acme.RecordReceived</c> (#6312).</summary>
[Activity($"Tests.{nameof(RecordReceivedActivity)}"), Version("1.0.0")]
[TriggerActivity]
[ReplacesActivityType("Acme.RecordReceived")]
public sealed class RecordReceivedActivity : ReplacingTestActivity;
