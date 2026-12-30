using System.Reflection;
using System.Text.Json;

namespace Elsa.Persistence.EntityFrameworkCore.Migrations.Tests.StoredData;

/// <summary>
/// What the workflow engine stores for runs, schedules and messages. Its tables have no schema family that declares these
/// documents, because the columns also hold values of the workflow author, so this list is kept by hand.
/// </summary>
internal static class EngineDocuments
{
    private const string ActorStore = "Elsa.Actors.Persistence.EntityFrameworkCore.Commits.EfStore";
    private static readonly JsonSerializerOptions Keys = StoredDocument.StaticMember<JsonSerializerOptions>("DurableKeyJson.Keys");

    public static readonly IReadOnlyDictionary<string, StoredColumn> All = new Dictionary<string, StoredColumn>
    {
        ["state"] = Plain(
            ("workflow run", "NativeState"), ("detached work", "DetachedRegisteredWork+State"), ("schedule", "ScheduleActor+ScheduleState"),
            ("migration plan", "MigrationPlanModel+PlanState")),
        ["header"] = Plain(("workflow run", "WorkflowActor+WorkflowHeader"), ("schedule", "ScheduleHeader")),
        ["header of the row"] = Keyed("EfStore+RootHeader"),
        ["journal"] = Plain(
            ("activity", "NativeStructuralJournal"), ("migration plan created", "MigrationPlanJournal+Created"),
            ("migration plan selected", "MigrationPlanJournal+Selected"), ("migration plan dispatched", "MigrationPlanJournal+Dispatched"),
            ("migration plan answered", "MigrationPlanJournal+Answered"), ("migration plan closed", "MigrationPlanJournal+Closed"),
            ("migration result", "MigrationPlanResult")),
        ["jobs"] = Plain(
            ("jobs", "JobRegistry+Registry"), ("keys of jobs", typeof(string[])), ("children to end", "EfStore+RootCascadeJobs"), ("ticket", "JobTicket"), ("deadline", "JobDeadline")),
        ["children"] = Plain("CreationAddress[]"),

        ["job arguments"] = Plain(
            ("envelope", "WorkflowActor+WorkflowJobArguments"), ("background activity", "BackgroundArgs"),
            ("registered work", "RegisteredWorkRequest"), ("schedule occurrence", "ScheduleOccurrence")),
        ["job result"] = Plain(("background activity", "BackgroundResult"), ("job", "Elsa.Actors.Durable.JobFinished")),

        ["start"] = Plain(
            ("start", "Elsa.Actors.Durable.StartSpec"), ("workflow run", "NativeStart"), ("detached work", "DetachedRegisteredWorkRequest"),
            ("migration plan", "MigrationPlanStart"), ("correlated event", "CorrelatedEventStart")),
        ["start of a root"] = Keyed(("creator", "RootAdmissionWire+StoredRoot"), ("prepared", "PreparedRootStart"), ("child", "FoundationChildIssuance")),
        ["event start registration"] = Keyed("EventStartRegistration"),

        ["reply"] = Plain(("reply", "ReplyContent+WireReply"), ("item of a creation", "CreationResult")),
        ["message"] = Plain(
            ("timer", "TimerFired"), ("child finished", "Elsa.Actors.Core.ChildFinished"), ("child receipt", "ChildTerminalReceipt"),
            ("local event", "LocalKeyPublished"), ("resume", "ResumeStimulus"), ("test run event", "NativeTestRunEvent"),
            ("operator command", "OperatorCommand"), ("schedule stop", "ScheduleStop"), ("migration request", "MigrationRequest"),
            ("migration plan control", "MigrationPlanAuthority+SignedControl"), ("event match", "EventMatch"), ("park drain", "ParkDrainEnvelope")),
        ["message envelope"] = Keyed(
            ("direct", "RootAdmissionWire+StoredDirect"), ("operator", "OperatorEnvelope+Stored"), ("child notice", "EfStore+StoredChildNotice"),
            ("child finished", "FoundationChildNotice"), ("child input", "EfStore+StoredChildInput"), ("self", "EfStore+RootSelfHeader"),
            ("public event", "RootPublicEventTicket+Wire"))
    };

    /// <summary>The numbers in the integer columns of the engine's tables.</summary>
    public static readonly IReadOnlyDictionary<string, string> Numbers = new Dictionary<string, string>
    {
        ["status of a run"] = "InstanceStatus",
        ["history of a run"] = "Elsa.Actors.Durable.History",
        ["why a message is kept"] = "ParkKeepReason",
        ["status of a published event"] = "Elsa.Actors.Core.PublicationStatus",
        ["kind of a recorded value"] = "ActorRecordedValueKind",
        ["status of a recorded value"] = "ActorRecordedValueStatus"
    };

