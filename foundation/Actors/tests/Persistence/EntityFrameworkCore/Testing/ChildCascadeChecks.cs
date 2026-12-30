using Elsa.Actors.Persistence.EntityFrameworkCore.Commits;

namespace Elsa.Actors.Persistence.EntityFrameworkCore.Testing;

public static class ChildCascadeChecks
{
    private const string Refusal = "The root owner cannot persist this batch without dropping effects.";

    public static int Registered(string? registry) => ChildRegistry.Read(registry).Count;

    /// <summary>
    /// The rule both guards apply, on envelopes built here: a cancelling turn's cascade names, in order, the stored
    /// registry without the children whose final notice the turn consumes. Dispatch checks the outcome it hands the
    /// store; the writer checks the commit against the rows it decoded, and an operator's Terminate keeps the whole registry.
    /// </summary>
    public static void CheckGuards()
    {
        const string parent = "parent-actor";
        CreationAddress a = new("child-a", 1), b = new("child-b", 1), stranger = new("child-c", 1);
        var stored = ChildRegistry.Write([a, b]);
        var previous = new InstanceRow(parent, "model", "definition", InstanceStatus.Running, "{}", 1, null, Children: stored, Creation: 1);
        var next = previous with { Status = InstanceStatus.Cancelled, Revision = 2, Children = null };

        Message Notice(CreationAddress child, bool final = true, string target = parent, long targetCreation = 1) =>
            FoundationChildNotice.Create(new InstanceRow(child.Id, "model", "definition", final ? InstanceStatus.Finished : InstanceStatus.Faulted,
                "{}", 3, target, Creation: child.Creation, ParentCreation: targetCreation), null, final);
        CascadeCommit? Cascade(params CreationAddress[] children) => children.Length == 0 ? null : new(new CascadeRegistry([], [.. children]));

        // Dispatch: the outcome a model's own Cancelled end hands the store.
        bool Dispatches(string? registry, Message[] consumed, CreationAddress[] cascade, bool durable = true) =>
            ActorAdapter.CascadesResidualChildren(new TurnOutcome(parent)
            {
                Row = next, Consumed = [.. consumed.Select(message => new Delivery(message, 1) { Durable = durable })],
                FoundationCascade = Cascade(cascade)
            }, previous with { Children = registry }, next);
        Require(Dispatches(stored, [Notice(b)], [a]), "dispatch accepts a cascade over the child whose sibling's final notice the turn consumes");
        Require(Dispatches(ChildRegistry.Write([b]), [Notice(b)], []), "dispatch accepts no child cascade when the turn consumes the only child's final notice");
        Require(Dispatches(stored, [], [a, b]), "dispatch accepts the whole registry when the turn consumes no notice");
        Require(!Dispatches(stored, [], [a]), "dispatch refuses a cascade that omits a child whose notice the turn did not consume");
        Require(!Dispatches(stored, [Notice(b, final: false)], [a]), "dispatch refuses a cascade that omits a child on a non-final notice");
        Require(!Dispatches(stored, [Notice(b)], [a], durable: false), "dispatch refuses a cascade that omits a child on a notice that is no row");
        Require(!Dispatches(stored, [Notice(b, target: "another-parent")], [a]) && !Dispatches(stored, [Notice(b, targetCreation: 2)], [a]),
            "dispatch refuses a cascade that omits a child on a notice for another parent or creation");
        Require(!Dispatches(stored, [Notice(b)], [a, stranger]) && !Dispatches(stored, [Notice(b)], [stranger]),
            "dispatch refuses a cascade naming a child the stored registry does not hold");
        Require(!Dispatches(stored, [Notice(b)], []) && !Dispatches(stored, [], [b, a]),
            "dispatch refuses a cascade that drops a remaining child or reorders the registry");

        // The writer: the same commit against the stored registry and the notices it decoded from their rows.
        var root = new EfStore.WorkerRoot("tenant", "parent-reference", parent, 0, "fingerprint");
        Func<string, string> handle = seed => "handle:" + seed;
        Message Decoded(CreationAddress child, bool final = true) => Notice(child, final) with { FoundationRootChildNotice = true };
        EfStore.RootChildEffects Effects(params CreationAddress[] terminated) => new(root.Reference, null, [],
            terminated.Length == 0 ? [] : [.. CascadeProtocol.Page(next, new([], [.. terminated]), 0, next.Revision).Sent
                .Where(message => message.Kind == Kinds.Terminate).Select(message => message with { Id = handle("cascade:" + message.Id) })],
            null, null);
        EfStore.RootChildEffects? Writes(string? registry, Message[] consumed, CreationAddress[] cascade, EfStore.RootChildEffects? effects) =>
            EfStore.WithSettledChildCascade(root, next, registry, consumed, Cascade(cascade), effects, handle);
        bool Refuses(Func<object?> write)
        {
            try { write(); return false; }
            catch (NotSupportedException error) when (error.Message == Refusal) { return true; }
        }

        Require(Writes(stored, [Decoded(b)], [a], Effects(a)) is { Cascade: null, Inputs: [var terminate] } && terminate.Target.Id == a.Id,
            "the writer accepts a cascade over the child whose sibling's final notice the commit consumes");
        Require(Writes(ChildRegistry.Write([b]), [Decoded(b)], [], Effects()) is { Cascade: null, Inputs: [] },
            "the writer accepts no child cascade when the commit consumes the only child's final notice");
        Require(Refuses(() => Writes(stored, [], [a], Effects(a))),
            "the writer refuses a cascade that omits a child whose notice the commit did not consume");
        Require(Refuses(() => Writes(stored, [Decoded(b, final: false)], [a], Effects(a))),
            "the writer refuses a cascade that omits a child on a non-final notice");
        Require(Refuses(() => Writes(stored, [Notice(b)], [a], Effects(a))),
            "the writer refuses a cascade that omits a child on an input it did not decode as a child notice");
        Require(Refuses(() => Writes(stored, [Decoded(b)], [a, stranger], Effects(a, stranger))) &&
            Refuses(() => Writes(stored, [Decoded(b)], [stranger], Effects(stranger))),
            "the writer refuses a cascade naming a child the stored registry does not hold");
        Require(Refuses(() => Writes(stored, [Decoded(b)], [], Effects())) && Refuses(() => Writes(stored, [], [], null)),
            "the writer refuses a Cancelled end that leaves a registered child out of its cascade");
        Require(Refuses(() => Writes(stored, [Decoded(b)], [a], Effects(b))) && Refuses(() => Writes(stored, [Decoded(b)], [a], Effects())) &&
            Refuses(() => Writes(ChildRegistry.Write([b]), [Decoded(b)], [], Effects(b))),
            "the writer refuses first-page Terminates that are not the cascade's own");

        // A cascade longer than one page keeps its cursor and the remaining registry, less the settled child.
        var many = Enumerable.Range(0, CascadeProtocol.PageLimit + 2).Select(index => new CreationAddress($"child-{index:D4}", 1)).ToArray();
        var remaining = many[1..];
        Require(Writes(ChildRegistry.Write([.. many]), [Decoded(many[0])], remaining, Effects(remaining)) is { Cascade: { } paged, Inputs.Length: CascadeProtocol.PageLimit } &&
            paged.Cursor == CascadeProtocol.PageLimit && paged.Revision == next.Revision && paged.Children.SequenceEqual(remaining),
            "the writer pages a long cascade from the registry without the settled child");
        Require(Refuses(() => Writes(ChildRegistry.Write([.. many]), [Decoded(many[0])], [.. remaining[..^1], stranger], Effects(remaining))),
            "the writer refuses a long cascade whose later page names a child the stored registry does not hold");

        // An operator's Terminate consumes no notice: its cascade is the whole stored registry.
        var current = new EfStore.RootImage(new(parent, 1), "model", "definition", "{}", new Dictionary<string, string>(), "{}", 1, 1) { Children = stored };
        Require(EfStore.WithPendingChildCascade(root, next, current, Cascade(a, b)!, Effects(a, b)) is { Cascade: null } &&
            Refuses(() => EfStore.WithPendingChildCascade(root, next, current, Cascade(a)!, Effects(a))),
            "an operator's Terminate still cascades over the whole stored registry");

        static void Require(bool passed, string description)
        {
            if (!passed) throw new InvalidOperationException("Failed: " + description);
            Console.WriteLine("ok " + description);
        }
    }
}
