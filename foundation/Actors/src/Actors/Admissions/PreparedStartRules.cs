using Elsa.Actors.Durable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using Elsa.Actors.Addressing;
using Elsa.Actors.Storage;
using ActorCore = Elsa.Actors.Core;

namespace Elsa.Actors.Admissions;

/// <summary>The exact root prepared before its executable can be pinned.</summary>
[System.Diagnostics.CodeAnalysis.Experimental("ELSAEXP001")]
public sealed record PreparedRootStart(string Tenant, string Reference, string Actor, int Partition,
    string Operation, string Fingerprint, long Deadline,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? FirstRevision = null);

/// <summary>How a prepared root is named, signed and recognized. Every store issues and accepts the same proof.</summary>
[System.Diagnostics.CodeAnalysis.Experimental("ELSAEXP001")]
public static class PreparedStartRules
{
    private const string IssuancePrefix = PendingRootStart.IssuancePrefix;
    private const string InlineOperationPrefix = "~inline-start/1:";
    private const int MaximumIssuanceLength = 2_048;
    public static long OneWayDeadline(long now) => checked(now + (long)InlineStartRules.OneWayBudget.TotalMilliseconds);

    /// <summary>The creation fingerprint a one-way protected start records with its birth.</summary>
    public static string OneWayFingerprint(string operation, StartSpec spec)
    {
        var digest = FoundationRootCreator.OperationDigest(InlineStartRules.OneWayOperation(operation));
        var creator = FoundationRootCreator.Create(new InstanceRef("0/fingerprint"), InlineStartRules.OneWayOperation(operation), digest, spec, null, null);
        return CreationProtocol.Fingerprint(creator.Start, creator.Kind, creator.Payload)!;
    }

    /// <summary>
    /// The creation fingerprint a durable start records when its first turn commits on a local owner
    /// (<see cref="InlineRootRequests.StartCommittedAsync"/>), or null when that route would not take the start.
    /// It is built from the same spec and creator as that route, so the two cannot drift apart.
    /// </summary>
    public static string? CommittedInlineFingerprint(string operation, ActorCore.StartSpec spec)
    {
        if (InlineStartRules.CreateInlineSpec(operation, spec with { Ephemeral = true }) is not { } inline) return null;
        var creator = InlineCreator(new InstanceRef("0/fingerprint"), operation, inline, null);
        return CreationProtocol.Fingerprint(creator.Start, creator.Kind, creator.Payload)!;
    }

    /// <summary>The creator of a start offered to a local owner, under the operation id the caller gave.</summary>
    internal static Message InlineCreator(InstanceRef actor, string operation, StartSpec start, string? replyTo)
    {
        var inline = InlineOperation(operation);
        return FoundationRootCreator.Create(actor, inline, FoundationRootCreator.OperationDigest(inline), start, null, replyTo);
    }

    internal static string InlineOperation(string operation) => InlineOperationPrefix + FoundationRootCreator.OperationDigest(operation);
    internal static bool IsInlineOperation(string operation) => operation.StartsWith(InlineOperationPrefix, StringComparison.Ordinal) &&
        FoundationRootCreator.IsGeneratedReference(operation[InlineOperationPrefix.Length..]);

    public static async Task<bool> ProtectAsync(ProtectRootStartAsync protect, PendingRootStart offer, CancellationToken token)
    {
        // A synchronous callback must not tie up an admission slot past its deadline.
        var work = Task.Run(async () => await protect(offer, token), token);
        try
        {
            var outcome = await work.WaitAsync(token);
            token.ThrowIfCancellationRequested();
            return outcome;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            _ = work.ContinueWith(static task => _ = task.Exception, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            throw;
        }
    }

    internal static PendingRootStart Offer(PreparedRootStart stage, StartSpec spec, byte[] key)
    {
        if (!Valid(stage, key)) throw new InvalidOperationException("Held root preparation has an invalid identity.");
        var body = IssuancePrefix + Convert.ToBase64String(Encoding.UTF8.GetBytes(DurableKeyJson.Write(stage)));
        var issuance = body + "." + Convert.ToHexString(HMACSHA256.HashData(key, Encoding.ASCII.GetBytes(body)));
        if (issuance.Length > MaximumIssuanceLength)
            throw new InvalidOperationException("Held root preparation exceeds its issuance limit.");
        return new(stage.Tenant, new(stage.Reference), spec.Model, spec.Definition, issuance);
    }

    internal static PreparedRootStart? Verify(byte[] key, ActorCore.BoundScope scope, ActorCore.ActorRef actor, string issuance)
    {
        if (issuance is not { Length: <= MaximumIssuanceLength } ||
            !issuance.StartsWith(IssuancePrefix, StringComparison.Ordinal)) return null;
        var macAt = issuance.LastIndexOf('.');
        if (macAt <= IssuancePrefix.Length || !FoundationRootCreator.IsGeneratedReference(issuance[(macAt + 1)..])) return null;
        var mac = HMACSHA256.HashData(key, Encoding.ASCII.GetBytes(issuance[..macAt]));
        if (!CryptographicOperations.FixedTimeEquals(mac, Convert.FromHexString(issuance[(macAt + 1)..]))) return null;
        try
        {
            var stage = DurableKeyJson.Read<PreparedRootStart>(
                Encoding.UTF8.GetString(Convert.FromBase64String(issuance[IssuancePrefix.Length..macAt])));
            return stage is not null && stage.Tenant == scope.Tenant && stage.Reference == actor.Id && Valid(stage, key)
                ? stage : null;
        }
        catch (Exception error) when (error is FormatException or System.Text.Json.JsonException) { return null; }
    }

    private static bool Valid(PreparedRootStart stage, byte[] key) =>
        stage.Tenant is { Length: > 0 and <= 64 } &&
        stage.Actor is { Length: > 0 and <= 256 } && stage.Partition >= 0 &&
        StoreBatchRules.AddressPartition(stage.Actor) == stage.Partition && stage.Deadline > 0 &&
        stage.FirstRevision is null or > 0 &&
        FoundationRootCreator.IsGeneratedReference(stage.Operation) &&
        stage.Fingerprint is { Length: 67 } fingerprint && fingerprint.StartsWith("v1:", StringComparison.Ordinal) &&
        FoundationRootCreator.IsGeneratedReference(fingerprint[3..]) &&
        FoundationRootCreator.ReferenceFor(key, stage.Tenant, new(stage.Actor, 1)) == stage.Reference;
}
