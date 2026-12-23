using System.Text.Json;
using System.Text.Json.Nodes;
using ElsaScript.Native;
using Kernel.Foundation.Contracts;
using Kernel.Native;

namespace Innovation;

public sealed record Receipt(long At, Request Request, Answer Reply);

/// <summary>Local fixture recovery. Preserve the pre-loss Native state and all later host responses.
/// Replay only model transitions. Never ask a sibling provider to produce its answer a second time.</summary>
public sealed partial class Session
{
    public Checkpoint? BeforeLoss { get; set; }
    public List<Receipt> Receipts { get; set; } = [];

    public IEnumerable<Request> Eligible()
    {
        if (BeforeLoss == null || Run.Status != ActorStatus.Faulted ||
            Run.Fault is not ("RunnerLost" or "ParallelFault"))
            return [];
        var losses = Receipts.Where(r => r.Request.Operation == "qualify" && r.Reply.Error?.Code == "RunnerLost").ToArray();
        var count = Run.Fault == "RunnerLost" ? 1 :
            Faults.AsRecord(Run.Output!.Deserialize<ActivityFault>()!)["causes"]!.AsArray()
                .Count(c => c!["code"]!.GetValue<string>() == "RunnerLost");
        // Ambiguous provenance, e.g. a mixture of caught and uncaught failures, needs manual inspection.
        return count == losses.Length ? losses.Select(l => l.Request) : [];
    }

    private void Observe(Request request, Answer answer)
    {
        if (request.Operation == "qualify" && answer.Error?.Code == "RunnerLost")
            BeforeLoss ??= Copy(Run);
        if (BeforeLoss != null)
            Receipts.Add(new(Run.Now, request, answer));
    }

    private static T Copy<T>(T value) => JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value))!;

    public async Task Retry(string? frame = null)
    {
        var eligible = Eligible().Where(r => frame == null || frame == r.Frame).ToList();
        if (eligible.Count != 1)
            throw new InvalidDataException("Select exactly one eligible runner frame.");
        var selected = eligible.Single();
        var trial = Copy(this);
        var (script, model, start) = trial.Load();
        trial.Run = Copy(trial.BeforeLoss!);
        var cp = trial.Run;
        for (int i = 0; i < trial.Receipts.Count; i++)
        {
            var receipt = trial.Receipts[i];
            // Only drain Native's own queued messages. No catalog operations run here.
            while (cp.Queue.MinBy(e => e.Due) is { } next && next.Due <= receipt.At)
                await trial.Deliver(next, model, start);
            var expected = receipt.Request;
            var active = cp.Pending.SingleOrDefault(r => r.Frame == expected.Frame && r.Operation == expected.Operation &&
                r.Node == expected.Node && JsonNode.DeepEquals(r.Arguments, expected.Arguments));
            if (active == null || cp.Status != ActorStatus.Running)
                throw new InvalidDataException("Recovery diverged from recorded work. No changes were saved.");
            cp.Now = receipt.At;
            if (active.Frame == selected.Frame)
            {
                // The fixture only authorizes repeating the read-only, candidate-bound qualification operation.
                var replacement = trial.World.Answer(active, cp) ?? throw new InvalidDataException("Retry is still pending.");
                receipt = receipt with { Reply = replacement };
                trial.Receipts[i] = receipt;
            }
            trial.SendResponse(active, receipt.Reply, script);
        }
        if (cp.Pending.Count != 0)
            throw new InvalidDataException("Unexpected sibling work during recovery.");
        cp.History = [.. Run.History, $"{Run.Now} retry qualify {selected.Frame}"];
        cp.Now = Run.Now;
        if (!trial.Receipts.Any(r => r.Reply.Error?.Code == "RunnerLost"))
            trial.DiscardRecovery();
        await trial.Pump();
        Run = trial.Run;
        World = trial.World;
        BeforeLoss = trial.BeforeLoss;
        Receipts = trial.Receipts;
    }

    private void DiscardRecovery()
    {
        BeforeLoss = null;
        Receipts.Clear();
    }
}
