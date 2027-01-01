using System.Text.Json;
using System.Text.Json.Nodes;
using ElsaScript;
using ElsaScript.Native;
using Innovation;
using ElsaScript.Activities;
using ElsaScript.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Example.Shipping;
using Kernel.Foundation.Contracts;
using Kernel.Native;

Contracts.Configure(HostActivities.Add);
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
const string grouped = """
    activity Twice(n: Int): Int {
        sequence "Compute" { return n + n }
    }
    workflow W() {
        sequence "First pass" { const value = Twice(3) }
        return Twice(value)
    }
    """;
var composed = Script.Compile(grouped, Contracts.Create());
var exposed = Script.Compile(grouped.Replace("activity Twice", "export activity Twice"), Contracts.Create());
Check(exposed.Definitions["Twice"].IsExported && !composed.Definitions["Twice"].IsExported &&
    exposed.Workflows.Keys.SequenceEqual(["W"]), "Only explicit exports opt in and they remain non-launchable");
Reject("export workflow W() {}", "Only an activity");
Reject("""@id("example") export activity A() {} workflow W() {}""", "local activity");
Check(composed.Workflows.Keys.SequenceEqual(["W"]) && Script.Declarations(grouped).Keys.SequenceEqual(["W"]) &&
    composed.Definitions["Twice"].IsActivity, "Local activities cannot be selected as workflow entries");
Check((await Run(grouped)).Run.Output!.GetValue<int>() == 12, "Sequence preserves bindings and activity returns are local");
Reject("activity A() {}", "Declare a workflow");
Reject("""@id("example") activity A() {} workflow W() {}""", "local activity");
Reject("""workflow W() { sequence " " {} }""", "sequence");
Reject("workflow W() { A() } activity A() { B() } activity B() { A() }", "Recursive");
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
var localCall = At(grouped.Replace("Twice(3)", "Twi|ce(3)"));
Check(localCall.Definition == grouped.IndexOf("Twice") &&
    localCall.Items.Any(i => i.Label == "Twice" && i.Documentation.Contains("Local activity")), "Local activity navigation and help");
Check(service.Format(service.Format(grouped)) == service.Format(grouped), "Stable group formatting");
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
const string quoteImport = "import { calculateShippingCost as quote } from \"Shipping@1.0.0\" ";
const string quoteCall = "quote({ country: \"NL\", weight: 5 })";
const string withQuote = quoteImport + "workflow X() { return " + quoteCall + " }";
Check((await Run("workflow W() { return parseRelease({version: \"4.0.0\"}).tag }")).Run.Output!.GetValue<string>() == "v4.0.0",
    "Single-input activities support the named form");
Check(At("workflow X() { return parseRelease({|}) }").Items.Any(i => i.Label == "version"), "Single named input hint");
var shipment = await Run(withQuote);
Check(shipment.Run.Output!["cost"]!.GetValue<int>() == 20 && shipment.Run.Output["outcome"]!.GetValue<string>() == "Standard",
    "Named inputs and standard outcome");
Check((await Run(withQuote.Replace("weight: 5", "weight: 21"))).Run.Output!["outcome"]!.GetValue<string>() == "Oversize",
    "Oversize outcome");
Check((await Run(withQuote.Replace("weight: 5", "weight: 0"))).Run.Fault == "InvalidShipment", "Typed activity fault");
Reject(withQuote.Replace("Shipping@1.0.0", "Shipping@2.0.0"), "No compatible");
Reject(withQuote.Replace("1.0.0", "1.3.0"), "No compatible");
Reject(withQuote.Replace("1.0.0", "1.x"), "Invalid semantic");
Reject(withQuote.Replace("weight: 5", "weight: true"), "Expected Int");
Reject(withQuote.Replace("weight: 5", "height: 5"), "Unknown field");
Reject(withQuote.Replace(", weight: 5", ""), "Missing required");
Reject(withQuote.Replace(quoteCall, quoteCall + ".missing"), "Unknown field");
Reject(quoteImport + withQuote, "different alias");
Reject(withQuote.Replace(quoteImport, ""), "Unknown activity");
Reject(withQuote.Replace("as quote", "as delay"), "different alias");
Check(At(withQuote.Replace(quoteCall, quoteCall + ".|")).Items.Select(i => i.Label).ToHashSet().SetEquals(["cost", "currency", "outcome"]),
    "Output fields on an aliased import");
