using System.Data.Common;
using Elsa.Primitives.Exceptions;
using Elsa.Workflows.Engine.Actors;
using ActorCore = Elsa.Actors.Core;
using Contract = Elsa.Workflows.Engine.Core;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

internal sealed class ServerRootIngress(RootAdmission admission, string actorType,
    Func<Contract.BoundScope, ActorCore.ActorRef, bool>? authorizeTerminate = null,
    Func<Contract.BoundScope, ActorCore.ActorRef, bool>? authorizeDelete = null,
    (Requests Requests, string Node, Func<long> Clock)? heldOperators = null,
    Func<Contract.BoundScope, ActorCore.ActorRef, bool>? authorizeRecover = null) : Contract.IIngress
{
    public async ValueTask<ActorCore.Admission> SendAsync(Contract.BoundScope scope, ActorCore.Target target, string id, string kind,
        string? payload = null, ActorCore.AddOptions? options = null, CancellationToken cancellationToken = default)
    {
        try { return await SendCoreAsync(scope, target, id, kind, payload, options, cancellationToken); }
        catch (RootAdmissionRefused refusal) { return refusal.Admission; }
    }

    private async ValueTask<ActorCore.Admission> SendCoreAsync(Contract.BoundScope scope, ActorCore.Target target, string id, string kind,
        string? payload, ActorCore.AddOptions? options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(id);
        ArgumentNullException.ThrowIfNull(kind);
        if (target is ActorCore.Target.Event publish)
            return await admission.PublishPublicEventAsync(scope.Tenant, publish.CorrelationKey, id, payload, options, cancellationToken);
        if (ActorCore.Kinds.IsCommand(kind))
        {
            cancellationToken.ThrowIfCancellationRequested();
            return target is ActorCore.Target.Ref exact && Authorizes(scope, exact.Actor, kind)
                ? (await OperateAsync(scope, exact.Actor, id, kind, payload, options, cancellationToken))!
                : new(ActorCore.AdmissionOutcome.Refused);
        }
        if (target is ActorCore.Target.Start start)
        {
            var spec = start.Spec;
            if (kind != ActorCore.Kinds.Start || payload is not null || spec.Type != actorType || spec.Ephemeral ||
                !Enum.IsDefined(spec.History))
                throw new NotSupportedException("The preview starts durable roots of its configured actor type.");
            if (!FoundationMetadataLimits.IsOutsideMessageId(id))
                return new(ActorCore.AdmissionOutcome.Refused);
            if (!StartLabels.TryEncode(spec.Labels, out var labels)) return new(ActorCore.AdmissionOutcome.Refused);
            try
            {
                return (await admission.StartAsync(new(scope.Tenant, id, StartSpec.ForRoot(spec, labels))
                {
                    Due = options?.DueAt, KeepFor = options?.KeepFor
                }, cancellationToken))!;
            }
            catch (MetadataLimitExceeded)
            {
                return new(ActorCore.AdmissionOutcome.Refused);
            }
        }
        if (target is not ActorCore.Target.Ref direct || FoundationMetadataLimits.IsReservedKind(kind))
            throw new NotSupportedException("The preview supports ordinary input addressed to a root reference.");
        return (await admission.SendAsync(new(scope.Tenant, direct.Actor.Id, id, kind, payload)
        {
            Due = options?.DueAt, KeepFor = options?.KeepFor
        }, cancellationToken))!;
    }

    internal bool Authorizes(Contract.BoundScope scope, ActorCore.ActorRef actor, string kind) =>
        FoundationRootCreator.IsGeneratedReference(actor.Id) && (kind switch
        {
            ActorCore.Kinds.Terminate => authorizeTerminate,
            ActorCore.Kinds.Delete => authorizeDelete,
            ActorCore.Kinds.Recover => authorizeRecover,
            _ => null
        })?.Invoke(scope, actor) == true;

    /// <summary>Null when the caller stopped waiting before the command was admitted.</summary>
    private async Task<ActorCore.Admission?> OperateAsync(Contract.BoundScope scope, ActorCore.ActorRef actor, string id,
        string kind, string? payload, ActorCore.AddOptions? options, CancellationToken token, HeldReply? reply = null)
    {
        if (!FoundationMetadataLimits.IsOutsideMessageId(id) || payload is null || payload.Length > 2_048)
            return new(ActorCore.AdmissionOutcome.Refused);

        var command = RootAdmissionWire.ReadOperatorCommand(payload);
        if (command is not { Handles: null, Reason: null } ||
            command.Mode != ActorCore.RecoverMode.Resume && (kind != ActorCore.Kinds.Recover || command.Mode != ActorCore.RecoverMode.Retry) ||
            kind == ActorCore.Kinds.Recover && options?.DueAt is not null)
            return new(ActorCore.AdmissionOutcome.Refused);
        if (command.ExpectedTarget is { } selected && selected != actor)
            return new(ActorCore.AdmissionOutcome.Refused, Reason: ActorCore.RefusalReason.TargetMismatch);
        if (command.ThenDelete && (kind != ActorCore.Kinds.Terminate || command.ExpectedTarget != actor ||
            authorizeDelete?.Invoke(scope, actor) != true))
            return new(ActorCore.AdmissionOutcome.Refused);
        if (command.Selection is not { Length: > 0 } selection)
            return new(ActorCore.AdmissionOutcome.Refused, Reason: ActorCore.RefusalReason.StaleSelection);
        return await admission.OperateAsync(new(scope.Tenant, actor.Id, id, kind, selection)
        {
            Due = options?.DueAt, KeepFor = options?.KeepFor, ThenDelete = command.ThenDelete, Reply = reply,
            RetryFailedDelivery = command.Mode == ActorCore.RecoverMode.Retry
        }, token);
    }

    internal Task<ActorCore.Admission?> AdmitHeldOperatorAsync(Contract.BoundScope scope, ActorCore.ActorRef actor, string id,
        string kind, string? payload, ActorCore.AddOptions? add, HeldRootRequest caller, CancellationToken token) =>
        OperateAsync(scope, actor, id, kind, payload, add, token, new(caller.Address, caller.Caller.Deadline));

    public async ValueTask<ActorCore.Reply> RequestAsync(Contract.BoundScope scope, ActorCore.Target target, string id, string kind,
        string? payload, ActorCore.AddOptions? add, ActorCore.RequestOptions request, CancellationToken cancellationToken = default)
    {
        if (heldOperators is not { } host)
            throw new NotSupportedException("This ingress has no held operator requests.");
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        if (request.Inline || request.ReleaseBeforeCommit || request.Ambient is not null) return new(null, null, Error: "invalid operator request");
        if (add?.DueAt is not null) return new(null, null, Error: "requests cannot set a due time");
        if (target is not ActorCore.Target.Ref exact || !Authorizes(scope, exact.Actor, kind))
            return new(null, null, Error: "missing");

        long Remaining()
        {
            var now = host.Clock();
            return request.Deadline > now ? request.Deadline - now : 0;
        }
        if (Remaining() == 0) return new(null, null, Error: "timeout");

        var open = host.Requests.OpenBound(id, request.Deadline, scope.Tenant, null);
        var completion = host.Requests.CompletionOf(open);
        var lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var initialWait = Remaining();
        if (initialWait <= int.MaxValue) lifetime.CancelAfter(TimeSpan.FromMilliseconds(initialWait));
        var route = new HeldReply(open.ReplyAddress(host.Node), open.Deadline);
        var admissionTask = OperateAsync(scope, exact.Actor, id, kind, payload, add, lifetime.Token, route);
        var admitted = false;
        try
        {
            await WaitUntilDeadlineAsync(Task.WhenAny(admissionTask, completion));
            if (completion.IsCompleted)
            {
                admitted = admissionTask.IsCompletedSuccessfully && admissionTask.Result?.Outcome == ActorCore.AdmissionOutcome.Accepted;
                return await PresentAsync(await completion);
            }
            if (!admissionTask.IsCompleted) return await TimeoutAsync();

            if (await admissionTask is not { } accepted) return await TimeoutAsync();
            admitted = accepted.Outcome == ActorCore.AdmissionOutcome.Accepted;
            if (Remaining() == 0) return await TimeoutAsync();
            if (accepted.Outcome == ActorCore.AdmissionOutcome.Duplicate) return new(null, null, Error: "repeat");
            if (accepted.Outcome == ActorCore.AdmissionOutcome.Refused)
                return new(null, null, Error: accepted.Reason switch
                {
                    ActorCore.RefusalReason.StaleSelection => "stale selection",
                    ActorCore.RefusalReason.TargetMismatch => "target",
                    ActorCore.RefusalReason.NodeBusy => "operator reply capacity",
                    _ => "missing"
                });

            await WaitUntilDeadlineAsync(completion);
            return completion.IsCompleted ? await PresentAsync(await completion) : await TimeoutAsync();
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            return await TimeoutAsync();
        }
        catch (RootAdmissionRefused refusal)
        {
            return refusal.Reply;
        }
        finally
        {
            host.Requests.Disconnect(open);
            if (admissionTask.IsCompleted)
            {
                lifetime.Dispose();
                ObserveFault(admissionTask);
            }
            else
            {
                // Cancel and dispose when the provider has unwound, independently of the settled caller.
                _ = StopAdmissionAsync(lifetime, admissionTask);
            }
        }

        async Task WaitUntilDeadlineAsync(Task signal)
        {
            while (!signal.IsCompleted && Remaining() is var timeLeft and > 0)
            {
                try { await signal.WaitAsync(TimeSpan.FromMilliseconds(Math.Min(timeLeft, int.MaxValue)), cancellationToken); }
                catch (TimeoutException) { }
            }
        }

        async ValueTask<ActorCore.Reply> TimeoutAsync()
        {
            host.Requests.Timeout(open);
            return await PresentAsync(await completion);
        }

        async ValueTask<ActorCore.Reply> PresentAsync(Reply answer)
        {
            if (answer.Error == "timeout" && admitted)
            {
                // Status is supplementary to the settled timeout and has its own short I/O budget.
                var allowance = TimeSpan.FromMilliseconds(100);
                var reading = ReadStatusAsync(allowance);
                try
                {
                    var status = await reading.WaitAsync(allowance, cancellationToken);
                    return new(null, null, status, answer.Error);
                }
                catch (TimeoutException) { }
                finally { ObserveFault(reading); }
            }
            if (answer.Item is CreationResult refusal)
                return new(null, refusal.OwningOperation, Error: RefusalError(refusal.Result));
            return new(answer.Channel, answer.Item, (ActorCore.ActorStatus?)answer.Status, answer.Error);
        }

        async Task<ActorCore.ActorStatus?> ReadStatusAsync(TimeSpan allowance)
        {
            using var observation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            observation.CancelAfter(allowance);
            try { return await admission.ReadStatusAsync(scope.Tenant, exact.Actor.Id, observation.Token); }
            catch (OperationCanceledException) when (observation.IsCancellationRequested && !cancellationToken.IsCancellationRequested) { return null; }
            catch (Exception error) when ((error is DbException or StoreFormatException || DatabaseFailures.IsTemporary(error)) &&
                !cancellationToken.IsCancellationRequested) { return null; }
        }
    }

    private static async Task StopAdmissionAsync(CancellationTokenSource lifetime, Task admissionTask)
    {
        using (lifetime)
        {
            try { await Task.WhenAll(lifetime.CancelAsync(), admissionTask); }
            catch (Exception)
            {
                // Any late provider or cancellation failure belongs to the completed request.
            }
        }
    }

    private static void ObserveFault(Task task)
    {
        if (!task.IsCompletedSuccessfully)
            _ = task.ContinueWith(static failed => _ = failed.Exception,
                CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    // The error an operator caller sees when the owner refused its held command.
    internal static string RefusalError(string result) => result switch
    {
        "Protected" => "protected",
        "ProtectionUnavailable" => "protection unavailable",
        "StaleSelection" => "stale selection",
        "TargetMismatch" => "target",
        "Parked" => "parked",
        "ResolutionOpen" => "resolution open",
        "ParkOutstanding" => "park outstanding",
        _ => "missing"
    };
}
