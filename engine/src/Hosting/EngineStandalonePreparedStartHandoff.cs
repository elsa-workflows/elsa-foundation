using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Exceptions;
using Elsa.Persistence.Core.Extensions;
using Elsa.Persistence.Core.Models;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Core.StandaloneTriggers;
using Elsa.Workflows.Engine.Serving;
using Elsa.Workflows.Engine.Serving.ActivationStrategies;
using Elsa.Actors.Core;
using Elsa.Workflows.Engine.Core;
using Elsa.Workflows.Engine.Actors;
using Elsa.Workflows.Engine.Model;
using Elsa.Workflows.Engine.Model.WorkflowActors;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.Workflows.Engine.Hosting;

/// <summary>Qualifies a private source-owned start without registering a live standalone target.</summary>
internal sealed class EngineStandalonePreparedStartHandoff(IServiceScopeFactory scopes, PersistenceScope persistence,
    BoundScope actors, EngineHostCapabilities capabilities, Func<IPreparedRootStartHandoff> foundation,
    IRuntimePreparedRequestAdapter? requests = null, bool requestFanOut = false, bool retainedResponses = false,
    bool actorRequestWaits = false) : IRuntimePreparedStandaloneRecipient
{
    public bool Selects(RuntimeStandaloneIngressSource source, RuntimeSubscriptionRecipient recipient) =>
        source.Scope == persistence && (source.TenantId ?? PersistenceScope.DefaultValue) == actors.Tenant &&
        (SupportsRequest(source) ||
            source.CanonicalPayload.TryGetProperty("trigger", out var trigger) && trigger.ValueKind == JsonValueKind.Object &&
            trigger.TryGetProperty("typeKey", out var type) && type.ValueKind == JsonValueKind.String && type.GetString() is "event" or "timer" or "cron");

    public bool CanAdmit(RuntimeStandaloneIngressSource source, RuntimeSubscriptionRecipient recipient) =>
        Selects(source, recipient) && (!actorRequestWaits || RequestKind(source) == RuntimePreparedRequestKind.Unrecognized || WaitPlan(source, requireCurrentRoute: true) is not null);

    public bool SelectsDetachedWaits(RuntimeStandaloneIngressSource source) => SupportsRequest(source);

    private RuntimePreparedRequestKind RequestKind(RuntimeStandaloneIngressSource source) =>
        requests?.Classify(source) ?? RuntimePreparedRequestKind.Unrecognized;

    private bool SupportsRequest(RuntimeStandaloneIngressSource source) => RequestKind(source) switch
    {
        RuntimePreparedRequestKind.FanOut => requestFanOut,
        RuntimePreparedRequestKind.RetainedResponse => retainedResponses,
        _ => false
    };

    public async ValueTask PrepareSourceAsync(RuntimeDeliverySourceContext source, CancellationToken cancellationToken)
    {
        if (!actorRequestWaits || source.Claim.Item.StandaloneIngress is not { } claimed ||
            RequestKind(claimed) == RuntimePreparedRequestKind.Unrecognized) return;
        RequireScope(source);
        if (!SupportsRequest(claimed)) throw new NotSupportedException("The host has disabled the accepted standalone request source.");
        await using var runtime = await scopes.CreateAsyncScopeAsync(persistence);
        var accepted = await runtime.ServiceProvider.GetRequiredService<IRuntimeIngressDeliveryStore>().ReadSourceAsync(source, cancellationToken);
        await DeliverWaitsAsync(accepted, cancellationToken);
    }

    private PreparedWaitDelivery[]? WaitPlan(RuntimeStandaloneIngressSource source, bool requireCurrentRoute)
    {
        if (requests?.ReadWaits(source, requireCurrentRoute) is not { } waits) return null;
        var deliveries = waits.Select(wait => new PreparedWaitDelivery(wait.Key, wait.Payload, wait.RequiredSuffix)
        {
            AlternateWaitSuffix = wait.AlternateSuffix
        }).ToArray();
        return PreparedWaitDelivery.FitsEnvelope(deliveries) ? deliveries : null;
    }

    private async ValueTask DeliverWaitsAsync(RuntimePostCommitOutboxItem item, CancellationToken token)
    {
        if (item.SubscriptionDelivery is not { Recipients.Count: > 0 } || item.SubscriptionDelivery.WaitCandidate is null ||
            item.StandaloneIngress is not { } source || WaitPlan(source, requireCurrentRoute: false) is not { } deliveries)
            throw new NotSupportedException("The accepted standalone request has no qualified detached wait plan.");
        var operation = RuntimeDeliveryFingerprint.Compute(requests!.WaitDeliveryOperationDomain, source.OutboxItemId);
        try
        {
            _ = await foundation().DeliverWaitsAsync(operation, source.Fingerprint, deliveries, allowNew: true, token);
        }
        catch (PreparedWaitAuthorityConflictException error)
        {
            throw new RuntimePostCommitDeliveryException(PostCommitFailureKind.Permanent, requests!.WaitAuthorityConflictCode,
                "The accepted request is blocked by an incompatible Actor workflow wait.", error);
        }
    }

    private void RequireScope(RuntimeDeliverySourceContext source)
    {
        if (source.Scope != persistence || persistence.Value != actors.Tenant)
            throw new InvalidOperationException("The standalone source is outside this Foundation owner's scope.");
    }

    public async ValueTask<RuntimePostCommitOutboxItem> DeliverAsync(RuntimeDeliverySourceContext source, string recipientId,
        CancellationToken token)
    {
        RequireScope(source);
        await using var runtime = await scopes.CreateAsyncScopeAsync(persistence);
        var services = runtime.ServiceProvider;
        var handoff = RequireHandoff(services);
        var deliveryStore = services.GetRequiredService<IRuntimeIngressDeliveryStore>();
        if (source.Claim.Item.StandaloneIngress is { } standalone && RequestKind(standalone) != RuntimePreparedRequestKind.Unrecognized)
        {
            var accepted = await deliveryStore.ReadSourceAsync(source, token);
            if (!SupportsRequest(standalone) || accepted.SubscriptionDelivery?.WaitCandidate is not { } candidate ||
                !requests!.QualifiesAcceptedRoute(candidate, requireIndependentTarget: !actorRequestWaits && Progress(accepted).Seal is null))
                throw new NotSupportedException("The standalone request source does not have a qualified route.");
            if (actorRequestWaits)
                await DeliverWaitsAsync(accepted, token);
        }
        var committed = await handoff.CommitPreparedStartAsync(source, recipientId, token);
        if (committed is null)
            return await deliveryStore.ReadSourceAsync(source, token);
        var recipient = committed.Recipient;
        if ((recipient.TenantId ?? PersistenceScope.DefaultValue) != actors.Tenant)
            throw new InvalidOperationException("The standalone recipient is outside this Foundation owner's tenant.");
        var seal = committed.Seal;
        var authority = new RuntimeCommittedRecipientAuthority(seal.SourceOutboxItemId, seal.SourceFingerprint,
            seal.SelectionFingerprint, persistence, recipientId, seal.Fingerprint);
        var item = committed.Item;
        if (Progress(item).IsSettled) return item;

        var attempt = await handoff.ReadPreparedStartAttemptAsync(authority, token);
        if (attempt is { Disarmed: false } pending)
        {
            item = await handoff.ReconcilePreparedStartAsync(source, authority, pending.Generation, token);
            if (Progress(item).IsSettled) return item;
            attempt = await handoff.ReadPreparedStartAttemptAsync(authority, token);
            if (attempt is not { Disarmed: true }) return item;
        }

        var material = await services.GetRequiredService<IWorkflowExecutableStore>().FindAsync(recipient.Material.ArtifactId, token);
        if (material is null || material.Identity != recipient.Material || material.InputContract is not { } contract ||
            RuntimeIngressAdmission.ComputeInputContractFingerprint(contract) != recipient.InputContractFingerprint)
            throw new InvalidDataException("The exact historical standalone executable or its declared input contract is unavailable.");
        var validated = services.GetRequiredService<IWorkflowExecutableInputValidator>().Validate(contract, recipient.Inputs);
        if (!validated.IsValid ||
            !JsonElement.DeepEquals(JsonSerializer.SerializeToElement(validated.NormalizedInputs), JsonSerializer.SerializeToElement(recipient.Inputs)))
            throw new InvalidDataException("The standalone recipient's input capture no longer validates exactly.");
        var policy = services.GetRequiredService<IWorkflowExecutableStartPolicy>();
        var allowed = await policy.EvaluateAsync(new(recipient.Material, WorkflowExecutableStartAuthorityKind.StandaloneTrigger,
            recipient.Authority.SystemIdentity, recipient.Authority, WorkflowRunKind.PublishedRun, recipient.TenantId, recipient.Partition), token);
        if (!allowed.IsAllowed)
            throw new TriggerOperationException("target-start-policy-denied", "The current host policy blocks this accepted recipient.");
        var mode = services.GetRequiredService<IRuntimePersistenceModeResolver>().Resolve(material);
        if (mode == PersistenceMode.Ephemeral)
            throw new NotSupportedException("Prepared standalone qualification requires a durable actor.");
        var input = new JsonObject();
        foreach (var (name, value) in validated.NormalizedInputs) input.Add(name, JsonNode.Parse(value.GetRawText()));
        // An accepted recipient starts a published workflow: its installed activities were checked when it was published.
        var workflow = NativeExecutableMapper.Map(material, capabilities, recipient.LogicalDefinitionId,
            activityRegistry: services.GetService<Elsa.Activities.IActivityRegistry>());
        var retainsResponse = item.StandaloneIngress is { } selectedSource && RequestKind(selectedSource) == RuntimePreparedRequestKind.RetainedResponse;
        var native = NativeExecutionModel.Start(workflow, mode.ToString(), input);
        // A published root: its birth records the definition and executable labels (#6350).
        var start = WorkflowActor.Start(native, null, retainedResponseKey: retainsResponse ? seal.Fingerprint : null)
            with
            {
                Labels = WorkflowActor.PublishedLabels(native),
                ExclusiveKey = services.GetRequiredService<WorkflowActivationStrategies>().GetExclusiveKey(workflow, correlationId: null)
            };
        var previous = attempt?.Generation ?? 0L;
        var operation = RuntimeDeliveryFingerprint.Compute("elsa.engine.standalone-prepared-attempt.v1",
            new { sealFingerprint = seal.Fingerprint, generation = checked(previous + 1) });
        var admission = await foundation().StartAsync(operation, start, ProtectAsync, token);
        if (admission.Reason == RefusalReason.AlreadyRunning)
            return await handoff.RefusePreparedStartAsync(source, authority, token);
        var recorded = await handoff.ReadPreparedStartAttemptAsync(authority, token);
        return recorded is { } receipt
            ? await handoff.ReconcilePreparedStartAsync(source, authority, receipt.Generation, token)
            : await deliveryStore.ReadSourceAsync(source, token);

        RuntimeRecipientProgress Progress(RuntimePostCommitOutboxItem current) =>
            current.SubscriptionDelivery!.Progress.Single(progress => progress.RecipientId == recipientId);

        async ValueTask<bool> ProtectAsync(PendingRootStart offer, CancellationToken protectionToken)
        {
            if (offer.Tenant != actors.Tenant || offer.Type != start.Type || offer.TypeData != start.TypeData)
                return false;
            await using var pinScope = await scopes.CreateAsyncScopeAsync(persistence);
            var pinServices = pinScope.ServiceProvider;
            var generation = await RequireHandoff(pinServices).TryBindPreparedStartAsync(source, authority, previous,
                offer.Tenant, offer.Actor.Id, offer.Issuance, protectionToken);
            if (generation is null) return false;
            return await pinServices.GetRequiredService<IRuntimeExecutablePinStore>().TryPinAsync(
                [new(persistence, actors.Tenant, offer.Actor.Id, recipient.Material, offer.Issuance)], protectionToken);
        }
    }

    private static IRuntimePreparedStartHandoff RequireHandoff(IServiceProvider services) =>
        services.GetRequiredService<IRuntimeIngressDeliveryStore>() as IRuntimePreparedStartHandoff ??
        throw new NotSupportedException("Prepared standalone qualification requires the selected Runtime EF handoff.");
}

internal sealed class EngineStandalonePreparedStartProof(PersistenceScope persistence, BoundScope actors,
    Func<IPreparedRootStartHandoff> foundation) : IRuntimePreparedStartAttemptProof
{
    public async ValueTask<RuntimePreparedStartProof> ObserveAsync(TriggerScope scope, string actorReference, string issuance,
        CancellationToken cancellationToken)
    {
        if (scope.Persistence != persistence || (scope.TenantId ?? PersistenceScope.DefaultValue) != actors.Tenant)
            return RuntimePreparedStartProof.Unresolved;
        return (await foundation().ObserveAsync(new(actorReference), issuance, cancellationToken)) switch
        {
            PreparedRootStartDisposition.Accepted => RuntimePreparedStartProof.Accepted,
            PreparedRootStartDisposition.Disarmed => RuntimePreparedStartProof.Disarmed,
            _ => RuntimePreparedStartProof.Unresolved
        };
    }
}