Check(At(withQuote.Replace("country:", "|country:")).Items.Any(s => s.Label == "weight" && s.Detail == "Int"), "Named field suggestions");
Check(At(withQuote.Replace("quote(", "quo|te(")).Hover!.Contains("1.2.0"), "Resolved activity version");
Check(At(withQuote.Replace("quote(", "quo|te(")).Items.All(x => x.Label != "calculateShippingCost"), "Already aliased");
const string header = """
    // Configure the local host.
    @package("Rates", "1.0.0")
    @feature("Warehouse", { stock: 8, fast: true, key: secret("KEY"), region: env("REGION") })

    """;
var declared = ScriptRequirements.Read(header + withQuote);
Check(declared.Packages["Rates"] == "1.0.0" && declared.Features["Warehouse"]["stock"]!.GetValue<long>() == 8,
    "Read package and typed feature declarations before binding");
Check(declared.Features["Warehouse"]["key"]!["$secret"]!.GetValue<string>() == "KEY" &&
    declared.Features["Warehouse"]["region"]!["$env"]!.GetValue<string>() == "REGION", "Configuration references stay symbolic");
Check(declared.BodyOffset == header.Length && Script.Declarations(header + withQuote).Values.First().At.Line > 3, "Preserve locations");
Check(At(header + "workflow X() { return calc| }").Items.Single(s => s.Label == "calculateShippingCost").ImportAt == header.Length,
    "Automatic imports follow host declarations");
Check(ScriptRequirements.Read(new LanguageService(Contracts.Create()).Format(header + withQuote)).Features.Count == 1, "Format with header");
Reject(header + header + withQuote, "Duplicate package");
Reject(header + """@feature("warehouse") """ + withQuote, "Duplicate feature");
Reject("""@feature("A", { foo: 2, Foo: 4 }) workflow A() {}""", "Duplicate feature setting");
Reject("""@feature("A", { foo: read() }) workflow A() {}""", "feature setting");
Reject("""@package("P", "1.0.0") @trust("yes") workflow X() {}""", "Unknown annotation");
var suggested = At("workflow X() { return calc| }").Items.Single(s => s.Label == "calculateShippingCost");
Check(suggested.ImportText == "import { calculateShippingCost } from \"Shipping\"\n", "Automatic package import");
Check(At("workflow X() { const calculateShippingCost = 2; return calc| }").Items
    .Any(s => s.Insert == "calculateShippingCost2" && s.ImportText!.Contains(" as ")), "Collision-free import");
Check(At("workflow X() { return s| }").Items.Count(s => s.Label == "sum" && s.ImportText!.Contains("Consumer@")) == 2, "Major-specific choices");
Reject("import { sum } from \"Consumer\" workflow X() { return sum() }", "Choose a major");
const string sum = "import { sum } from \"Consumer@1.0.0\" workflow X(): Int { return sum({values: [2,3]}) }";
Check((await Run(sum)).Run.Output!.GetValue<int>() == 12, "Host-provided activity with array, default and scalar result");
Check((await Run(sum.Replace("[2,3]", "[2,3], bonus: 9"))).Run.Output!.GetValue<int>() == 14, "Default override");
Check((await Run("import { sum } from \"Consumer@2.0.0\" workflow X(): String { return sum() }")).Run.Output!.GetValue<string>() == "second major",
    "Explicit major");
Check(Contracts.Create().Unsupported.ContainsKey("Consumer.External@1.0.0"), "Unsupported entry visible");
Reject("import { external } from \"Consumer\" workflow X() { return external() }", "No compatible");
const string construct = """
    import { retry as attempt, upperCase } from "Resilience"
    workflow X() {
        let failures = 0
        attempt({ attempts: 2, delay: 3s }) {
            failures = failures + 1
            parseRelease("bad")
        } exhausted { return upperCase("failed") }
        return "unexpected"
    }
    """;
var guarded = await Run(construct);
Check(guarded.Run.Now == 3000 && guarded.Run.Output!.GetValue<string>() == "FAILED", "Aliased block, child and utility");
Check(At(construct.Replace("exhausted", "|exhausted")).Items.Any(s => s.Label == "exhausted"), "Contextual slot");
Check(At(construct.Replace("attempts:", "|attempts:")).Items.Any(s => s.Label == "delay" && s.Detail == "Duration"), "Block option");
Check(At(construct.Replace("attempt(", "att|empt(")).Hover!.Contains("exhausted"), "Slot documentation");
Reject(construct.Replace("exhausted", "other"), "Unknown slot");
Reject(construct.Replace("2, delay", "0, delay"), "1 to 100");
Reject(construct.Replace("3s", "3"), "Duration");
Reject(construct.Replace("attempts", "count"), "Unknown field");
Reject("import { retry } from \"Resilience\" workflow X() { retry({ attempts: 1, delay: 1s }) }", "child block");
Check(service.Format(service.Format(construct)) == service.Format(construct), "Block formatting");
Check((await Run("workflow X() { const retry = 4; return retry }")).Run.Output!.GetValue<int>() == 4, "No extra reserved words");
string HashWith(Catalog c, string text)
{
    var script = Script.Compile(text,c);
    return WorkflowSources.Fingerprint(script, script.Workflows["X"]);
}
var composedX = grouped.Replace("workflow W", "workflow X");
Check(HashWith(Contracts.Create(), composedX) != HashWith(Contracts.Create(), composedX.Replace("n + n", "n + 1")),
    "The calling workflow fingerprint includes its local activity body");
