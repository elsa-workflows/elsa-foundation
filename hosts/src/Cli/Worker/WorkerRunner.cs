using System.Reflection;
using System.Text.Json;

namespace Elsa.Cli.Worker;

/// <summary>
/// One command, end to end, inside the host's own dependency closure: resolve what the host pins, load what
/// it would load, and hand the question to the host's own tooling entry point.
/// </summary>
/// <remarks>
/// Everything this type adds to that entry point is the part the entry point deliberately cannot do:
/// it can observe neither a <c>.deps.json</c> nor a <c>.nupkg</c>, so a module's package id and
/// version, the engine's, and where each was read from are established here and stated to it.
/// </remarks>
internal static class WorkerRunner
{
    private const string SqliteProvider = "Sqlite";

    /// <summary>The key <c>HostMigrationSettings</c> read the bound from, named in the warning for a build that drops it.</summary>
    private const string HostMigrationSettingsKey = "Elsa:Persistence:EntityFramework:Migrate:SqliteMigrationLockStaleAfter";

    /// <summary>
    /// How a host whose modules arrive as packages gets its provider engine onto disk. Every
    /// EF module package declares the <c>ef-provider</c> capability in its <c>nuplane.json</c>, so the host
    /// picks one option and Nuplane acquires that package as a root of its own; naming the engine package
    /// explicitly in the closure still works, and still wins when both are present.
    /// </summary>
    private static readonly string PackageHostedEngine =
        $"A host whose modules arrive as packages selects its provider engine with '{HostCapabilitySelection.Key}', " +
        "set to one of Sqlite, SqlServer, PostgreSql or MySql; naming the engine package as an explicit root in the " +
        "host's package closure also works, and wins over the selection. See docs/foundation-host-feeds.md.";

    /// <summary>
    /// The tool's own version, named only in the refusal that reports a host pinning a persistence build
    /// too old to have an entry point. It never reaches an artifact.
    /// </summary>
    private static string ToolVersion =>
        typeof(WorkerRunner).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion is { } version
            ? version.Split('+')[0]
            : typeof(WorkerRunner).Assembly.GetName().Version?.ToString() ?? "unknown";

