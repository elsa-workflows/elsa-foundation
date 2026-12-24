using System.Text.Json;
using System.Text.Json.Nodes;
using ElsaScript;
using ElsaScript.Native;
using Innovation;
using Kernel.Foundation.Contracts;
using Kernel.Native;

var count = 0;
void Check(bool ok, string description)
{
    if (!ok)
        throw new Exception(description);
    count++;
}

string Sample(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "examples", name + ".elsa"));
Session Restart(Session session) => JsonSerializer.Deserialize<Session>(JsonSerializer.Serialize(session))!;
async Task<Session> Run(string source, string scenario = "clear", JsonObject? input = null, string[]? platforms = null)
{
    var definition = Script.Compile(source, Contracts.Create());
    var entry = definition.Workflows.Keys.First();
    var fixture = new Fixture { Scenario = scenario };
    if (platforms != null)
        fixture.Platforms = platforms;
    var session = Session.Create(source, entry, input ?? Contracts.Defaults(entry), fixture);
    await session.Pump();
    return session;
}
void Reject(string source, string message)
{
    try
    { Script.Compile(source, Contracts.Create()); }
    catch (ScriptError e)
    {
        Check(e.Message.Contains(message, StringComparison.OrdinalIgnoreCase) && e.At.Line > 0 && e.At.Column > 0, $"{source} → {e.Message}");
        return;
    }
    throw new Exception("Unexpectedly accepted " + source);
}

async Task Refuse(Func<Task> action, string description)
{
    try
    { await action(); }
    catch (InvalidDataException) { count++; return; }
    throw new Exception(description);
}
string? Output(Session session, string name) => session.Run.Output?[name]?.GetValue<string>();
int Started(Session session, string operation) => session.Run.History.Count(e => e.Contains(" start " + operation + " "));
string TaskFor(Session s) => s.TaskId(s.Run.Pending.Single(r => r.Operation == "requestApproval"));
JsonArray Causes(Session s) => Faults.AsRecord(s.Run.Output!.Deserialize<ActivityFault>()!)["causes"]!.AsArray();

