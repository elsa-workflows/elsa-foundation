using System.Text.Json;
using System.Text.Json.Nodes;
using ElsaScript.Native;
using Kernel.Native;

namespace Innovation;

public sealed record Answer(JsonNode? Value, ActivityFault? Error = null)
{
    internal static Answer Fail(string code, string message) => new(null, new(code, message));
}

/// <summary>Local adapters. No access to CI, repositories, credentials, networks, people or package feeds.</summary>
public sealed class Fixture
{
    public static readonly string[] Scenarios = ["clear", "failed", "lost", "two-lost", "timeout", "replace", "blocked", "review-unavailable"];
    public string Scenario { get; set; } = "clear";
    public string Candidate { get; set; } = "RC1";
    public string[] Platforms { get; set; } = ["linux", "windows", "macos"];
    public HashSet<string> Losses { get; set; } = [];
    public int Round { get; set; } = 1;
    public Dictionary<string, long> Deadlines { get; set; } = [];
    public HashSet<string> Reassigned { get; set; } = [];
    public int PeakChecks { get; set; }
    public List<JsonNode> Evidence { get; set; } = [];
    public List<JsonNode> ReadyReports { get; set; } = [];
    public int Reminders { get; set; }

    public void Replace() => Candidate = "RC" + (++Round);
    private bool Ready(Request r) => ReadyReports.Any(report => JsonNode.DeepEquals(report, r[1]));
    public bool NeedsInput(Request r) => r.Operation == "requestApproval" && Ready(r)
        && r[1]!["candidate"]!.GetValue<string>() == Candidate && !(Scenario == "replace" && Round == 1);
    public long Due(Request r) => Deadlines[r.Frame];

    public void Admit(Request r, Checkpoint cp)
    {
        if (Deadlines.ContainsKey(r.Frame))
            return;
        if (r.Operation == "qualify")
            PeakChecks = Math.Max(PeakChecks, cp.Pending.Count(p => p.Operation == "qualify"));
        long delay = r.Operation switch
        {
            "qualify" => r.Text(1) switch { "linux" => 3000, "windows" => 1000, "macos" when Scenario == "lost" && cp.Pending.Count > 1 => 500, _ => 5000 },
            "independentReview" when Scenario is "timeout" or "review-unavailable" => r[1]!["reassignAfter"]!.Deserialize<long>(),
            "independentReview" => 4000,
            "waitForEvidence" => r[1]!["within"]!.Deserialize<long>(),
            _ => 0
        };
        Deadlines.Add(r.Frame, checked(cp.Now + delay));
    }

    private static JsonObject Review(string revision, bool blocked) => new()
    {
        ["revision"] = revision,
        ["evidence"] = "review-" + revision,
        ["blockers"] = blocked ? new JsonArray(new JsonObject { ["summary"] = "Fix tests", ["evidence"] = "test-log" }) : new JsonArray()
    };

    public Answer? Answer(Request r, Checkpoint cp)
    {
        var answer = Respond(r, cp);
        if (answer?.Value != null)
        {
            if (r.Operation is "qualify" or "independentReview")
                Evidence.Add(answer.Value.DeepClone());
            if (r.Operation == "summarize" && answer.Value["ready"]!.GetValue<bool>())
                ReadyReports.Add(answer.Value.DeepClone());
        }
        return answer;
    }

    private Answer? Respond(Request r, Checkpoint cp)
    {
        switch (r.Operation)
        {
            case "currentCandidate":
                return new(Candidate);
            case "requiredPlatforms":
                return new(JsonSerializer.SerializeToNode(Platforms));
            case "isCurrent":
                return new(r.Text(0) == Candidate);
            case "qualify":
                var platform = r.Text(1);
                if ((Scenario == "two-lost" && platform != "linux" || Scenario == "lost" && platform == "macos") && Losses.Add(platform))
                    return Innovation.Answer.Fail("RunnerLost", platform + " produced no evidence.");
                return new(new JsonObject
                {
                    ["candidate"] = r.Text(0),
                    ["platform"] = platform,
                    ["passed"] = !(Scenario == "failed" && platform == "macos"),
                    ["evidence"] = $"{r.Text(0)}-{platform}"
                });
            case "independentReview":
                if (Scenario is "timeout" or "review-unavailable" && Reassigned.Add(r.Frame))
                {
                    cp.History.Add($"{cp.Now} reassign A to B for {r.Frame}");
                    Deadlines[r.Frame] = checked(cp.Now + (Scenario == "timeout" ? 1 : r[1]!["reassignAfter"]!.Deserialize<long>()));
                    return null;
                }
                if (Scenario == "review-unavailable")
                    return Innovation.Answer.Fail("ReviewUnavailable", "No qualified reviewer responded.");
                return new(Review(r.Text(0), Scenario == "blocked"));
            case "summarize":
                var rc = r.Text(0);
                var checks = r[1]!.AsArray();
                var review = r[2]!.AsObject();
                var labels = checks.Select(c => c!["platform"]!.GetValue<string>()).ToArray();
                if (!Evidence.Any(e => JsonNode.DeepEquals(e, review)) || checks.Any(check => !Evidence.Any(e => JsonNode.DeepEquals(e, check))) ||
                    checks.Count == 0 || labels.Distinct().Count() != checks.Count || !labels.ToHashSet().SetEquals(Platforms)
                    || checks.Any(c => c!["candidate"]!.GetValue<string>() != rc || c["evidence"]!.GetValue<string>() != rc + "-" + c["platform"]!.GetValue<string>())
                    || review["revision"]!.GetValue<string>() != rc || review["evidence"]!.GetValue<string>() != "review-" + rc)
                    return Innovation.Answer.Fail("InvalidEvidence", "Candidate, platform or review evidence mismatch.");
                return new(new JsonObject
                {
                    ["candidate"] = rc,
                    ["checks"] = checks.DeepClone(),
                    ["review"] = review.DeepClone(),
                    ["ready"] = checks.All(c => c!["passed"]!.GetValue<bool>()) && review["blockers"]!.AsArray().Count == 0
                });
            case "requestApproval":
                if (!Ready(r))
                    return Innovation.Answer.Fail("InvalidEvidence", "Report is not ready.");
                if (Scenario == "replace" && Round == 1)
                    Replace();
                return new(new JsonObject { ["decision"] = "superseded" });
            case "reviewCode":
                return new(Review(r.Text(0), r.Text(0) == "rev1" || Scenario == "blocked"));
            case "implementFixes":
                return new(new JsonObject { ["updated"] = r.Text(0) + "-fixed", ["summary"] = "Addressed the review" });
            case "recordRevision":
            case "askMaintainer":
                return new(null, null);
            case "remindOwner":
                Reminders++;
                return new(null, null);
            case "waitForEvidence":
                return new(new JsonObject
                {
                    ["status"] = Reminders == 0 ? "timedOut" : "received",
                    ["evidence"] = Reminders == 0 ? null : "evidence-1"
                });
            default:
                throw new InvalidDataException("No fixture for " + r.Operation);
        }
    }
}