    public static async Task<WorkerResponse> RunAsync(WorkerRequest request, CancellationToken cancellationToken)
    {
        if (request.Command == WorkerCommands.InspectCandidate)
            return await RunCandidateAsync(request, cancellationToken);
        try
        {
            return await ExecuteAsync(request, cancellationToken);
        }
        catch (WorkerRefusal refusal)
        {
            return refusal.ToResponse();
        }
        // A cancelled run is not a failed one: reporting the operator's own Ctrl-C as a resolution failure
        // would claim an artifact was refused when it was simply never produced.
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception failure) when (IsNonFatal(failure))
        {
            return new()
            {
                ExitCode = ToolExitCode.ResolutionFailure,
                Error = new() { Code = "worker-internal-error", Message = $"{failure.GetType().Name}: {failure.Message}" }
            };
        }
    }

    internal static Task<WorkerResponse> RunCandidateAsync(WorkerRequest request, CancellationToken cancellationToken) =>
        new CandidateWorkerOperation(ExecuteCandidateAsync).RunAsync(request, cancellationToken);

    internal static Task<WorkerResponse> RunCandidateEnvironmentAsync(
        CandidateEnvironmentWorkerRequestV2 request, CancellationToken cancellationToken) =>
        new CandidateEnvironmentWorkerOperation(ExecuteCandidateEnvironmentAsync).RunAsync(request, cancellationToken);

    private static async Task<WorkerResponse> ExecuteCandidateAsync(WorkerRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var closure = await PrepareCandidateClosureAsync(
            request.HostDirectory!, request.HostName!, request.DepsFile!, request.PackageRoots, cancellationToken);
        var directory = closure.Directory;
        var name = closure.Name;
        var observation = closure.Observation;
        HostClosure.LoadHostAssembly(directory, name);
        var persistence = HostClosure.LoadPersistence(closure.Deps, closure.Packages);
        var operation = ToolingEntryPoint.ResolveCandidateInspection(persistence);
        cancellationToken.ThrowIfCancellationRequested();
        observation.VerifyUnchanged();
        return await ToolingEntryPoint.InvokeCandidateInspectionAsync(operation, name, directory, request.Candidate!, cancellationToken);
    }

    private static async Task<WorkerResponse> ExecuteCandidateEnvironmentAsync(
        CandidateEnvironmentWorkerRequestV2 request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var closure = await PrepareCandidateClosureAsync(
            request.HostDirectory!, request.HostName!, request.DepsFile!, request.PackageRoots!, cancellationToken);
        var directory = closure.Directory;
        var name = closure.Name;
        var observation = closure.Observation;
        var hostAssembly = HostClosure.LoadHostAssemblyForInspection(directory, name);
        Assembly persistence;
        try
        {
            persistence = HostClosure.LoadPersistence(closure.Deps, closure.Packages);
        }
        catch (WorkerRefusal refusal) when (refusal.Code == "host-persistence-missing")
        {
            throw WorkerRefusal.Resolution("candidate-capability-unavailable",
                "The selected host has no complete candidate inspection capability.");
        }

        // Capability negotiation is deliberately before enrollment. An old or partial persistence assembly
        // cannot be enrolled through the legacy API, and never gets a fallback operation.
        var operation = ToolingEntryPoint.ResolveCandidateEnvironmentInspection(persistence);
        ToolingEntryPoint.ValidateCandidateEnvironmentEnrollment(hostAssembly, persistence);

        cancellationToken.ThrowIfCancellationRequested();
        observation.VerifyUnchanged();
        return await ToolingEntryPoint.InvokeCandidateEnvironmentInspectionAsync(
            operation, name, directory, request.Candidate!, request.EnvironmentInput!, cancellationToken);
    }

    private sealed record CandidateClosureState(
        string Directory,
        string Name,
        HostDepsFile Deps,
        NuplanePackageSet Packages,
        CandidateClosureObservation Observation);

    /// <summary>Prepares one observed installed closure for either candidate lane without choosing its host API.</summary>
    private static async Task<CandidateClosureState> PrepareCandidateClosureAsync(
        string hostDirectory,
        string hostName,
        string depsFile,
        IReadOnlyList<string> packageRoots,
        CancellationToken cancellationToken)
    {
        var directory = Path.GetFullPath(hostDirectory);
        var name = hostName;
        if (name.Length > 128 || name.Length == 0 ||
            !(char.IsAsciiLetter(name[0]) || name[0] == '_') ||
            name.Any(character => !(char.IsAsciiLetterOrDigit(character) || character is '_' or '-' or '.')))
            throw WorkerRefusal.Resolution("candidate-host-unavailable", "The compiled host layout is invalid.");
        var depsPath = Path.Join(directory, name + ".deps.json");
        if (!(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal)
            .Equals(Path.GetFullPath(depsFile), depsPath))
            throw WorkerRefusal.Resolution("candidate-host-unavailable", "The compiled host layout is invalid.");

        var observation = new CandidateClosureObservation();
        var depsBytes = File.ReadAllBytes(depsPath);
        HostDepsFile deps;
        try
        {
            observation.ObserveCapturedFile(depsPath, depsBytes);
            deps = HostDepsFile.ReadCaptured(depsBytes);
        }
        finally
        {
            // ReadCaptured materializes only parsed package facts; it retains no reference to this byte array.
            Array.Clear(depsBytes);
        }

        observation.ObserveFile(Path.Join(directory, name + ".runtimeconfig.json"), required: true);
        observation.ObserveFile(Path.Join(directory, name + ".dll"), required: true);
        observation.VerifyUnchanged();

        // The same loader decides its state/probe route and observes the selected install metadata before loading.
        var packages = await NuplanePackageSet.LoadAsync(packageRoots, directory, cancellationToken, observation);
        if (packages.Failures.Count != 0)
            throw WorkerRefusal.Resolution("candidate-package-unavailable", "The selected host package closure could not be loaded.");
        HostClosure.Preload(deps);
        return new(directory, name, deps, packages, observation);
    }

    /// <summary>
    /// True for anything worth reporting as a resolution failure; false for the handful of CLR exceptions
    /// that mean the process itself is no longer trustworthy, which must propagate rather than be swallowed
    /// into a tidy JSON response. Candidate mode separately treats BadImageFormatException as an
    /// invalid selected host closure; it does not relax classification of process-trust failures.
    /// </summary>
    internal static bool IsNonFatal(Exception failure) => failure is not (
        OutOfMemoryException or
        StackOverflowException or
        AccessViolationException or
        AppDomainUnloadedException or
        BadImageFormatException or
        CannotUnloadAppDomainException or
        ThreadAbortException);

    private static async Task<WorkerResponse> ExecuteAsync(WorkerRequest request, CancellationToken cancellationToken)
    {
        var command = Validate(request);
        var deps = HostDepsFile.Read(request.DepsFile!);
        // Opt-in, and the only step in this worker that may write under the host's directories. It runs
        // before the set is read, because what it writes is exactly what the read then finds; without
        // --restore it does nothing at all and no other flag sets it.
        await HostPackageRestore.RunAsync(request, deps, cancellationToken);
        var packages = await NuplanePackageSet.LoadAsync(request.PackageRoots, request.HostDirectory!, cancellationToken);
        foreach (var failure in packages.Failures.OrderBy(entry => entry.Key, StringComparer.Ordinal))
            Console.Error.WriteLine($"warning: package '{failure.Key}' could not be loaded: {failure.Value}");

        HostClosure.Preload(deps);
        var persistence = HostClosure.LoadPersistence(deps, packages);
        var persistenceName = HostClosure.PersistenceNamespace(persistence);
        var pinnedVersion = deps.ForAssembly(persistenceName)?.Version;
        var tooling = ToolingEntryPoint.Resolve(persistence, pinnedVersion, ToolVersion);

        if (request.ContextSource is not null)
        {
            if (!tooling.SupportsConfigurationContext)
                throw WorkerRefusal.Resolution("context-capability-unavailable",
                    "The selected host has no complete persistence configuration-context API.");
            HostClosure.LoadHostAssembly(request.HostDirectory!, request.HostName!);
            return await ExecuteExplicitContextAsync(tooling, request, command, deps, packages, cancellationToken);
        }

        if (tooling.SupportsConfigurationContext)
        {
            HostClosure.LoadHostAssembly(request.HostDirectory!, request.HostName!);
            var inspected = await InspectUnselectedHostAsync(tooling, request, cancellationToken);
            if (inspected is not null)
                return inspected;
        }
        else if (HostResourceHints.Exist(request.HostDirectory!, request.Environment!))
        {
            throw WorkerRefusal.Resolution("context-capability-unavailable",
                "The selected host has persistence resource configuration but no complete context API to inspect it.");
        }

        if (command == WorkerCommands.List)
            return await Respond(tooling, new { version = 1, command, selection = Selection(request.Selection), shells = Shells(request) }, cancellationToken);

        var provider = tooling.CanonicalProvider(request.Provider ?? throw WorkerRefusal.Usage("invalid-request", $"'{command}' needs a provider."));

        // The host's own engine selection, stated to the tooling entry point rather than acted on here: the
        // comparison with --provider belongs beside the per-feature one, in the one place that owns the
        // provider-disagreement refusal.
        var capabilitySelection = HostCapabilitySelection.Find(request, deps);
        if (capabilitySelection is not null && !tooling.SupportsCapabilitySelection)
        {
            throw ToolingEntryPoint.CapabilitySelectionUnsupported(
                capabilitySelection, pinnedVersion, ToolVersion, persistenceName);
        }

        // SQLite cannot be scripted idempotently, and that refusal belongs to the one place that owns its
        // message. Checking for an engine first would answer a different question (exit 3, "no engine") for
        // a request that is refused outright (exit 2) whether the engine is there or not. The selection
        // still travels: the same place also owns the one refusal that outranks the SQLite rule, because a
        // host whose closure selects PostgreSql was never a SQLite host at all.
        if (command == WorkerCommands.Script && provider == SqliteProvider)
            return await Respond(tooling, ScriptRequest(request, provider, [], Unused(), capabilitySelection), cancellationToken);

        // `apply`, `validate` and `post-migrate` open the database directly and write no manifest, so none
        // of them needs the provider engine's package facts `ResolveEngine` exists to establish —
        // the host's own tooling entry point already refuses a provider engine it cannot bind, the same
        // way it does for every other command.
        // `hold`, `release` and `status` carry what they act on besides; the field travels only with them, so a host
        // built before they existed still reads every other command's request exactly as it did.
        if (WorkerCommands.IsFinalization(command))
        {
            return await Respond(
                tooling,
                new
                {
                    version = 1,
                    command,
                    provider,
                    schema = request.Schema,
                    selection = Selection(request.Selection),
                    shells = Shells(request),
                    capabilitySelection,
                    skewAllowance = tooling.SupportsSkewAllowance ? request.SkewAllowance : null,
                    finalization = request.Finalization is { } finalization
                        ? new { family = finalization.Family, version = finalization.Version, reason = finalization.Reason, @operator = finalization.Operator }
                        : null,
                    connection = ResolveConnection(request)
                },
                cancellationToken);
        }

        if (WorkerCommands.OpensDatabase(command))
        {
            return await Respond(
                tooling,
                new
                {
                    version = 1,
                    command,
                    provider,
                    schema = request.Schema,
                    selection = Selection(request.Selection),
                    shells = Shells(request),
                    capabilitySelection,
                    sqliteMigrationLockStaleAfter = SqliteMigrationLockStaleAfter(tooling, request, Console.Error),
                    connection = ResolveConnection(request)
                },
                cancellationToken);
        }

        var engine = ResolveEngine(tooling, provider, deps, packages, request);
        if (command == WorkerCommands.Plan)
        {
            return await Respond(
                tooling,
                new
                {
                    version = 1,
                    command,
                    provider,
                    schema = request.Schema,
                    selection = Selection(request.Selection),
                    shells = Shells(request),
                    capabilitySelection
                },
                cancellationToken);
        }

        var (listed, listing) = await ListModulesAsync(tooling, request, cancellationToken);
        if (listing is not null)
            return listing;

        return await Respond(
            tooling,
            ScriptRequest(request, provider, ModulePackages(listed, deps, packages), engine, capabilitySelection),
            cancellationToken);
    }

    /// <summary>
    /// The host's SQLite migration lock bound as the request field carries it, or <see langword="null"/> when the host configures none,
    /// or when its persistence build predates the field: the closed contract would refuse it, so it is left out, and the operator is told
    /// that <c>apply</c> waits that build's default instead.
    /// </summary>
    internal static string? SqliteMigrationLockStaleAfter(ToolingEntryPoint tooling, WorkerRequest request, TextWriter warnings)
    {
        if (request.SqliteMigrationLockStaleAfter is not { } bound)
            return null;
        if (tooling.SupportsSqliteMigrationLockStaleAfter)
            return bound.ToString("c", System.Globalization.CultureInfo.InvariantCulture);

        warnings.WriteLine(
            $"warning: this host's persistence build predates the SQLite migration lock bound, so '{HostMigrationSettingsKey}' = {bound} is not " +
            "sent and apply waits that build's default for a SQLite migration lock; upgrade the host's Elsa.Persistence.EntityFrameworkCore to honour it.");
        return null;
    }

    internal static async Task<WorkerResponse> ExecuteExplicitContextAsync(
        ToolingEntryPoint tooling,
        WorkerRequest request,
        string command,
        HostDepsFile deps,
        NuplanePackageSet packages,
        CancellationToken cancellationToken)
    {
        var descriptor = ContextDescriptor(request, request.ContextVersion, request.ContextSource, request.Shell, explicitSelection: true);
        var context = tooling.CreateConfigurationContext(descriptor, cancellationToken);
        try
        {
            if (command == WorkerCommands.Script)
            {
                var provider = tooling.CanonicalProvider(request.Provider ?? throw WorkerRefusal.Usage(
                    "invalid-request", "'script' needs a provider."));
                var engine = Unused();
                object[] modulePackages = [];
                if (provider != SqliteProvider)
                {
                    var (listExitCode, listResponse, _) = await tooling.InvokeConfigurationContextAsync(context,
                        new { version = 2, command = WorkerCommands.List, selection = Selection(request.Selection), resource = request.Resource },
                        WorkerCommands.List, cancellationToken);
                    if (listExitCode != ToolExitCode.Success)
                        return new WorkerResponse { ExitCode = listExitCode, Tooling = listResponse };
                    var modules = listResponse.GetProperty("list").GetProperty("modules").EnumerateArray()
                        .Select(module => (Module: module.GetProperty("module").GetString()!,
                            Assembly: module.GetProperty("assembly").GetString()!)).ToArray();
                    try
                    {
                        engine = ResolveEngine(tooling, provider, deps, packages, request);
                        modulePackages = ModulePackages(modules, deps, packages);
                    }
                    catch (WorkerRefusal refusal) when (refusal.Code is
                               "provider-engine-unavailable" or "packages-never-reconciled" or "package-metadata-missing")
                    {
                        throw WorkerRefusal.Resolution(refusal.Code, refusal.Code switch
                        {
                            "packages-never-reconciled" => "The selected host's package set has not been reconciled; start the host or use --restore.",
                            "package-metadata-missing" => "The selected modules have no complete package metadata in this host closure.",
                            _ => "The selected provider engine is unavailable in this host closure."
                        });
                    }
                }

                var (scriptExitCode, scriptResponse, _) = await tooling.InvokeConfigurationContextAsync(context,
                    new
                    {
                        version = 2,
                        command,
                        selection = Selection(request.Selection),
                        resource = request.Resource,
                        provider,
                        schema = request.Schema,
                        output = request.Output,
                        engine = new { package = engine.Id, version = engine.Version, source = engine.Source },
                        packages = modulePackages
                    }, command, cancellationToken);
                return new WorkerResponse { ExitCode = scriptExitCode, Tooling = scriptResponse };
            }

            var operation = new
            {
                version = 2,
                command,
                selection = Selection(request.Selection),
                resource = request.Resource,
                provider = request.Provider,
                schema = request.Schema,
                output = request.Output,
                connection = WorkerCommands.OpensDatabase(command) ? ResolveConnection(request) : null
            };
            var (exitCode, response, _) = await tooling.InvokeConfigurationContextAsync(
                context, operation, command, cancellationToken);
            return new WorkerResponse { ExitCode = exitCode, Tooling = response };
        }
        finally
        {
            ToolingEntryPoint.DisposeConfigurationContext(context);
        }
    }

    private static async Task<WorkerResponse?> InspectUnselectedHostAsync(
        ToolingEntryPoint tooling,
        WorkerRequest request,
        CancellationToken cancellationToken)
    {
        var descriptor = ContextDescriptor(request, 1, WorkerContextSources.WorkbenchJson, shell: null, explicitSelection: false);
        var context = tooling.CreateConfigurationContext(descriptor, cancellationToken);
        try
        {
            var (exitCode, response, outcome) = await tooling.InspectConfigurationContextAsync(
                context, Selection(request.Selection), cancellationToken);
            if (exitCode != ToolExitCode.Success)
                return new WorkerResponse { ExitCode = exitCode, Tooling = response };
            // The response validator returns an outcome only for these two typed negatives.
            if (outcome is "no-resource-applicable" or "legacy-only")
                return null;
            throw WorkerRefusal.Resolution("context-capability-unavailable",
                "The selected host did not return a legacy-compatible context outcome.");
        }
        finally
        {
            ToolingEntryPoint.DisposeConfigurationContext(context);
        }
    }

    private static Dictionary<string, object?> ContextDescriptor(
        WorkerRequest request, int? version, string? source, string? shell, bool explicitSelection)
    {
        var descriptor = new Dictionary<string, object?>
        {
            ["contextVersion"] = version,
            ["source"] = source,
            ["hostDirectory"] = request.HostDirectory,
            ["hostName"] = request.HostName,
            ["environment"] = request.Environment,
            ["shell"] = shell,
            ["explicitSelection"] = explicitSelection
        };
        // Only sent when it is needed: a host whose tooling predates the field refuses a descriptor that has it.
        if (ImageBuilderProfile.Open(request.HostDirectory!) is { } profile)
            descriptor["shellsFile"] = profile.ShellSettingsPath;
        return descriptor;
    }

    private static string Validate(WorkerRequest request)
    {
        if (request.Version != WorkerContract.Version)
        {
            throw WorkerRefusal.Usage(
                "unsupported-request-version",
                $"This worker speaks request version {WorkerContract.Version}, and the request declares {request.Version}.");
        }

        if (request.Command is null || !WorkerCommands.All.Contains(request.Command, StringComparer.Ordinal))
            throw WorkerRefusal.Usage("unknown-command", $"Unknown command '{request.Command}'.");

        var missing = new[]
            {
                ("hostDirectory", request.HostDirectory),
                ("hostName", request.HostName),
                ("depsFile", request.DepsFile),
                ("environment", request.Environment)
            }
            .Where(field => string.IsNullOrWhiteSpace(field.Item2))
            .Select(field => $"'{field.Item1}' is required.")
            .ToArray();
        if (missing.Length > 0)
            throw WorkerRefusal.Usage("invalid-request", "The worker request is not valid.", missing);

        if (request.ContextSource is not null)
        {
            if (request.ContextVersion != 1 || !WorkerContextSources.IsSupported(request.ContextSource) ||
                string.IsNullOrWhiteSpace(request.Shell) || request.Shells is not null ||
                (request.Resource is not null && string.IsNullOrWhiteSpace(request.Resource)))
                throw WorkerRefusal.Usage("invalid-request", "The configuration context selectors are not valid.");
        }
        else if (request.ContextVersion is not null || request.Resource is not null)
            throw WorkerRefusal.Usage("invalid-request", "A resource requires a supported configuration context.");

        return request.Command;
    }

    /// <summary>
    /// Establishes the provider engine's package facts, refusing before anything is written when the host
    /// pins no such engine. The message says where the tool looked, in the order it looked, and
    /// ends by stating that nothing else was substituted — the one thing an operator must be able to rule
    /// out when a deployment's SQL is for the wrong dialect.
    /// </summary>
    private static PackageFacts ResolveEngine(
        ToolingEntryPoint tooling,
        string provider,
        HostDepsFile deps,
        NuplanePackageSet packages,
        WorkerRequest request)
    {
        var packageId = tooling.ProviderPackageId(provider);
        if (deps.ForPackage(packageId) is { } pinned)
            return pinned;
        if (packages.ForPackage(packageId) is { } resolved)
            return resolved;

        var depsFile = Path.GetFileName(request.DepsFile!);
        NeverReconciled(provider, packageId, depsFile, tooling, deps, packages, request);
        var hasPackageSet = packages.Count > 0;
        var packageSet = hasPackageSet ? $"the resolved package set ({packages.Count} packages)" : "any resolved package set";
        var binding = tooling.DescribeBindingFailure(provider) ?? $"No package '{packageId}' is pinned by this host.";
        var details = new List<string>
        {
            $"Looked in the host's dependency file '{depsFile}' for package '{packageId}'.",
            hasPackageSet
                ? $"Then looked in {packageSet}."
                : "Then looked for a package set: no --packages root was given and the host records no active one."
        };
        if (hasPackageSet || deps.ForPackage(HostPackageRestore.NuplanePackageId) is not null)
            details.Add(PackageHostedEngine);

        throw WorkerRefusal.Resolution(
            "provider-engine-unavailable",
            $"The {provider} provider engine is in neither the host's dependency file ('{depsFile}') nor {packageSet}. " +
            $"The engine could not be bound: {binding} No other provider was tried.",
            details);
    }

    /// <summary>
    /// The one shape of "nothing resolved" that is not a missing engine at all: a host whose modules and
    /// engine arrive as packages, which has never reconciled, so there is no package set to look in. Before
    /// <c>--restore</c> existed this surfaced as <c>provider-engine-unavailable</c>, naming an engine the
    /// operator had pinned correctly and never naming the state file that is actually absent.
    /// </summary>
    /// <remarks>
    /// Deliberately not raised where the set is loaded: an empty set is also the correct answer for a host
    /// that carries every module in its own deps file, and for <c>list</c> against a Nuplane host
    /// that has nothing installed yet — which reports zero modules rather than refusing. It is only once a
    /// command needs something out of that set, and the set is absent rather than merely empty, that the
    /// never-reconciled host is the thing to say.
    /// </remarks>
    private static void NeverReconciled(
        string provider,
        string packageId,
        string depsFile,
        ToolingEntryPoint tooling,
        HostDepsFile deps,
        NuplanePackageSet packages,
        WorkerRequest request)
    {
        var stateFile = NuplaneInstallRoot.DefaultStateFile(request.HostDirectory!);
        if (packages.Count > 0 || request.PackageRoots.Count > 0 || deps.ForPackage("Nuplane") is null || File.Exists(stateFile))
            return;

        throw WorkerRefusal.Resolution(
            "packages-never-reconciled",
            $"This host resolves its modules and its provider engine from a Nuplane package set, and it has never " +
            $"recorded one: '{stateFile}' does not exist, so nothing is installed for the {provider} provider engine " +
            "to be found in. No other provider was tried.",
            [
                $"Looked in the host's dependency file '{depsFile}' for package '{packageId}', which does not pin it.",
                $"Then looked for this host's active package set: no --packages root was given and '{Path.GetFileName(stateFile)}' is not there.",
                tooling.DescribeBindingFailure(provider) ?? $"No package '{packageId}' is pinned by this host.",
                "Start the host once so it reconciles, or re-run this command with --restore, which populates that " +
                "state file from the host's own Nuplane configuration. Without --restore no command downloads anything.",
                PackageHostedEngine
            ]);
    }

    /// <summary>
    /// Asks the host's own tooling entry point which modules this selection resolves to, and in which
    /// assembly each one lives. That mapping is what turns a selection into the package facts the manifest
    /// records, and asking for it through the same discovery <c>script</c> will run means the two can never
    /// disagree about which assembly a module came from.
    /// </summary>
    private static async Task<(IReadOnlyList<(string Module, string Assembly)> Modules, WorkerResponse? Refusal)> ListModulesAsync(
        ToolingEntryPoint tooling,
        WorkerRequest request,
        CancellationToken cancellationToken)
    {
        var (exitCode, response) = await tooling.InvokeAsync(
            new { version = 1, command = WorkerCommands.List, selection = Selection(request.Selection), shells = Shells(request) },
            cancellationToken);
        if (exitCode != ToolExitCode.Success)
            return ([], new() { ExitCode = exitCode, Tooling = response });

        var modules = response.GetProperty("list").GetProperty("modules").EnumerateArray()
            .Select(module => (Module: module.GetProperty("module").GetString()!, Assembly: module.GetProperty("assembly").GetString()!))
            .ToArray();
        return (modules, null);
    }

    /// <summary>
    /// One <c>packages</c> entry per selected module's assembly, each stating where its id and version were
    /// read from. A module whose assembly neither source describes is refused rather than recorded as
    /// unknown: a manifest that names no version for a module tells a DBA nothing about what they applied.
    /// </summary>
    private static object[] ModulePackages(
        IReadOnlyList<(string Module, string Assembly)> modules,
        HostDepsFile deps,
        NuplanePackageSet packages)
    {
        var resolved = modules
            .DistinctBy(module => module.Assembly, StringComparer.OrdinalIgnoreCase)
            .Select(module => (module.Module, module.Assembly, Facts: deps.ForAssembly(module.Assembly) ?? packages.ForAssembly(module.Assembly)))
            .ToArray();

        var missing = resolved
            .Where(entry => entry.Facts is null)
            .Select(entry => $"'{entry.Module}' is in assembly '{entry.Assembly}', which the host's dependency file does not list and no resolved package installs.")
            .Order(StringComparer.Ordinal)
            .ToArray();
        if (missing.Length > 0)
        {
            throw WorkerRefusal.Resolution(
                "package-metadata-missing",
                "The manifest records where every module's package id and version came from, and this host states neither for these modules.",
                [.. missing, .. packages.Failures.Select(failure => $"Package '{failure.Key}' could not be loaded: {failure.Value}").Order(StringComparer.Ordinal)]);
        }

        return
        [
            .. resolved.Select(entry => (object)new
            {
                assembly = entry.Assembly,
                id = entry.Facts!.Id,
                version = entry.Facts.Version,
                source = entry.Facts.Source
            })
        ];
    }

    private static object ScriptRequest(
        WorkerRequest request,
        string provider,
        object[] packages,
        PackageFacts engine,
        IReadOnlyList<string>? capabilitySelection) => new
    {
        version = 1,
        command = WorkerCommands.Script,
        provider,
        schema = request.Schema,
        output = request.Output,
        selection = Selection(request.Selection),
        shells = Shells(request),
        capabilitySelection,
        host = new
        {
            name = request.HostName,
            // "checked" states that the per-feature comparison ran, which it does exactly when the host's
            // shells configuration was found beside it. Claiming it for a run that found none
            // would tell a reviewer a check ran that did not.
            providerAgreement = request.Shells is null ? "not-checked" : "checked",
            shell = request.Shell,
            environment = request.Environment
        },
        engine = new { package = engine.Id, version = engine.Version, source = engine.Source },
        packages
    };

    /// <summary>
    /// Engine facts for the one request that never reaches an engine: <c>script --provider Sqlite</c> is
    /// refused on the command and the provider alone, before the host's tooling validates a single fact
    /// about an engine — and refusing it needs no engine to exist, which for SQLite it may well not.
    /// </summary>
    private static PackageFacts Unused() => new("", "", PackageSource.HostDepsFile);

    private static object? Selection(WorkerSelection? selection) =>
        selection is null ? null : new { kind = selection.Kind, modules = selection.Modules };

    /// <summary>
    /// The host's enabled shell features as the tooling entry point reads them, or <c>null</c> when the
    /// front end found no shells configuration beside the host — the one case that reports
    /// <c>providerAgreement: not-checked</c>. An empty list is not that case: it means the configuration was
    /// found and enables no feature this closure maps to a module.
    /// </summary>
    private static object[]? Shells(WorkerRequest request) =>
        request.Shells is null
            ? null
            : [.. request.Shells.Select(feature => new { shell = feature.Shell, feature = feature.Feature, provider = feature.Provider, hostProvider = feature.HostProvider })];

    /// <summary>
    /// Resolves the connection the database-opening commands pass to the host's tooling entry point.
    /// <see cref="WorkerRequest.Connection"/> — read by the front end from its own stdin under
    /// <c>--connection-stdin</c> — takes precedence when given; otherwise <see cref="WorkerRequest.ConnectionEnv"/>
    /// names a variable this worker process reads from its own environment, which it has by ordinary process
    /// inheritance from the front end that launched it — the value itself was never placed on
    /// either process's command line, and the front end never reads it out of its own environment either.
    /// </summary>
    private static string ResolveConnection(WorkerRequest request)
    {
        if (request.Connection is { Length: > 0 } fromStdin)
            return fromStdin;

        if (request.ConnectionEnv is { Length: > 0 } name)
        {
            return System.Environment.GetEnvironmentVariable(name) is { Length: > 0 } value
                ? value
                : throw WorkerRefusal.Usage(
                    "connection-missing",
                    $"The environment variable '{name}' named by --connection-env is not set (or is empty) in this process's environment.");
        }

        throw WorkerRefusal.Usage(
            "connection-missing",
            "'apply', 'validate', 'post-migrate', 'hold', 'release' and 'status' need a connection, given with --connection-env or --connection-stdin.");
    }

    private static async Task<WorkerResponse> Respond(ToolingEntryPoint tooling, object request, CancellationToken cancellationToken)
    {
        var (exitCode, response) = await tooling.InvokeAsync(request, cancellationToken);
        return new() { ExitCode = exitCode, Tooling = response };
    }
}
