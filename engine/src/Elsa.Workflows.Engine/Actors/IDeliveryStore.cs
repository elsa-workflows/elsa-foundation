using Elsa.Actors.Admissions;

namespace Elsa.Workflows.Engine.Actors;

/// <summary>
/// The part of an engine store that takes what comes from outside the owner of a workflow: starts, messages, operator commands, schedules,
/// events, retention and the reading of recorded values. <see cref="RootStartAdmission"/>, <see cref="ProtectedRootAdmission"/>,
/// <see cref="PreparedStartProofs"/>, <see cref="RootSchedules"/>,
/// <see cref="EventAdmission"/>, <see cref="KeptEvents"/>, <see cref="EventStartAdmission"/>, <see cref="EventOutbox"/>,
/// <see cref="RootRetention"/> and <see cref="RecordedValues"/> hold the rules. A store only supplies transactions and rows, so the rules are
/// the same for every store.
/// </summary>
internal interface IDeliveryStore : IDeliveryStore<IDeliveryTransaction>
{
    /// <summary>Whether the store could not answer for a reason that passes, such as a database that is busy or restarts.</summary>
    bool IsTemporary(Exception error);
}

/// <summary>
/// One open transaction on deliveries. Each group of rules sees only its own part of it. A read sees what others committed before it began.
/// </summary>
internal interface IDeliveryTransaction : IProtectedStartTransaction, IRootScheduleTransaction,
    IRetentionTransaction, IEventTransaction, IKeptEventTransaction, IEventRegistrationTransaction, IEventOutboxTransaction,
    IRecordedValueTransaction;