Check(HashWith(Contracts.Create(), composedX) == HashWith(Contracts.Create(), composedX + " activity Unused() {}"),
    "Unreferenced activities have no effect on workflow releases");
Check(service.Format("workflow X() { return sequence() } activity sequence() { return 1 }").Contains("return sequence()"),
    "Contextual names remain available to calls");
Reject(grouped.Replace("Twice(3)", "Twice(false)"), "Expected Int");
Reject("workflow W() { return A() } activity A() { return missing }", "missing");
// An embedding host opts in to each surface. Existing registrations remain private by default.
using (var app = new ServiceCollection().AddShipping().UseElsaScript(_ => { }).BuildServiceProvider(validateScopes: true))
using (var scope = app.CreateScope())
{
    var provider = scope.ServiceProvider;
    Check(provider.GetRequiredService<HostedCatalog>().Language.Exports.Count == 0, "Default deny activity exposure");
    Check(provider.GetService<WorkflowExposure>() == null && provider.GetService<ScriptMount>() == null, "No implicit dependencies or source mount");
}
var embedded = new ServiceCollection().AddShipping().UseElsaScript(s => s
    .AddDirectory("Workflows").ExposeActivities(d => d.Type == "Shipping.CalculateShippingCost")
    .ExposeWorkflows("default", id => id == "demo.price").AddExtension<Example.Resilience.Resilience>());
using (var app = embedded.BuildServiceProvider(validateScopes: true))
using (var scope = app.CreateScope())
{
    var provider = scope.ServiceProvider;
    var catalog = provider.GetRequiredService<HostedCatalog>().Language;
    Check(provider.GetRequiredService<ScriptMount>().Directory == Path.GetFullPath("Workflows"), "Mount fixed at registration");
    Check(catalog.Exports.Count(e => e.Activity != null) == 1 && catalog.Exports.Any(e => e.Name == "calculateShippingCost"), "Application registry exposure");
    Check(catalog.Exports.Any(e => e.Block != null) && catalog.Exports.Any(e => e.Function != null), "Public extension in application catalog");
    var policy = provider.GetRequiredService<WorkflowExposure>();
    Check(policy.Allows("demo.price") && !policy.Allows("demo.secret"), "Workflow visibility");
}
try { embedded.UseElsaScript(_ => { }); throw new Exception("Duplicate script hosting accepted"); }
catch (InvalidOperationException e) when (e.Message.Contains("already registered")) { count++; }
try { new ServiceCollection().UseElsaScript(s => s.AddDirectory("one").AddDirectory("two")); throw new Exception("Ambiguous mount accepted"); }
catch (InvalidOperationException e) when (e.Message.Contains("one ElsaScript directory")) { count++; }