    /// <summary>The names and prefixes by which the engine recognises what it stored.</summary>
    public static readonly IReadOnlyDictionary<string, IReadOnlyList<string>> Texts = new Dictionary<string, IReadOnlyList<string>>
    {
        ["actors"] = Values("WorkflowActor.ActorType", "ScheduleActor.ActorType", "NativeExecutionModel.ModelKey", "MigrationPlanModel.ModelKey", "DetachedRegisteredWork.ModelKey"),
        ["persistence modes"] = [.. ConstantsOf("Modes")],
        ["messages"] =
        [
            .. ConstantsOf("Elsa.Actors.Durable.Kinds"), .. ConstantsOf("Elsa.Actors.Core.Kinds"), .. ConstantsOf("NativeKinds"), .. ConstantsOf("MigrationPlanControl"),
            .. Values("MigrationPlanResult.Kind", "ScheduleActor.SetKind", "ScheduleActor.FireKind", "ScheduleActor.StopKind", "ScheduleActor.RetryKind")
        ],
        ["entries of the journal"] = Values(
            "MigrationPlanJournal.CreatedKind", "MigrationPlanJournal.SelectedKind", "MigrationPlanJournal.DispatchedKind", "MigrationPlanJournal.AnsweredKind",
            "MigrationPlanJournal.ClosedKind"),
        ["kinds of schedules"] = Values("RecurringSchedule.Interval", "RecurringSchedule.Cron"),
        ["kinds of jobs"] = Values("ScheduleActor.AcceptJob", "RegisteredWork.Kind", "NativeRetry.Kind"),
        ["keys of events"] = Values(
            "EventKey.Prefix", "CorrelatedEventStart.Prefix", "ScheduleControlIntent.RecurringEventPrefix", "ScheduleControlIntent.RecurringEventDefinition"),
        ["envelopes of messages"] = Values(
            "RootAdmissionWire.CreatorPrefix", "RootAdmissionWire.DirectPrefix", "RootAdmissionWire.HeldDirectPrefix", "RootAdmissionWire.AuthoredEventDirectPrefix",
            "RootAdmissionWire.PublicEventDirectPrefix", "RootAdmissionWire.HeldPublicEventDirectPrefix",
            "OperatorEnvelope.Prefix", "OperatorEnvelope.HeldPrefix", "OperatorEnvelope.TerminateThenDeletePrefix",
            ActorStore + ".RootChildNoticePrefix", ActorStore + ".RootChildInputPrefix", ActorStore + ".RootChildCascadeWire",
            ActorStore + ".RootSelfWire", ActorStore + ".RootSelfTimerWire",
            "FailedStart.KindPrefix", "FoundationEventTicket.Version", "FoundationEventDelivery.Version"),
        ["operations"] = Values(
            "PendingRootStart.IssuancePrefix", "PreparedStartRules.InlineOperationPrefix", "EventStartRules.OutsidePrefix", "OperatorEnvelope.OccurrencePrefix",
            "FoundationChildIssuance.Prefix", "RootPublicEventTicket.Prefix", "EngineStartIdempotency.Prefix"),
        ["versions of the state"] = Values("StoredState.Data", "StoredState.Identity", "StoredState.MetadataIdentity", "StoredState.Absent", "RootState.Prefix"),
        ["locations of saved values"] = Values(
            "Burst.InputLocation", "Burst.OutputLocation", "Burst.ResultLocation", "Burst.PassResultLocation", "Burst.AssignedLocation",
            "Burst.WorkflowLocation")
    };

    private static IReadOnlyList<string> Values(params string[] members) => [.. members.Select(StoredDocument.StaticMember<string>)];

    private static IEnumerable<string> ConstantsOf(string type) => StoredDocument.TypeNamed(type)
        .GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
        .Where(field => field.IsLiteral && field.FieldType == typeof(string))
        .Select(field => (string)field.GetRawConstantValue()!)
        .Where(text => !text.Contains(' ')); // The rest are error messages.

    private static StoredColumn Plain(params StoredDocument[] documents) => new(JsonSerializerOptions.Default, documents);
    private static StoredColumn Keyed(params StoredDocument[] documents) => new(Keys, documents);
}
