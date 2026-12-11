using Elsa.Versioning.Calculator;

// Computes every package's version, the affected set and each package's input fingerprint (spec 150), and optionally
// the MSBuild file that packs them (#2080). See README.md.
//
// Usage: dotnet run --project tools/versioning/Elsa.Versioning.Calculator -- \
//          (--record <file> | --record-ref <revision> [--record-path <path>]) [--commit <revision>] [--repo <dir>] [--output <file>] \
//          [--pack-properties <file> --branch <name>] [--force-advance <package-id>[,<package-id>...] --force-reason <text>] \
//          [--dataset auto|committed|derived]
//        dotnet run --project tools/versioning/Elsa.Versioning.Calculator -- \
//          candidate-plan --inputs <file> --source-ref <ref> --ledger-ref <ref> [--repo <dir>]
//          [--pack-inputs <new-dir> | --pack-offline <new-dir> --offline-packages <local-dir>]
//
// Exit codes: 0 computed; 1 a publish gate refused (FR-012 monotonicity, FR-021 forward-only); 2 invalid input or usage.

const string Usage =
    "Usage: (--record <file> | --record-ref <revision> [--record-path <path>]) [--commit <revision>] [--repo <dir>] [--output <file>] " +
    "[--pack-properties <file> --branch <name>] [--force-advance <package-id>[,<package-id>...] --force-reason <text>] " +
    "[--dataset auto|committed|derived]";
const string CandidateUsage = "Usage: candidate-plan --inputs <file> --source-ref <ref> --ledger-ref <ref> [--repo <dir>] " +
    "[--pack-inputs <new-dir> | --pack-offline <new-dir> --offline-packages <local-dir>]";

try
{
    var candidate = args.FirstOrDefault() == "candidate-plan";
    var arguments = candidate ? args[1..] : args;
    var usage = candidate ? CandidateUsage : Usage;
    var options = new Dictionary<string, string>(StringComparer.Ordinal);
    for (var index = 0; index < arguments.Length; index += 2)
    {
        var option = arguments[index];
        var known = candidate
            ? option is "--inputs" or "--source-ref" or "--ledger-ref" or "--repo" or "--pack-inputs" or "--pack-offline" or "--offline-packages"
            : option is "--record" or "--record-ref" or "--record-path" or "--commit" or "--repo" or "--output" or "--pack-properties" or "--branch"
                or "--force-advance" or "--force-reason" or "--dataset";
        if (!known || index + 1 >= arguments.Length)
            throw new ArgumentException($"Unexpected argument '{option}'. {usage}");
        if (!options.TryAdd(option, arguments[index + 1]))
            throw new ArgumentException($"{option} was given twice. {usage}");
    }

    var repository = options.GetValueOrDefault("--repo") ?? Directory.GetCurrentDirectory();
    if (candidate)
    {
        string Required(string name) => options.GetValueOrDefault(name) is { Length: > 0 } value ? value
            : throw new ArgumentException($"Candidate planning needs {name}. {CandidateUsage}");
        var packInputs = options.GetValueOrDefault("--pack-inputs");
        var packOutput = options.GetValueOrDefault("--pack-offline");
        var offlinePackages = options.GetValueOrDefault("--offline-packages");
        if ((packOutput is null) != (offlinePackages is null) || (packInputs is not null && packOutput is not null))
            throw new ArgumentException("Supply --pack-offline <new-dir> with --offline-packages <local-dir>, or use --pack-inputs alone.");
        var offlineGit = new GitRepository(repository, exactLocalObjects: true);
        Console.Out.Write(CandidatePlanCommand.Run(offlineGit, Required("--inputs"), Required("--source-ref"), Required("--ledger-ref"),
            packInputs ?? packOutput, offlinePackages));
        return 0;
    }

    if (options.ContainsKey("--pack-properties") != options.ContainsKey("--branch"))
        throw new ArgumentException($"--pack-properties and --branch go together: the branch chooses the packages' prerelease label. {Usage}");

    if (options.ContainsKey("--force-advance") != options.ContainsKey("--force-reason"))
        throw new ArgumentException($"--force-advance and --force-reason go together: the output records why each named package advances. {Usage}");

    var git = new GitRepository(repository);
    var record = (options.GetValueOrDefault("--record"), options.GetValueOrDefault("--record-ref")) switch
    {
        ({ } file, null) when !options.ContainsKey("--record-path") => PublishedVersions.Load(file),
        (null, { } revision) => PublishedVersions.Load(git, revision, options.GetValueOrDefault("--record-path") ?? PublishedVersions.DefaultPath),
        _ => throw new ArgumentException($"Name the last-published record with exactly one of --record or --record-ref. {Usage}")
    };

    // Rendered before anything is written, so a branch that makes no label leaves neither output behind.
    var forced = options.TryGetValue("--force-advance", out var forcedIds) ? ForcedAdvance.Parse(forcedIds, options["--force-reason"]) : null;
    // Where each commit's dependency map comes from (spec 259): auto unless comparing the committed and derived maps.
    var source = options.GetValueOrDefault("--dataset") switch
    {
        null or "auto" => DatasetSource.Auto,
        "committed" => DatasetSource.Committed,
        "derived" => DatasetSource.Derived,
        var other => throw new ArgumentException($"--dataset takes auto, committed or derived, not '{other}'. {Usage}")
    };
    var computation = VersionCalculator.Compute(git, options.GetValueOrDefault("--commit") ?? "HEAD", record, forced, source);
    var packProperties = options.TryGetValue("--pack-properties", out var packPropertiesFile) ? PackProperties.Render(computation, options["--branch"]) : null;

    var json = computation.ToJson();
    if (options.GetValueOrDefault("--output") is { } output)
        File.WriteAllText(output, json);
    else
        Console.Out.Write(json);

    if (packProperties is not null)
        File.WriteAllText(packPropertiesFile!, packProperties);

    return 0;
}
catch (VersionGateException exception)
{
    Console.Error.WriteLine(exception.Message);
    return 1;
}
catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or IOException)
{
    Console.Error.WriteLine(exception.Message);
    return 2;
}