foreach (var sample in new[] { "release", "release-list" })
{
    var source = Sample(sample);
    var standard = await Run(source);
    Check(standard.Run.Status == ActorStatus.Running && standard.Run.Pending.Count == 1, "Approval was not suspended");
    Check(standard.World.PeakChecks == (sample == "release" ? 3 : 2), "Incorrect list admission");
    var id = TaskFor(standard);
    await Refuse(() => standard.Decide(id, "someone else", "approved"), "wrong actor");
    var resumed = Restart(standard);
    await resumed.Decide(id, "Sipke", "approved");
    Check(resumed.Run.Status == ActorStatus.Finished && Output(resumed, "status") == "approved", "Approval not recorded");
    Check(Started(resumed, "qualify") == 3 && Started(resumed, "independentReview") == 1, "A completed effect reran");
    var checks = resumed.Run.Output!["report"]!["checks"]!.AsArray();
    Check(checks.Select(x => x!["platform"]!.GetValue<string>()).SequenceEqual(standard.World.Platforms), "Results reordered");
    await Refuse(() => resumed.Decide(id, "Sipke", "approved"), "Consumed task accepted twice");
    var cancelled = Restart(standard);
    await cancelled.Cancel();
    Check(cancelled.Run.Status == ActorStatus.Cancelled && cancelled.Run.Pending.Count == 0, "Cancellation");
    await Refuse(() => cancelled.Decide(id, "Sipke", "approved"), "Reply accepted after cancellation");
    var changed = Restart(standard);
    changed.Source += " // changed";
    await Refuse(() => changed.Pump(), "Pinned source modified");
    await standard.Decide(id, "Sipke", "superseded");
    var replacement = TaskFor(standard);
    Check(replacement != id && Started(standard, "qualify") == 6, "No fresh round");
    await Refuse(() => standard.Decide(id, "Sipke", "approved"), "Stale decision accepted");
    await standard.Decide(replacement, "Sipke", "held");
    Check(Output(standard, "status") == "held" && standard.Run.Output!["report"]!["candidate"]!.GetValue<string>() == "RC2", "Result crossed round boundary");

    foreach (var scenario in new[] { "failed", "blocked" })
    {
        var blocked = await Run(source, scenario);
        Check(Output(blocked, "status") == "blocked" && Started(blocked, "requestApproval") == 0 && blocked.Run.Status == ActorStatus.Finished, "Business failure treated as fault");
    }
    var old = await Run(source, "replace");
    Check(Started(old, "requestApproval") == 2 && old.World.Candidate == "RC2", "Candidate identity not refreshed");
    var timeout = await Run(source, "timeout");
    Check(timeout.Run.Now == 86_400_001 && timeout.World.Reassigned.Count == 1, "Reassignment deadline");
    var expired = await Run(source, "review-unavailable");
    Check(expired.Run.Fault == "ParallelFault" && Causes(expired)[0]!["path"]!.GetValue<string>() == "review", "Missing backup reviewer");
    var failed = await Run(source, "lost");
    Check(failed.Run.Fault == "ParallelFault" && Causes(failed)[0]!["path"]!.GetValue<string>() ==
        (sample == "release" ? "checks.macos" : "checks[2]"), "Loss must keep the original branch path");
    Check(failed.Run.History.FindIndex(x => x.Contains("RunnerLost")) < failed.Run.History.FindIndex(x => x.Contains("done independentReview")), "Failure should precede completed siblings");
    var recovered = Restart(failed);
    await recovered.Retry();
    Check(recovered.Run.Status == ActorStatus.Running && Started(recovered, "qualify") == 3 &&
        Started(recovered, "independentReview") == 1 && recovered.Run.History.Count(h => h.Contains(" retry qualify ")) == 1, "Retry replayed unrelated work");
    await recovered.Decide(TaskFor(recovered), "Sipke", "approved");
    Check(Output(recovered, "status") == "approved", "Recovery did not complete");
    var two = await Run(source, "two-lost");
    var errors = Causes(two);
    Check(errors.Count == 2 && errors[0]!["path"]!.GetValue<string>() == (sample == "release" ? "checks.windows" : "checks[1]") &&
        errors[1]!["path"]!.GetValue<string>() == (sample == "release" ? "checks.macos" : "checks[2]"), "Ordered parallel faults");
    Check(two.Run.History.Any(s => s.Contains(" done independentReview ")) && Started(two, "summarize") == 0, "Did not wait for siblings");
    await Refuse(() => two.Retry(), "Ambiguous retry accepted");
    var targets = two.Eligible().ToArray();
    await two.Retry(targets[0].Frame);
    Check(two.Run.Status == ActorStatus.Faulted && Causes(two).Count == 1 && two.Eligible().Single().Frame == targets[1].Frame, "Partial recovery");
    two = Restart(two);
    await two.Retry();
    Check(two.Run.Pending.Single().Operation == "requestApproval" && Started(two, "independentReview") == 1 &&
        Started(two, "qualify") == 3 && two.Run.History.Count(h => h.Contains(" retry qualify ")) == 2, "Second controlled retry");
}
foreach (var platforms in new[] { Array.Empty<string>(), new[] { "linux", "linux" } })
{
    var run = await Run(Sample("release-list"), platforms: platforms);
    Check(run.Run.Fault == "InvalidEvidence", "Invalid evidence accepted");
}
var one = await Run(Sample("release-list").Replace("limit 2", "limit 1"));
Check(one.World.PeakChecks == 1, "Edited source had no effect");
var review = await Run(Sample("review"));
Check(Started(review, "implementFixes") == 1 && Started(review, "reviewCode") == 2, "Review loop");
var escalation = await Run(Sample("review"), "blocked");
Check(Started(escalation, "implementFixes") == 3 && Started(escalation, "askMaintainer") == 1, "Loop bound");
var evidence = await Run(Sample("await-evidence"));
Check(Started(evidence, "remindOwner") == 1 && Output(evidence, "status") == "received", "Reminder path");
var retry = await Run(Sample("runner-recovery"), "lost");
Check(Started(retry, "qualify") == 2 && retry.Run.Now == 310000 && retry.Run.Status == ActorStatus.Finished, "Catch and native timer");
var negative = await Run(Sample("runner-recovery"), "failed");
Check(Started(negative, "qualify") == 1 && !negative.Run.Output!["passed"]!.GetValue<bool>(), "Failed test should not retry");

