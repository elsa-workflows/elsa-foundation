using System.Diagnostics;
using System.Reflection;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using ElsaScript;
using ElsaScript.Hosting;

namespace ElsaScript.Cli;

internal sealed record Manifest
{
    public Dictionary<string, string> Packages { get; init; } = [];
    public Dictionary<string,JsonObject> Features { get; init; } = [];
    public string[] Activities { get; init; } = [];
    public string Workflows { get; init; } = ".";
    public string Storage { get; init; } = ".elsa";
    public string[] JsonFiles { get; init; } = [];
    public Dictionary<string, JsonObject> Inputs { get; init; } = [];
}

internal sealed record PackageLock(string Format, JsonElement Nuget, SortedDictionary<string,string> Assemblies);
internal sealed partial class Project
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false, RespectNullableAnnotations = true
    };
    public Manifest Settings { get; }
    public string Root { get; }
    public string Folder { get; }
    public string State { get; }
    private readonly string manifest;
    private string LockFile => SingleFile == null ? Path.Join(Root, "elsascript.lock.json") : Path.Join(State, "lock.json");
    private string Portable => Path.Join(Root, SingleFile + ".lock.json");
    private string Profile => Path.Join(State, "requirements.json");
    private string Libraries => Path.Join(State, "libraries");
    private string Trust => Path.Join(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        ".elsascript", "trusted", Hash(SingleFile == null ? Root : State));
    private static string Hash(string data) => Hash(Encoding.UTF8.GetBytes(data));
    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    public Project(Command command)
    {
        var directory = command.Get("--project");
        Root = CanonicalDirectory(Path.GetFullPath(directory ?? "."));
        if (!Directory.Exists(Root)) throw new DirectoryNotFoundException($"Project directory not found: {Root}");
        var path = Path.Join(Root, "elsascript.json");
        manifest = File.Exists(path) ? File.ReadAllText(path) : "{}";
        Settings = JsonSerializer.Deserialize<Manifest>(manifest, Json) ?? throw new InvalidDataException("Expected a project object.");
        Folder = Resolve(Settings.Workflows);
        State = Resolve(Settings.Storage);
        var target = command.Name is "test" or "run" or "check" or "studio" or "restore" or "requirements" or "init" or "forget"
            ? command.Target : null;
        if (target != null)
        {
            var file = Source(target);
            var stored = Path.Join(Path.GetDirectoryName(file), ".elsa", "files", Path.GetFileName(file), "requirements.json");
            var reopen = command.Name == "studio" && File.Exists(stored);
            var header = reopen ? null : ScriptRequirements.Read(File.ReadAllText(file));
            if (reopen || header is { IsEmpty: false })
            {
                if (File.Exists(path) || File.Exists(Path.Join(Path.GetDirectoryName(file), "elsascript.json")))
                    throw new InvalidDataException("Choose inline requirements or elsascript.json. Do not mix the two.");
                if (new FileInfo(file).LinkTarget != null) throw new InvalidDataException("Use the original script path.");
                Root = Folder = Path.GetDirectoryName(file)!;
                SingleFile = Path.GetFileName(file);
                State = Path.Join(Root, ".elsa", "files", SingleFile);
                // Reopen against the approved host even when the editor saved a changed or incomplete header.
                manifest = reopen ? File.ReadAllText(Profile) : JsonSerializer.Serialize(FromHeader(header!), Json);
                Settings = JsonSerializer.Deserialize<Manifest>(manifest, Json) ?? throw new InvalidDataException("Invalid stored requirements.");
            }
        }
        else if (!File.Exists(path))
        {
            var selected = command.Get("--file");
            if (selected != null)
            {
                var file = Path.GetFullPath(selected, Root);
                Root = Folder = CanonicalDirectory(Path.GetDirectoryName(file)!);
                SingleFile = Path.GetFileName(file);
                if (!SingleFile.EndsWith(".elsa", StringComparison.Ordinal)) throw new InvalidDataException("Select an .elsa source.");
            }
            else if (Directory.Exists(Path.Join(State, "files")) && !Directory.Exists(Path.Join(State, "live")))
            {
                var choices = Directory.EnumerateDirectories(Path.Join(State, "files"), "*.elsa")
                    .Where(dir => File.Exists(Path.Join(dir, "requirements.json"))).ToArray();
                if (choices.Length > 1) throw new InvalidDataException("Select a standalone workspace with --file FILE.elsa.");
                if (choices.Length == 1) SingleFile = Path.GetFileName(choices[0]);
            }
            if (SingleFile != null)
            {
                State = Path.Join(Root, ".elsa", "files", SingleFile);
                if (!File.Exists(Profile)) throw new InvalidDataException("Run or restore this script first.");
                manifest = File.ReadAllText(Profile);
                Settings = JsonSerializer.Deserialize<Manifest>(manifest, Json) ?? throw new InvalidDataException("Invalid stored requirements.");
            }
        }
        else if (command.Has("--file")) throw new InvalidDataException("Use --project for manifest projects.");
        if (Settings.Features.Count != 0 && Settings.Packages.Count == 0)
            throw new InvalidDataException("Declare a package providing the requested features.");
        if (Settings.Features.Keys.Distinct(StringComparer.OrdinalIgnoreCase).Count() != Settings.Features.Count)
            throw new InvalidDataException("Select each feature once.");
        if (State == Root || State == Folder) throw new InvalidDataException("Use a separate storage directory.");
        if (Settings.Packages.Keys.Distinct(StringComparer.OrdinalIgnoreCase).Count() != Settings.Packages.Count)
            throw new InvalidDataException("Package IDs must be unique regardless of case.");
        if (Settings.Packages.Count == 0 && File.Exists(LockFile))
            throw new InvalidDataException("A locked project needs its original package manifest.");
        foreach (var (id, version) in Settings.Packages)
            if (!Regex.IsMatch(id, @"\A[A-Za-z0-9][A-Za-z0-9._-]*\z") ||
                !Regex.IsMatch(version, @"\A[0-9]+\.[0-9]+\.[0-9]+(?:-[A-Za-z0-9.-]+)?\z"))
                throw new InvalidDataException($"Use an exact package version for {id}.");
    }

    // A shell's physical working directory and --project through a symlink must share trust and run identity.
    private static string CanonicalDirectory(string path, int depth = 0)
    {
        if (depth > 40) throw new IOException("Too many directory links.");
        var current = Path.GetPathRoot(path)!;
        foreach (var part in path[current.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            var next = new DirectoryInfo(Path.Join(current, part));
            current = next.LinkTarget == null ? next.FullName :
                CanonicalDirectory(next.ResolveLinkTarget(true)!.FullName, depth + 1);
        }
        return current;
    }

    private string Resolve(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || Path.IsPathRooted(value) || value.Split('/', '\\').Contains(".."))
            throw new InvalidDataException("Project directories must be relative to the project root.");
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(value, Root));
    }

    public string Source(string file)
    {
        if (SingleFile != null) return Path.Join(Root, SingleFile);
        var mounted = Path.GetFullPath(file, Folder);
        var path = (file == Path.GetFileName(file) && File.Exists(mounted)) || !File.Exists(file)
            ? mounted : Path.GetFullPath(file);
        if (!path.EndsWith(".elsa", StringComparison.Ordinal) || !File.Exists(path))
            throw new FileNotFoundException($"Expected an existing .elsa file: {file}");
        return Path.Join(CanonicalDirectory(Path.GetDirectoryName(path)!), Path.GetFileName(path));
    }

    public string LocalId(string path, string entry) =>
        "local." + Hash(Path.GetRelativePath(Folder, Path.GetFullPath(path, Folder)) + "\n" + entry)[..24];
    private string Stamp(string serialized) => Hash(Root + "\n" + manifest + "\n" + serialized);

    // Restore in a new directory with one explicit NuGet source. The lock travels with source, trust does not.
    private async Task<string> RestoreAsync(string source, string? approved, CancellationToken token)
    {
        if (Settings.Packages.Count == 0) throw new InvalidOperationException("Declare packages in elsascript.json before restoring.");
        var temp = Directory.CreateTempSubdirectory("elsascript-restore-").FullName;
        try
        {
            var cache = Path.Join(temp, "packages");
            var spec = new XElement("Project", new XAttribute("Sdk", "Microsoft.NET.Sdk"),
                new XElement("PropertyGroup", new XElement("TargetFramework", "net10.0")),
                new XElement("ItemGroup", new XElement("FrameworkReference", new XAttribute("Include", "Microsoft.AspNetCore.App")),
                    Settings.Packages.Select(pair => new XElement("PackageReference", new XAttribute("Include", pair.Key),
                        new XAttribute("Version", "[" + pair.Value + "]")))));
            spec.Save(Path.Join(temp, "Project.csproj"));
            File.WriteAllText(Path.Join(temp, "NuGet.Config"), "<configuration><packageSources><clear /></packageSources></configuration>");
            var original = File.Exists(LockFile) ? File.ReadAllText(LockFile) : null;
            if (SingleFile != null && File.Exists(Portable))
            {
                var portable = File.ReadAllText(Portable);
                if (original != null && original != portable) throw new InvalidDataException("The portable lock conflicts with the local lock.");
                original = portable;
            }
            if (approved != null && original != null && approved != original)
                throw new InvalidDataException("Lock differs from your automatic installation approval.");
            original ??= approved;
            var locked = original != null ? ReadLock(original) : null;
            var nuget = Path.Join(temp, "packages.lock.json");
            if (locked != null) File.WriteAllText(nuget, locked.Nuget.GetRawText());
            var start = new ProcessStartInfo("dotnet")
            {
                WorkingDirectory = temp, RedirectStandardOutput = true, RedirectStandardError = true,
                ArgumentList = { "restore", "Project.csproj", "--configfile", "NuGet.Config", "--source", source,
                    "--packages", cache, "--use-lock-file", "-p:NuGetAudit=false", "-v:q" }
            };
            if (locked != null) start.ArgumentList.Add("--locked-mode");
            using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start the .NET SDK.");
            var output = process.StandardOutput.ReadToEndAsync(token);
            var errors = process.StandardError.ReadToEndAsync(token);
            using var stop = token.Register(() => { if (!process.HasExited) process.Kill(true); });
            await process.WaitForExitAsync(token);
            if (process.ExitCode != 0) throw new InvalidDataException("Package restore failed. " + (await output + await errors).Trim());

            var assets = JsonNode.Parse(File.ReadAllText(Path.Join(temp, "obj", "project.assets.json")))!;
            var shared = JsonNode.Parse(File.ReadAllText(Path.Join(AppContext.BaseDirectory, "ElsaScript.Cli.deps.json")))!["libraries"]!.AsObject()
                .Select(p => p.Key.Split('/')).ToDictionary(p => p[0], p => p[1], StringComparer.OrdinalIgnoreCase);
            var files = new Dictionary<string,byte[]>(StringComparer.OrdinalIgnoreCase);
            var hashes = new SortedDictionary<string,string>(StringComparer.Ordinal);
            foreach (var (name, library) in assets["targets"]!["net10.0"]!.AsObject())
            {
                var parts = name.Split('/');
                if (shared.TryGetValue(parts[0], out var version))
                {
                    if (parts[1] != version) throw new InvalidDataException($"The tool provides {parts[0]} {version}, not {parts[1]}.");
                    continue;
                }
                if (library!["native"] != null || library["runtimeTargets"] != null)
                    throw new InvalidDataException($"Only portable managed extensions are supported: {name}.");
                if (library["runtime"] is not JsonObject runtime) continue;
                foreach (var (asset, _) in runtime.Where(a => a.Key.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)))
                {
                    var path = Path.Join(cache, assets["libraries"]![name]!["path"]!.GetValue<string>(), asset);
                    var file = Path.GetFileName(asset);
                    if (File.Exists(Path.Join(AppContext.BaseDirectory, file)) || files.ContainsKey(file))
                        throw new InvalidDataException($"Duplicate runtime assembly {file}.");
                    var bytes = File.ReadAllBytes(path);
                    files.Add(file, bytes);
                    hashes.Add(file, Hash(bytes));
                }
            }
            if (files.Count == 0) throw new InvalidDataException("No managed extension assemblies were resolved.");
            if (locked != null && !locked.Assemblies.SequenceEqual(hashes)) throw new InvalidDataException("Extension bytes differ from the lock file.");
            var data = locked == null ? JsonSerializer.Serialize(new PackageLock("elsascript/1",
                JsonSerializer.Deserialize<JsonElement>(File.ReadAllText(nuget)), hashes), Json) + "\n" : original!;
            Directory.CreateDirectory(Libraries);
            foreach (var (name, bytes) in files) AtomicWrite(Path.Join(Libraries, name), bytes);
            if (!File.Exists(LockFile)) AtomicWrite(LockFile, Encoding.UTF8.GetBytes(data));
            return data;
        }
        finally { Directory.Delete(temp, true); }
    }

    private static void AtomicWrite(string file, byte[] bytes)
    {
        var temp = file + "." + Guid.NewGuid().ToString("N");
        try { File.WriteAllBytes(temp, bytes); File.Move(temp, file, true); }
        finally { File.Delete(temp); }
    }

    private static PackageLock ReadLock(string data) =>
        JsonSerializer.Deserialize<PackageLock>(data, Json) is { Format: "elsascript/1" } value
            ? value : throw new InvalidDataException("Unknown ElsaScript lock format.");

    public Plugins Load()
    {
        if (Settings.Packages.Count == 0) return new([], [], [], []);
        if (!File.Exists(LockFile) || !Restored && !File.Exists(Trust))
            throw new InvalidOperationException("Review this project and run restore --source DIR --trust first.");
        var text = File.ReadAllText(LockFile);
        if (Restored ? text != restoredLock : File.ReadAllText(Trust) != Stamp(text)) throw new InvalidDataException("Manifest or lock changed. Review it and restore explicitly.");
        var files = new Dictionary<string,byte[]>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, digest) in ReadLock(text).Assemblies)
        {
            if (name != Path.GetFileName(name) || !name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Invalid extension filename.");
            var file = Path.Join(Libraries, name);
            var bytes = File.Exists(file) ? File.ReadAllBytes(file) : null;
            if (bytes == null || Hash(bytes) != digest)
                throw new InvalidDataException($"Missing or changed {name}. Restore the locked packages.");
            files.Add(Path.GetFileNameWithoutExtension(name), bytes);
        }
        var context = new ExtensionContext(files);
        var types = files.Keys.SelectMany(name => context.LoadFromAssemblyName(new AssemblyName(name)).GetExportedTypes())
            .Where(t => !t.IsAbstract && !t.ContainsGenericParameters).ToArray();
        return Plugins.Bind(types, Settings);
    }

    private sealed class ExtensionContext(Dictionary<string,byte[]> files) : AssemblyLoadContext
    {
        protected override Assembly? Load(AssemblyName name) =>
            files.TryGetValue(name.Name!, out var bytes) ? LoadFromStream(new MemoryStream(bytes)) : null;
    }
}
