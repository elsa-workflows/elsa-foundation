using System.Text.Json.Nodes;
using ElsaScript;
using ElsaScript.Native;
using Kernel.Native;

namespace Innovation;

public static class Contracts
{
    public static Catalog Create()
    {
        var c = new Catalog();
        Shape Handle(string name) => c.Types[name] = new(name);
        Shape Fields(params (string, Shape)[] fields) => Shape.Record(fields.ToDictionary(f => f.Item1, f => f.Item2));
        Shape Named(string name, params (string, Shape)[] fields) => c.Types[name] = Fields(fields) with { Name = name };
        void Add(string name, Shape result, params Shape[] args) => c.Calls.Add(name, new(result, args));
        var s = c.Types["String"];
        var b = c.Types["Bool"];
        var unit = c.Types["Unit"];
        var duration = c.Types["Duration"];
        var person = Handle("Person");
        var candidate = Handle("Candidate");
        var revision = Handle("Revision");
        var request = Handle("EvidenceRequest");
        var finding = Named("Finding", ("summary", s), ("evidence", s));
        var check = Named("Check", ("candidate", candidate), ("platform", s), ("passed", b), ("evidence", s));
        var review = Named("Review", ("revision", revision), ("blockers", finding.Array()), ("evidence", s));
        var report = Named("Report", ("candidate", candidate), ("checks", check.Array()), ("review", review), ("ready", b));
        c.Types["Decision"] = Shape.Choice("approved", "held", "superseded");
        c.Types["ReleaseStatus"] = Shape.Choice("approved", "held", "blocked");
        Named("ReleaseResult", ("status", c.Types["ReleaseStatus"]), ("report", report));
        var evidence = Named("EvidenceReply", ("status", Shape.Choice("received", "timedOut")), ("evidence", s with { Optional = true }));
        Add("currentCandidate", candidate, s);
        Add("requiredPlatforms", s.Array(), candidate);
        Add("qualify", check, candidate, s);
        Add("independentReview", review, candidate, Fields(("reassignAfter", duration)));
        Add("isCurrent", b, candidate);
        Add("summarize", report, candidate, check.Array(), review);
        Add("requestApproval", Fields(("decision", c.Types["Decision"])), person, report);
        Add("reviewCode", review, revision);
        Add("implementFixes", Fields(("updated", revision), ("summary", s)), revision, finding.Array());
        Add("recordRevision", unit, revision, s);
        Add("askMaintainer", unit, revision, review);
        Add("waitForEvidence", evidence, request, Fields(("within", duration)));
        Add("remindOwner", unit, request);
        Add("delay", unit, duration);
        return c;
    }

    public static Node Bind(string id, string name, IReadOnlyList<Binding> arguments) =>
        name == "delay" ? Wf.Node<Delay>(id, (nameof(Delay.Milliseconds), arguments[0])) : Operation.Bind(id, name, arguments);

    public static JsonObject Defaults(string entry) => entry switch
    {
        "Release" => new() { ["version"] = "4.0", ["owner"] = "Sipke" },
        "CheckPlatforms" or "CheckMac" => new() { ["rc"] = "RC1" },
        "ResolveFindings" => new() { ["change"] = "rev1" },
        "CollectEvidence" => new() { ["request"] = "request1" },
        _ => new()
    };
}