var baseCatalog = Contracts.Create();
var upgraded = Contracts.Create();
var exported = upgraded.Exports.Single(e => e.Name == "calculateShippingCost");
upgraded.Register(exported with { Version="1.3.0" });
Check(HashWith(baseCatalog, withQuote) != HashWith(upgraded, withQuote), "Resolved version affects release");
var unused = quoteImport + "workflow X() { return 1 }";
Check(HashWith(baseCatalog, unused) == HashWith(upgraded, unused), "Unused package does not affect release");
Check(HashWith(baseCatalog, construct) == HashWith(baseCatalog, service.Format(construct)), "Ignore generated IDs in block fingerprints");
using (var app = new ServiceCollection().AddShipping().BuildServiceProvider(validateScopes: true))
using (var scope = app.CreateScope())
{
    var registry = scope.ServiceProvider.GetRequiredService<Elsa.Activities.IActivityRegistry>();
    var activity = registry.Find("Shipping.CalculateShippingCost", "1.2.0")!.Descriptor;
    var automatic = new HostedCatalog(registry, [], [], ActivityExposure.Discoverable).Language;
    var quoteExport = automatic.Exports.Single();
    Check(quoteExport.Contract == exported.Contract && quoteExport.Version == "1.2.0", "Same exact contract in both hosts");
    Check(automatic.Exclusions[("Shipping", "sendInvoice")].Contains("leaf"), "Waiting activities need an adapter");
    var renamed = new Route(quoteExport with { Name = "price" }, [new("country", 0, "country"), new("weight", 0, "weight")]);
    var adapted = new HostedCatalog(registry, [renamed], [], ActivityExposure.Discoverable).Language;
    Check(adapted.Exports.Single().Name == "price", "Overrides suppress the implicit name");
    var denied = new HostedCatalog(registry, [renamed], [], new(_ => false)).Language;
    Check(denied.Exports.Count == 0 && denied.Exclusions.ContainsKey(("Shipping", "price")), "Policy also applies to overrides");
    var incompatible = new HostedCatalog(registry, [renamed with { Export = renamed.Export with { Version = "1.0.0" } }], [],
        ActivityExposure.Discoverable).Language;
    Check(incompatible.Exports.Count == 0, "A route never silently upgrades to 1.2.0");
    Check(ActivityCatalog.Digest(activity with { Outcomes = ["Standard"] }) != quoteExport.Contract, "Changed contract under the same version");
    var row = JsonNode.Parse("""{"cost":20,"currency":"EUR"}""");
    Check(ActivityCatalog.Project(quoteExport, activity, row, "Standard", null)!["outcome"]!.ToString() == "Standard", "Outcome projection");
    foreach (var (value, outcome) in new[] { (row, "Unknown"), (JsonNode.Parse("""{"cost":"bad","currency":"EUR"}"""), "Standard") })
    {
        try { ActivityCatalog.Project(quoteExport, activity, value, outcome, null); throw new Exception("Invalid result accepted"); }
        catch (InvalidDataException) { count++; }
    }
    var unsafeActivity = activity with { IsTrigger = true };
    try { ActivityCatalog.Describe(unsafeActivity); throw new Exception("Trigger accepted"); }
    catch (NotSupportedException) { count++; }
}
{
    var published = new Catalog();
    var target = new WorkflowContract("checks", "Check", "1.3.0", ["candidate"],
        new Signature(new Shape("String").Array(), new Shape("String")), "abc", "sha256:abc");
    published.Register(target.Export());
    const string caller = "import { Check as qualify } from \"workflow:checks@1.2.0\" workflow Caller() { return qualify(\"4\") }";
    Check(Script.Compile(caller, published).Signatures["Caller"].Result.ToString() == "String[]", "Compatible aliased workflow");
    Script.Compile(caller.Replace("@1.2.0", "@=1.3.0"), published);
    foreach (var text in new[] { caller.Replace("@1.2.0", "@=1.2.0"), caller.Replace("@1.2.0", "@2.0.0"),
        caller.Replace("@1.2.0", "@1.4.0"), caller.Replace("\"4\"", "false") })
    {
        try { Script.Compile(text, published); throw new Exception("Invalid workflow import or argument accepted"); }
        catch (ScriptError) { count++; }
    }
    const string prefix = "workflow Caller() { return Che";
    var assistance = new LanguageService(published);
    Check(assistance.Query(prefix, prefix.Length).Items.Any(i => i.ImportText?.Contains("workflow:checks@1.3.0") == true),
        "Published workflow completion includes a compatible floor");
    Check(assistance.Query(caller, caller.IndexOf("\"4\"")).Signature?.Parameter == "candidate", "Published parameter name");
}
{
    const string unresolved = """
        import { External } from "workflow:missing@1.2.0"
        @id("local") workflow Caller() { return External() }
        """;
    Check(Script.Declarations(unresolved)["Caller"].Id == "local", "Compare a caller even with a missing import");
    var encoded = new WorkflowBundle("elsascript.bundle/1", ["x"], []).Encode();
    Check(WorkflowBundle.Decode(encoded, WorkflowBundle.Digest(encoded)).Roots.Single() == "x", "Exact bundle format and digest");
    var future = new WorkflowBundle("elsascript.bundle/2", ["x"], []).Encode();
    foreach (var (bytes, hash) in new[] { (encoded, "incorrect"), (future, WorkflowBundle.Digest(future)) })
    {
        try { WorkflowBundle.Decode(bytes, hash); throw new Exception("Untrusted or incompatible bundle accepted"); }
        catch (InvalidDataException) { count++; }
    }
}
Console.WriteLine($"Passed {count} assertions on the Native model, fixture host, language and releases.");

internal sealed class TestVersions : IWorkflowVersionProvider
{
    public string Next(Candidate candidate, ReleasedWorkflow? previous) => previous == null ? "1.2.3" : "1.2.4";
}