var operators = await Run("""
    workflow Operators(): Int {
        let n = 0
        for (i of [1,2,3,4]) {
            if (i == 2) continue
            if (i == 4) break
            n = n + i
        }
        do { n = n + 1 } while (n < 7)
        const absent: Int? = null
        const truth = true || 1 / 0 == 0
        if (truth && !(false && 1 / 0 == 0)) return (absent ?? n) * 2
        return 0
    }
    """);
Check(operators.Run.Output!.GetValue<int>() == 14, "Loop or short circuit");
var alias = await Run("""
    workflow Alias() {
        const { review: answer, checks } = parallel {
            review: { delay(3m); return 42 },
            checks: parallel for (i of [1,2,3]) limit 2 { delay(1m); return i * 2 }
        }
        return answer + checks[2]
    }
    """);
Check(alias.Run.Output!.GetValue<int>() == 48 && alias.Run.Now == 180000, "Nested scheduled blocks and timer rehydration");
var aggregate = await Run("""
    workflow CatchAll() {
        try {
            const result = parallel { a: 2 / 0, b: [1][3] }
            return "bad"
        } catch (fault) {
            return fault.causes[0].path + fault.causes[1].path
        }
    }
    """);
Check(aggregate.Run.Output!.GetValue<string>() == "ab", "Aggregate catch");
var singleFault = await Run("workflow Fail() { return 1 / 0 }");
Check(singleFault.Run.Fault == "Arithmetic", "Arithmetic should fault");
var branch = await Run("""
    workflow Branches() {
        let outer = 1
        const results = parallel {
            left: { let x = outer; x = x + 1; return x },
            right: outer
        }
        return values(results)
    }
    """);
Check(branch.Run.Output!.ToJsonString() == "[2,1]", "Isolation or declaration order");

Reject("workflow W() { return parallel { a: 1, a: 2 } }", "Duplicate");
Reject("workflow W() { let x = 1; return parallel { a: { x = 2 } } }", "assign");
Reject("workflow W() { let x = 1; return parallel for (i of [1]) { x = i } }", "assign");
Reject("workflow W() { return parallel { a: 1, b: a } }", "binding");
Reject("workflow W() { return parallel for (i of [1]) limit 0 { return i } }", "positive");
Reject("workflow W() { return parallel { a: { break } } }", "enclosing");
Reject("workflow W() { return W() }", "Recursive");
Reject("workflow W() { return publishRelease() }", "Unknown activity");
Reject("workflow W() { const n = 0; n = 1 }", "assign");
Reject("workflow W(): Int { if (false) return 1 }", "Expected Int");
Reject("workflow W() { return await qualify() }", "already wait");
Reject("workflow W() { return qualify(1,2) }", "Candidate");
Reject("workflow W() { return false && 3 }", "apply");
Reject("workflow W(v: Int?) { return v + 1 }", "apply");
Reject("workflow W() { return 1h + 1 }", "apply");
Reject("workflow W() { return 99999999999999999999d }", "integer");
Reject("workflow W() { return {x: 1}.bad }", "Unknown field");
Reject("workflow W() { return 2 < 3 < 4 }", "chained");
Reject("workflow W() { const { a, b: a } = {a:1, b:2} }", "shadowed");
Reject(Sample("release").Replace("if (decision == \"superseded\") continue", ""), "ReleaseResult");
Reject("workflow W() { /*", "Unterminated");
var compiled = new Compiler(Script.Compile(Sample("release"), Contracts.Create()), Contracts.Bind);
var firstBuild = compiled.Build("Release", "same");
var secondBuild = compiled.Build("Release", "same");
Check(firstBuild.Nodes.Keys.SequenceEqual(secondBuild.Nodes.Keys), "Node identities drifted across builds");
var forged = await Run("""
    workflow Forged(owner: Person, report: Report) {
        return requestApproval(owner, report)
    }
    """, input: new JsonObject
{
    ["owner"] = "Sipke",
    ["report"] = new JsonObject
    {
        ["candidate"] = "RC1",
        ["checks"] = new JsonArray(),
        ["ready"] = true,
        ["review"] = new JsonObject { ["revision"] = "RC1", ["blockers"] = new JsonArray(), ["evidence"] = "review-RC1" }
    }
});
Check(forged.Run.Fault == "InvalidEvidence" && forged.Run.Pending.Count == 0, "An arbitrary record opened an approval");
var tampered = await Run(Sample("release"), "lost");
tampered.Receipts.Last().Request.Arguments["arg0"] = "unrelated";
await Refuse(() => tampered.Retry(), "Divergent recovery accepted");
Check(tampered.Run.Status == ActorStatus.Faulted, "Divergence changed the original run");
var shortTest = await Run("""
    workflow Ordering() {
        const { alpha: a, beta: b } = parallel {
            alpha: { delay(3m); return "first" },
            beta: { delay(1m); return "second" }
        }
        if ("red" == "blue") return "bad"
        return a + b
    }
    """);
