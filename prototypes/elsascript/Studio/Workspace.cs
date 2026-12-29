using System.Text.Json.Nodes;
using ElsaScript;
using Kernel.Native;

namespace Innovation.Studio;

internal sealed record EventReply(string Id, System.Text.Json.JsonElement Payload);
internal sealed record Decision(string Task, string Value);
/// <summary>One local user and one trusted, nonrecursive directory or immutable package per process.</summary>
internal sealed class Workspace(string path, bool packaged, bool writable, bool hosted = false) : ScriptFiles(path, writable && !packaged, hosted)
{
    internal const string Example = "OrderDispatch.cs";
    private readonly WorkflowPackage? package = packaged ? WorkflowPackage.Load(path) : null;
    private readonly SemaphoreSlim running = new(1);
    private Session? pending;
    private string? runningFile, runningRevision;

    public object List()
    {
        IEnumerable<string> names = package?.Sources.Keys ?? Names();
        var files = names.Order(StringComparer.Ordinal).AsEnumerable();
        return new { files = (Hosted ? files.Where(IsScript) : package == null ? files.Append(Example) : files).ToArray(),
            hosted = Hosted, writable = Writable, package = package?.Manifest, location = Location };
    }

    public override SourceFile Read(string name)
    {
        if (!Hosted && name == Example)
        {
            using var stream = typeof(OrderDispatch).Assembly.GetManifestResourceStream("ElsaScript.Studio.OrderDispatch.cs")!;
            using var reader = new StreamReader(stream);
            var code = reader.ReadToEnd();
            return new(name, code, WorkflowSources.Revision(code), false);
        }
        if (package != null)
        {
            if (!package.Sources.TryGetValue(name, out var text)) throw new InvalidDataException("Unknown package entry.");
            return new(name, text, WorkflowSources.Revision(text), false);
        }
        return base.Read(name);
    }

    public async Task<object> Run(RunRequest request, Func<object, Task> report)
    {
        var file = Read(request.Name);
        if (request.Revision != file.Revision) throw new RevisionConflict();
        if (!file.Name.EndsWith(".elsa", StringComparison.Ordinal) ||
            package != null && !package.Manifest.Workflows.Any(w => w.File == file.Name && w.Entry == request.Entry))
            throw new InvalidDataException("Select an executable ElsaScript entry.");
        var script = Script.Compile(file.Source, Contracts.Create());
        if (!script.Workflows.ContainsKey(request.Entry)) throw new InvalidDataException("Unknown entry.");
        var session = Session.Create(file.Source, request.Entry, request.Inputs ?? Contracts.Defaults(request.Entry), new());
        await running.WaitAsync();
        try
        {
            if (pending != null) throw new InvalidOperationException("A run is waiting for input. Reload to review it.");
            runningFile = file.Name;
            runningRevision = file.Revision;
            var count = 0;
            string? last = null;
            await session.Pump(async cp =>
            {
                var frames = string.Join(",", cp.Live.Values.Select(p => $"{p.Frame}/{p.Sequence}"));
                if (last == frames || count > 24) return;
                last = frames;
                count++;
                // Observe a real turn before dispatching its pending operations. Only the local UI is paced.
                await report(new { cp.RunId, session.Entry, status = "Running", active = count <= 24 ? Active(session) : [],
                    file = runningFile, revision = runningRevision });
                if (count <= 12) await Task.Delay(cp.Live.Count >= 4 ? 600 : 300);
            });
            return Describe(session);
        }
        finally { running.Release(); }
    }

    public async Task<object> Pending()
    {
        await running.WaitAsync();
        try { return new { run = pending == null ? null : Describe(pending) }; }
        finally { running.Release(); }
    }

    public async Task<object> Resume(EventReply reply)
    {
        await running.WaitAsync();
        try
        {
            var session = pending ?? throw new InvalidDataException("This event wait has expired. Reload to refresh.");
            await session.Resume(reply.Id, reply.Payload);
            return Describe(session);
        }
        finally { running.Release(); }
    }

    public async Task<object> Decide(Decision decision)
    {
        await running.WaitAsync();
        try
        {
            var session = pending ?? throw new InvalidDataException("This approval has expired. Reload to refresh.");
            var task = session.Run.Pending.SingleOrDefault(r => r.Operation == "requestApproval" && session.TaskId(r) == decision.Task)
                ?? throw new InvalidDataException("This approval has expired. Reload to refresh.");
            await session.Decide(decision.Task, task.Text(0), decision.Value);
            return Describe(session);
        }
        finally { running.Release(); }
    }

    private static object[] Active(Session session) => session.Run.Live.Values
        .Select(p => new { p.Name, p.At.Line, p.At.Column }).Distinct().ToArray();

    private object Describe(Session session)
    {
        var task = session.Run.Pending.FirstOrDefault(r => r.Operation == "requestApproval");
        var key = task == null ? null : session.TaskId(task);
        var ev = session.Run.Waits.Values.FirstOrDefault();
        var wait = ev == null ? null : new { ev.Id, ev.Key, ev.Stamp, ev.Description };
        pending = key == null && wait == null ? null : session;
        return new { session.Run.RunId, status = session.Run.Status.ToString(), session.Run.Output, task = key,
            owner = task?.Text(0), report = task?[1], session.World.PeakChecks, session.Entry,
            file = runningFile, revision = runningRevision, active = Active(session), session.Run.Fault,
            wait, virtualMilliseconds = session.Run.Now, registered = session.Run.Invoked.Distinct() };
    }
}
