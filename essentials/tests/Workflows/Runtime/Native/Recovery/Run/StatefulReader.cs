using System.Text.Json.Nodes;
using Kernel.Durable;
using Kernel.Native;
using Kernel.Runtime;
using Kernel.Sim;
using Kernel.Sim.Native;

internal static class StatefulReader
{
    internal static IEnumerable<string> Names => Readers().Select(c => "recovery-stateful-reader:" + c.Name);
    internal static void Run()
    {
        foreach (var c in Readers()) { c.Run(); Console.WriteLine("PASS recovery-stateful-reader:" + c.Name); }
    }
    private static NativeState Pinned()
    {
        var s = RecoveryReader.Staged(); s.Retries!["operator"].Source.RecoveryStateful = true; return s;
    }
    private static IEnumerable<(string Name, Action Run)> Readers()
    {
        foreach (var queued in new[] { false, true }) foreach (var foreign in new[] { false, true }) yield return ($"root-waits,queued={queued},foreign={foreign}", () =>
        {
            var s = new NativeState { Started = true, InterventionEnabled = true };
            var source = new Frame { Id = "old", Node = "leaf", RecoveryStateful = true, RecoveryInputs = new(), RecoveryMaterial = new() { ["root"] = "leaf" }, OperationKey = "op", Intervention = new("incident", new("dependency", "repair")) };
            s.Retries = new() { ["retry"] = new(new("retry", "old", "incident", "repair"), source, "fresh") };
            s.Frames.Add("fresh", new() { Id = "fresh", Node = "leaf", RetrySource = "old", RecoveryStateful = true, RecoveryInputs = new(), RecoveryMaterial = (JsonObject)source.RecoveryMaterial.DeepClone(), OperationKey = "op" });
            s.Waits.Add("w", new("fresh", "event", "event:go")); if (foreign) s.Waits.Add("foreign", new("absent", "event", "event:foreign"));
            if (queued) s.Agenda.Add(new() { Resume = true, Frame = "fresh", Wait = "w" });
            try { NativeInterventions.Validate(s); }
            catch (InvalidOperationException e) when (foreign && e.Message == "Invalid native staged root obligation.") { return; }
            if (foreign) throw new InvalidOperationException("R40: suspended root accepted a foreign wait");
        });
        foreach (var mismatch in new[] { false, true }) yield return ("nonroot-resume-owner-" + mismatch, () =>
        {
            var s = new NativeState { Started = true, InterventionEnabled = true };
            s.Frames.Add("p", new() { Id = "p", Node = "parent" });
            s.Frames.Add("f", new() { Id = "f", Parent = "p", Node = "leaf", RecoveryStateful = true, RecoveryInputs = new(), RecoveryMaterial = new(), OperationKey = "logical" });
            s.Waits.Add("wait", new("f", "event", "event:go")); s.Agenda.Add(new() { Resume = true, Frame = mismatch ? "p" : "f", Wait = "wait" });
            try { NativeInterventions.Validate(s); }
            catch (InvalidOperationException e) when (mismatch && e.Message == "Invalid native qualified resume ownership.") { return; }
            if (mismatch) throw new InvalidOperationException("R40: non-root resume activated a different frame's wait");
        });
        foreach (var kind in new[] { "missing-inputs", "attempt" }) yield return (kind, () =>
        {
            var s = Pinned(); var f = s.Retries!["operator"].Source;
            if (kind == "missing-inputs") f.RecoveryInputs = null; else f.Attempt = 1;
            try { NativeInterventions.Validate(s); }
            catch (InvalidOperationException e) when (e.Message is "Invalid native stateful recovery ownership." or "Invalid native retry lineage.") { return; }
            throw new InvalidOperationException("R40: invalid stateful marker accepted: " + kind);
        });
    }
}