Check(shortTest.Run.Output!.GetValue<string>() == "firstsecond", "Binding aliases or string comparison");
var repeated = await Run("""
    workflow Snapshot() {
        return parallel for (item of [2,2,1]) limit 1 {
            delay(2s)
            return item
        }
    }
    """);
Check(repeated.Run.Output!.ToJsonString() == "[2,2,1]" && repeated.Run.Now == 6000, "Suspended slot or duplicate position");
var invalidWait = await Run("workflow BadTime() { return 1m - 1h }");
Check(invalidWait.Run.Fault == "Arithmetic", "Negative duration");
var aliasGuard = await Run("workflow Guard(x: String?): String { if (x == null) return \"absent\"; return x }", input: new JsonObject { ["x"] = null });
Check(aliasGuard.Run.Output!.GetValue<string>() == "absent", "Nullable guard");
const string greeting = """@id("greeting") workflow Hello() { return "Hello" }""";
Reject("""@version("1.0.0") workflow Bad() { }""", "requires @id");
Reject("""@id("") workflow Bad() { }""", "non-empty");
Reject("""@id("name") @id("other") workflow Bad() { }""", "Duplicate");
Reject("""@id("name") @version("01.2.3") workflow Bad() { }""", "semantic version");
Reject("""@id("name") workflow One() { } @id("name") workflow Two() { }""", "Duplicate workflow");
Reject("""@foo("test") workflow Bad() { }""", "Unknown annotation");
var initial = ReleasePlanner.Plan(new(null, []), new string('a', 40), null,
    new Dictionary<string, string> { ["hi.elsa"] = greeting }, new TestVersions());
var history = new ReleaseSnapshot(new string('f', 40), [initial.Record]);
ReleasePlan Next(string source) => ReleasePlanner.Plan(history, new string('b', 40), null,
    new Dictionary<string, string> { ["renamed.elsa"] = source }, new TestVersions());
Check(initial.Record.Manifest.Workflows.Single().Version == "1.2.3", "Version provider ignored");
Check(Next(greeting + " workflow Unused() {}").Record.Manifest.Workflows.Single().Version == "1.2.3", "Unreachable helper consumed a version");
Check(Next(greeting.Replace("Hello", "Hi")).Record.Manifest.Workflows.Single().Version == "1.2.4", "Custom increment ignored");
Check(Next("@version(\"2.0.0\") " + greeting).Record.Manifest.Workflows.Single().Version == "2.0.0", "Explicit bump ignored");
await Refuse(() => Task.FromResult(Next("@version(\"1.2.3+alias\") " + greeting)), "Build metadata cannot create another version");
var timer = Session.Create("workflow Timer() { delay(1s) }", "Timer", new(), new());
var frames = new List<CallMarker>();
await timer.Pump(cp => { frames.AddRange(cp.Live.Values); return Task.CompletedTask; });
Check(frames.Any(x => x.Name == "delay" && x.At == new Location(1, 20)) && timer.Run.Live.Count == 0, "Timer markers");
var service = new LanguageService(Contracts.Create());
LanguageInfo At(string text)
{
    var pos = text.IndexOf('|');
    return service.Query(text.Remove(pos, 1), pos);
}
var typed = At(Sample("release").Replace("report.ready", "report.|"));
Check(typed.Items.Select(i => i.Label).Order().SequenceEqual(new[] { "candidate", "checks", "ready", "review" }), "Report members while incomplete");
Check(At(Sample("release").Replace("report.ready", "report.checks[0].|")).Items.Any(s => s.Label == "passed"), "Indexed receiver");
Check(At(Sample("release").Replace("report.ready", "report.review.|")).Items.Any(s => s.Label == "blockers"), "Chained member");
var nested = At(Sample("release").Replace("CheckPlatforms(rc),", "CheckPlatforms(r|c),"));
Check(nested.Items.Any(i => i.Label == "rc") && nested.Items.All(i => i.Label != "checks" && i.Label != "review"), "Sibling leakage");
Check(nested.Definition == Sample("release").IndexOf("rc ="), "Local declaration");
Check(At(Sample("release").Replace("CheckPlatforms(rc),", "CheckPlat|forms(rc),")).Definition ==
      Sample("release").LastIndexOf("CheckPlatforms"), "Workflow definition");
