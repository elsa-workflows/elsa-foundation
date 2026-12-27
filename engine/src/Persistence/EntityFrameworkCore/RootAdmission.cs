using Elsa.Workflows.Engine.Actors;
using Microsoft.EntityFrameworkCore;
using Contract = Elsa.Workflows.Engine.Core;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

/// <summary>
/// What callers outside the owner of a workflow ask of the store: to start workflows, to send them messages and commands, and to publish
/// events. The calling host supplies the tenant from its bound scope.
/// </summary>
/// <param name="deduplicationWindow">How long the store recognizes a repeated request.</param>
/// <param name="wake">Tells the owner of a partition that a message arrived.</param>
internal sealed partial class RootAdmission(Func<EngineDb> create, TimeSpan deduplicationWindow, RootAdmissionPressure? pressure = null,
    OwnerWake? wake = null)
{
    private readonly AdmissionStore _admission = new(create, wake);

    // Work that nobody waits for gives up soon instead of holding what others need.
    private readonly DeliveryStore _background = new(() =>
    {
        var db = create();
        db.Database.SetCommandTimeout(TimeSpan.FromSeconds(2));
        return db;
    }, wake);

    internal DeliveryStore Store => _admission.Delivery;

    internal IProtectedStartStore ProtectedStarts => _admission;

    internal RootAdmissionPressure? Pressure => pressure;

    internal OwnerWake? Wake => wake;

    internal bool UsesDatabaseFactory(Func<EngineDb> factory) => create == factory;

    internal static void RequireActorType(string actorType)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(actorType);
        if (!FoundationMetadataLimits.FitsName(actorType)) throw new ArgumentException("Invalid root actor type.", nameof(actorType));
    }

    /// <summary>Admits a start, or returns null when its caller stopped waiting first.</summary>
    /// <param name="reserved">An attempt that the caller of this method already began.</param>
    internal Task<Contract.Admission?> StartAsync(RootStart start, CancellationToken token, RootAdmissionPressure.Attempt? reserved = null) =>
        new RootStartAdmission(_admission, deduplicationWindow, pressure).AdmitAsync(start, token, reserved);

    /// <summary>Admits a start whose executable the host protects first.</summary>
    internal Task<Contract.Admission?> StartProtectedAsync(ProtectedStart start, ProtectRootStartAsync protect, CancellationToken token,
        CancellationToken caller) => new ProtectedRootAdmission(ProtectedStarts, deduplicationWindow, pressure).AdmitAsync(start, protect, token, caller);

    /// <inheritdoc cref="ExclusiveStarts.ClaimAsync"/>
    internal Task<string?> ClaimExclusiveKeyAsync(string tenant, string reference, string exclusiveKey, CancellationToken token) =>
        Store.RunAsync((store, ct) => ExclusiveStarts.ClaimAsync(store, tenant, reference, exclusiveKey, ct), token);

    /// <summary>Admits a message for one workflow, or returns null when its caller stopped waiting first.</summary>
    /// <param name="reserved">An attempt that the caller of this method already began.</param>
    internal Task<Contract.Admission?> SendAsync(DirectMessage message, CancellationToken token, RootAdmissionPressure.Attempt? reserved = null) =>
        new MessageAdmission(Store, deduplicationWindow, pressure).AdmitAsync(message, token, reserved);

    /// <summary>Admits an operator command, or returns null when its caller stopped waiting first.</summary>
    /// <param name="reserved">An attempt that the caller of this method already began.</param>
    internal Task<Contract.Admission?> OperateAsync(OperatorCommandRequest command, CancellationToken token,
        RootAdmissionPressure.Attempt? reserved = null) =>
        new OperatorAdmission(Store, deduplicationWindow, pressure).AdmitAsync(command, token, reserved);
}
