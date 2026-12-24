using System.Text.Json.Nodes;
using ElsaScript;
using ElsaScript.Native;
using Kernel.Native;
using Elsa.Activities;
using Example.Shipping;
using Example.Resilience;
using Microsoft.Extensions.DependencyInjection;

namespace Innovation;

public static class Contracts
{
    // 0.3 pinned this exact standard-library activity by identity and signature alone.
    public const string LegacyExport = "Releases/parseRelease@1.0.0";

    // The local composition root is the only place that knows the installed packages.
    private static readonly IServiceCollection Registrations = new ServiceCollection()
        .AddActivity<ParseRelease>().AddShipping().AddSingleton<IScriptExtension, Resilience>();
    private static ServiceProvider? provider;
    private static ServiceProvider Services
    {
        get { lock (Registrations) return provider ??= Registrations.BuildServiceProvider(validateScopes: true); }
    }
    public static RegisteredActivities Activities => new(Services.GetRequiredService<IServiceScopeFactory>());

    // One trusted composition per local process. Freeze before the first catalog lookup or run.
    public static void Configure(Action<IServiceCollection> configure)
    {
        lock (Registrations)
        {
            if (provider != null) throw new InvalidOperationException("The catalog is already in use.");
            configure(Registrations);
        }
    }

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
        void Help(string name, string parameters, string text) =>
            c.Help.Add(name, new(parameters.Split(' '), text, "Local simulation"));
        Help("currentCandidate", "version", "Find the current release candidate for a version.");
        Help("requiredPlatforms", "candidate", "List the platforms required to qualify the candidate.");
        Help("qualify", "candidate platform", "Run one platform check and collect its evidence.");
        Help("independentReview", "candidate options", "Request an independent review. Reassign after the specified duration.");
        Help("isCurrent", "candidate", "Check whether this candidate is still current.");
        Help("summarize", "candidate checks review", "Combine platform evidence and independent review into a release report.");
        Help("requestApproval", "owner report", "Wait for the owner to approve or hold the release.");
        Help("reviewCode", "revision", "Review the revision and return blocking findings.");
        Help("implementFixes", "revision findings", "Apply the findings and return an updated revision and summary.");
        Help("recordRevision", "revision summary", "Record the revision and change summary.");
        Help("askMaintainer", "revision review", "Escalate unresolved findings to the maintainer.");
        Help("waitForEvidence", "request options", "Wait for evidence until the deadline.");
        Help("remindOwner", "request", "Remind the owner of the outstanding request.");
        c.Help.Add("delay", new(["duration"], "Suspend until the timer expires.", "Native timer"));
        Activities.Register(c);
        foreach (var extension in Services.GetServices<IScriptExtension>()) extension.Register(c);
        // Keep the 0.3 release helper in the implicit standard library.
        return c.Bind([new Import("Releases", "parseRelease", "parseRelease", null, new(1,1))]);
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