Check(At(Sample("release").Replace("summarize(rc, checks", "summarize(rc, |checks")).Signature?.Parameter == "checks", "Active parameter");
Check(At("workflow X() { return independentReview(currentCandidate(\"4.0\"), {|").Signature?.Parameter == "options", "Nested argument");
Check(At("workflow X(rc: Candidate) { return qualify(|) }").Items.Any(i => i.Label == "rc"), "Argument scope");
Check(At("workflow X() { // report.|\n}").Items.Length == 0, "Comment");
Check(At("workflow X() { const n = parseRelease(\"4.0.0\")\n return n.|").Items.Any(i => i.Label == "prerelease" && i.Detail == "Bool"), "Partial draft");
Check(At("workflow X() { return par| }").Items.Single(i => i.Label == "parseRelease").Documentation.Contains("Releases.ParseRelease"), "Registration completion");
Check(At("workflow X() { return parseRel|ease(\"4.0.0\") }").Hover!.Contains("version: String"), "Descriptor help");
Check(At("workflow X() { return parseRelease(|").Signature?.Parameter == "version", "Incomplete signature");
Reject("workflow W() { return parseRelease(42) }", "Expected String");
var registered = await Run("workflow W() { return parseRelease(\"4.0.0-rc.2\") }");
Check(registered.Run.Output!["tag"]!.GetValue<string>() == "v4.0.0-rc.2" &&
    registered.Run.Output["prerelease"]!.GetValue<bool>() && registered.Run.History.Any(s => s.Contains("registered Releases.ParseRelease 1.0.0")), "Activity callback");
Check((await Run("workflow W() { return parseRelease(\"bad\") }")).Run.Fault == "InvalidVersion", "Activity fault");
Check(!(await Run("workflow W() { return parseRelease(\"4.1.0\").prerelease }")).Run.Output!.GetValue<bool>(), "Stable flag");
const string messy = "@id(\"demo\")\r\nworkflow  X( ):String{\r\n// 🛠️  Keep this.\r\n const   t=\"a   b\"\r\nreturn t\r\n}\r\n";
var pretty = service.Format(messy);
Check(pretty.Contains("    const t = \"a   b\"\r\n") && pretty.Contains("// 🛠️  Keep this.\r\n") && service.Format(pretty) == pretty, "Formatting");
foreach (var sample in Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "examples"), "*.elsa"))
{
    var before = File.ReadAllText(sample);
    var after = service.Format(before);
    Check(service.Format(after) == after, "Format idempotence " + sample);
    var a = Script.Compile(before, Contracts.Create());
    var b = Script.Compile(after, Contracts.Create());
    Check(a.Workflows.Values.All(w => WorkflowSources.Fingerprint(a, w) == WorkflowSources.Fingerprint(b, b.Workflows[w.Name])), "Semantics " + sample);
}
Check(service.Highlight("@id(\"x\") workflow X() { delay(24h) /* note */ }").Select(t => t.Kind).ToHashSet()
    .IsSupersetOf(["keyword", "call", "annotation", "string", "duration", "comment"]), "Highlights");
Check(LanguageService.Diagnostic("x.foo", new(1, 2)) == new SpanInfo(2, 5, "error"), "Field range");
Console.WriteLine($"Passed {count} assertions on the Native model, fixture host, language and releases.");

internal sealed class TestVersions : IWorkflowVersionProvider
{
    public string Next(Candidate candidate, ReleasedWorkflow? previous) => previous == null ? "1.2.3" : "1.2.4";
}
