using Elsa.AI.Core.Context;
using Elsa.AI.Core.Policy;
using Elsa.AI.Core.Storage;
using Elsa.AI.Core.Turns;

namespace Elsa.AI.Core.Sessions;

/// <summary>One loaded session's state. Every member is used only under <c>lock (row)</c>.</summary>
internal sealed class LoadedAssistantSession
{
    /// <summary>The policy revision of a session whose policy never changed.</summary>
    public const long InitialPolicyRevision = 1;
    private const string PauseKey = "pause";
    private readonly HashSet<AssistantSessionClaim> _claims = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<string, AssistantSessionClaim> _keyed = new(StringComparer.Ordinal);

    public LoadedAssistantSession(AssistantSession session, AssistantSessionFence fence)
    {
        Session = session;
        Fence = fence;
        Revision = session.PolicyRevision ?? InitialPolicyRevision;
    }

    /// <summary>Hydrates the recorded facts. Claims are never recorded; nothing is rebuilt from them here.</summary>
    public LoadedAssistantSession(AssistantSession session, AssistantSessionFence fence, IEnumerable<AssistantMessage> messages, IEnumerable<AssistantContextAttachment> context,
        AssistantPausedTurn? pausedTurn, IReadOnlyDictionary<string, AssistantDisclosureSnapshot> snapshots) : this(session, fence)
    {
        Messages.AddRange(messages);
        Context.AddRange(context);
        PausedTurn = pausedTurn;
        foreach (var (digest, snapshot) in snapshots) _snapshots.Add(digest, snapshot);
    }

    // The session's distinct recorded snapshots by digest. Every recorded history refers to these instances.
    private readonly Dictionary<string, AssistantDisclosureSnapshot> _snapshots = new(StringComparer.Ordinal);

    public AssistantSession Session { get; set; }
    public AssistantSessionFence Fence { get; }
    public long Revision { get; set; }
    public List<AssistantMessage> Messages { get; } = [];
    public List<AssistantContextAttachment> Context { get; } = [];
    public AssistantPausedTurn? PausedTurn { get; set; }

    /// <summary>The records among <paramref name="snapshots"/> whose digest the session has not recorded yet, once each.</summary>
    public AssistantDisclosureSnapshotRecord[] Unrecorded(IEnumerable<AssistantDisclosureSnapshotRecord> snapshots)
        => snapshots.Where(x => !_snapshots.ContainsKey(x.Digest)).DistinctBy(x => x.Digest).ToArray();

    /// <summary>After its write: interns the snapshots of an interned history that the session had not recorded yet.</summary>
    public void Recorded(IReadOnlyList<AssistantDisclosureSnapshot>? history)
    {
        foreach (var snapshot in history ?? [])
            _snapshots.TryAdd(AssistantDisclosureHistory.Identity(snapshot), snapshot);
    }

    /// <summary>The message with each recorded snapshot of its history replaced by the session's interned instance.</summary>
    public AssistantMessage Intern(AssistantMessage message)
        => message.DisclosureHistory is { } history ? message with { DisclosureHistory = Intern(history) } : message;

    /// <inheritdoc cref="Intern(AssistantMessage)"/>
    public AssistantPausedTurn Intern(AssistantPausedTurn turn)
        => turn.DisclosureHistory is { } history ? turn with { DisclosureHistory = Intern(history) } : turn;

    private IReadOnlyList<AssistantDisclosureSnapshot> Intern(IReadOnlyList<AssistantDisclosureSnapshot> history)
        => Array.AsReadOnly(history.Select(x => _snapshots.GetValueOrDefault(AssistantDisclosureHistory.Identity(x)) ?? x).ToArray());

    // The live policy is the host's; claims and accepted messages retain a frozen snapshot of it.
    public AssistantSessionPolicyState State => StateOf(Session.Policy, Revision);

    public AssistantSessionClaim NewClaim(AssistantSessionClaimKind kind, DateTimeOffset? deadline)
    {
        var claim = new AssistantSessionClaim(Session.Id, kind, State, deadline);
        _claims.Add(claim);
        return claim;
    }

    public bool Bind(AssistantSessionClaim claim, string key)
    {
        if (!_claims.Contains(claim) || claim.Key is not null || !_keyed.TryAdd(key, claim)) return false;
        claim.Key = key;
        return true;
    }

    public static string PromptKey(string messageId) => "prompt:" + messageId;
    public static string ProposalKey(string proposalId) => "proposal:" + proposalId;

    public AssistantSessionClaim? Find(string key) => _keyed.GetValueOrDefault(key);

    /// <summary>The currently retained pause claim, if any.</summary>
    public AssistantSessionClaim? Pause => Find(PauseKey);

    /// <summary>The retained pause claim, acquired now when absent.</summary>
    public AssistantSessionClaim EnsurePause()
    {
        if (Pause is { } existing) return existing;
        var claim = NewClaim(AssistantSessionClaimKind.Pause, null);
        Bind(claim, PauseKey);
        return claim;
    }

    public void Release(AssistantSessionClaim claim)
    {
        if (!_claims.Remove(claim)) return;
        if (claim.Key is { } key && _keyed.TryGetValue(key, out var bound) && ReferenceEquals(bound, claim))
            _keyed.Remove(key);
    }

    /// <summary>
    /// A running turn, or an execution whose executor is still running here, needs its lease kept alive while it
    /// works. A dispatched operation that waits on a client or on its owner keeps the session busy, but nothing is in
    /// flight in this process, so it must not keep another process from taking the session over.
    /// </summary>
    public bool NeedsRenewal => _claims.Any(claim => claim.Kind == AssistantSessionClaimKind.Foreground
        || claim.Kind == AssistantSessionClaimKind.Proposal && claim.Executing);

    // A pre-dispatch proposal past its prepared deadline can never be dispatched, so it is not busy.
    public bool IsBusy(DateTimeOffset now) => _claims.Any(claim => claim.Kind != AssistantSessionClaimKind.Proposal
        || claim.Dispatched || claim.Deadline is not { } deadline || deadline > now);

    /// <summary>A frozen policy state: retained snapshots must not alias caller-owned mutable collections.</summary>
    public static AssistantSessionPolicyState StateOf(AssistantPolicy policy, long revision) => new(policy with
    {
        AllowedContextKinds = Array.AsReadOnly(policy.AllowedContextKinds.ToArray()),
        DeniedCapabilityIds = Array.AsReadOnly(policy.DeniedCapabilityIds.ToArray())
    }, revision);
}
