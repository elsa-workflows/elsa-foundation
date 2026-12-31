using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text;
using System.Xml.Linq;
using Elsa.Api.AspNetCore;
using Elsa.Modularity.Core.Contracts;
using Elsa.Modularity.Core.Models;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Nuplane;
using Nuplane.Abstractions;
using Nuplane.Admin;
using Nuplane.Feeds.Setup;
using Nuplane.Reconciliation;
using Nuplane.Store.Cleanup;

namespace Elsa.Modularity.Api.ModuleManagement;

public static class ModuleManagementApiEndpoints
{
    private static readonly System.Text.Json.JsonSerializerOptions WireJson = CreateWireJson();

    private static System.Text.Json.JsonSerializerOptions CreateWireJson()
    {
        var options = Elsa.Serialization.Core.JsonBaseline.CreateCopy();
        Elsa.Serialization.Core.StrictDateTimeConverters.Configure(options, apiMode: true);
        options.MakeReadOnly();
        return options;
    }

    private static readonly JsonSerializerOptions JsonOptions = new(Elsa.Serialization.Core.JsonBaseline.Options) { WriteIndented = true };

    // Host settings files are read by ASP.NET Core's JSON configuration provider, which accepts comments and trailing commas.
    private static readonly JsonDocumentOptions ConfigurationDocumentOptions = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    public static IEndpointRouteBuilder MapElsaModuleManagement(this IEndpointRouteBuilder endpoints)
    {
        var managementOptions = endpoints.ServiceProvider.GetRequiredService<IOptions<ModuleManagementApiOptions>>().Value;
        var environment = endpoints.ServiceProvider.GetRequiredService<IWebHostEnvironment>();
        var hostOwner = ModuleManagementApiOptions.ResolveHostOwner(managementOptions, environment);
        var group = endpoints.MapGroup("/_elsa/module-management");
        group.WithHostOwner(hostOwner)
            .WithAuthoringModel(EndpointAuthoringModels.MinimalApi)
            .WithSecurityDisposition(EndpointSecurityDispositionMetadata.HostCredential(
                ManagementApiKeyAuthentication.HeaderName,
                hostOwner))
            .WithHostCredentialEnforcement(ManagementApiKeyAuthentication.HeaderName, hostOwner);
        group.AddEndpointFilter(RequireManagementApiKeyAsync);

        // Every route that triggers, waits for, or reads the outcome of a Nuplane reconcile takes the operations from the
        // host's root provider, never from the request's. The path-less shell resolves these requests, so the request's
        // provider is that shell's, and CShells copies every root registration into every shell: Nuplane's trigger queue
        // there is a second instance, read by no dispatcher, so a reconcile enqueued on it waits for ever (#2159). Only the
        // root's queue has the dispatcher that runs it. The registry route is the one that also needs the shell's own
        // feature catalog, which is why it goes through IModuleRegistryService; the package list it reads beside that
        // catalog comes from the operations the composition shares with every shell (ShareWithShells in Program.cs).
        var host = endpoints.ServiceProvider;
        INuplaneAdminOperations HostOperations() => host.GetRequiredService<INuplaneAdminOperations>();
        var reconcileLogger = host.GetRequiredService<ILoggerFactory>().CreateLogger($"{hostOwner}.ModuleManagementReconcile");

        group.MapGet("/registry", GetRegistryAsync);
        group.MapPost("/packages/upload", (HttpRequest request, [FromServices] IWebHostEnvironment environment, [FromServices] IOptions<ModuleManagementApiOptions> options, CancellationToken cancellationToken) =>
                UploadPackageAsync(request, HostOperations(), environment, options.Value, reconcileLogger, cancellationToken))
            .Accepts<IFormFile>("multipart/form-data")
            .DisableAntiforgery();
        group.MapDelete("/packages/drop-folder/{fileName}", (string fileName, [FromServices] IWebHostEnvironment environment, [FromServices] IOptions<ModuleManagementApiOptions> options, [FromServices] IHostApplicationLifetime applicationLifetime, [FromServices] ILoggerFactory loggerFactory, CancellationToken cancellationToken) =>
            DeleteDropFolderPackageAsync(fileName, HostOperations(), environment, options.Value, applicationLifetime, loggerFactory, hostOwner, cancellationToken));
        group.MapPost("/reconcile", (CancellationToken cancellationToken) => TriggerReconcileAsync(HostOperations(), reconcileLogger, managementOptions.HostDisplayName, cancellationToken));
        group.MapPost("/prune", (ModuleManagementPruneRequest request, [FromServices] IWebHostEnvironment environment, [FromServices] IOptions<ModuleManagementApiOptions> options, [FromServices] IOptions<CleanupPolicyOptions> cleanupOptions, CancellationToken cancellationToken) =>
            PrunePackagesAsync(request, HostOperations(), environment, options.Value, cleanupOptions, cancellationToken));
        group.MapPost("/feeds", AddFeedAsync);
        group.MapPut("/feeds/{name}", UpdateFeedAsync);
        group.MapDelete("/feeds/{name}", DeleteFeedAsync);
        group.MapPut("/retention-policy", UpdateRetentionPolicyAsync);

        return endpoints;
    }

    private static async Task<IResult> GetRegistryAsync(
        [FromServices] IModuleRegistryService moduleRegistry,
        [FromServices] IWebHostEnvironment environment,
        [FromServices] IOptions<ModuleManagementApiOptions> options,
        [FromServices] IOptions<CleanupPolicyOptions> cleanupOptions,
        CancellationToken cancellationToken)
    {
        var modules = await moduleRegistry.ListModulesAsync(cancellationToken);
        var config = await ReadManagementConfigurationAsync(environment, options.Value, cancellationToken);
        var dropFolder = ResolveDropFolder(environment, config);

        return Results.Json(new ModuleManagementRegistryResponse(
            new(options.Value.HostId, options.Value.HostDisplayName, ModuleManagementApiOptions.ResolveHostOwner(options.Value, environment), environment.ContentRootPath),
            DateTimeOffset.UtcNow,
            modules,
            dropFolder is null ? [] : ListDropFolderPackages(dropFolder),
            ReadRegistryFeeds(config),
            ReadRetentionPolicy(config, cleanupOptions.Value),
            new(
                CanUploadPackages: dropFolder is not null,
                CanManageFeeds: FeedSettings(config) is not JsonObject,
                CanReconcile: true,
                CanPrunePackages: true,
                FeedChangesRequireRestart: true),
            []), options: WireJson);
    }

    private static async Task<IResult> UploadPackageAsync(
        HttpRequest request,
        INuplaneAdminOperations nuplaneAdmin,
        IWebHostEnvironment environment,
        ModuleManagementApiOptions options,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        if (!request.HasFormContentType)
            return Results.Json(new ModuleManagementErrorResponse("Expected multipart form data."), options: WireJson, statusCode: 400);

        var form = await request.ReadFormAsync(cancellationToken);
        var file = form.Files.GetFile("package") ?? form.Files.FirstOrDefault();
        if (file is null || file.Length == 0)
            return Results.Json(new ModuleManagementErrorResponse("Choose a non-empty .nupkg file."), options: WireJson, statusCode: 400);

        var fileName = Path.GetFileName(file.FileName);
        if (!StringComparer.OrdinalIgnoreCase.Equals(Path.GetExtension(fileName), ".nupkg"))
            return Results.Json(new ModuleManagementErrorResponse("Only .nupkg files can be uploaded."), options: WireJson, statusCode: 400);

        var config = await ReadManagementConfigurationAsync(environment, options, cancellationToken);
        var dropFolder = ResolveDropFolder(environment, config);
        if (dropFolder is null)
            return CacheDropFolderIsReadOnly();
        Directory.CreateDirectory(dropFolder);

        var destination = EnsureChildPath(dropFolder, fileName);
        var tempPath = Path.Combine(dropFolder, $".{Guid.NewGuid():N}.upload");
        await using (var output = File.Create(tempPath))
            await file.CopyToAsync(output, cancellationToken);

        File.Move(tempPath, destination, overwrite: true);
        var reconcile = await nuplaneAdmin.TriggerReconcileAsync(cancellationToken);

        return Results.Json(new ModuleManagementUploadResponse(
            fileName,
            destination,
            file.Length,
            ModuleManagementReconcileResponse.FromOutcome(reconcile, logger),
            RequiresReload: true,
            RequiresRestart: false), options: WireJson);
    }

    private static async Task<IResult> DeleteDropFolderPackageAsync(
        string fileName,
        INuplaneAdminOperations nuplaneAdmin,
        IWebHostEnvironment environment,
        ModuleManagementApiOptions options,
        IHostApplicationLifetime applicationLifetime,
        ILoggerFactory loggerFactory,
        string hostOwner,
        CancellationToken cancellationToken)
    {
        var safeFileName = Path.GetFileName(fileName);
        if (string.IsNullOrWhiteSpace(safeFileName) || !StringComparer.OrdinalIgnoreCase.Equals(Path.GetExtension(safeFileName), ".nupkg"))
            return Results.Json(new ModuleManagementErrorResponse("A .nupkg file name is required."), options: WireJson, statusCode: 400);

        var config = await ReadManagementConfigurationAsync(environment, options, cancellationToken);
        var dropFolder = ResolveDropFolder(environment, config);
        if (dropFolder is null)
            return CacheDropFolderIsReadOnly();
        var path = EnsureChildPath(dropFolder, safeFileName);
        if (!File.Exists(path))
            return Results.Json(new ModuleManagementErrorResponse($"Package '{safeFileName}' was not found in the drop folder."), options: WireJson, statusCode: 404);

        File.Delete(path);
        QueueReconciliation(
            nuplaneAdmin,
            applicationLifetime,
            loggerFactory.CreateLogger($"{hostOwner}.ModuleManagementDelete"),
            "package deletion");

        return Results.Json(new ModuleManagementDeleteResponse(
            safeFileName,
            path,
            ModuleManagementReconcileResponse.Deferred("Package was deleted from the drop folder. Nuplane reconciliation is running in the background."),
            RequiresReload: true,
            RequiresRestart: false), options: WireJson);
    }

    private static void QueueReconciliation(
        INuplaneAdminOperations nuplaneAdmin,
        IHostApplicationLifetime applicationLifetime,
        ILogger logger,
        string operation)
    {
        var stoppingToken = applicationLifetime.ApplicationStopping;

        _ = Task.Run(async () =>
        {
            if (stoppingToken.IsCancellationRequested)
                return;

            try
            {
                var outcome = await nuplaneAdmin.TriggerReconcileAsync(stoppingToken);

                logger.LogInformation(
                    "Background Nuplane reconciliation completed after {Operation}. Outcome={Outcome}, CorrelationId={CorrelationId}, ReasonCode={ReasonCode}.",
                    operation,
                    outcome.OutcomeCode,
                    outcome.CorrelationId,
                    outcome.ReasonCode);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Background Nuplane reconciliation failed after {Operation}.", operation);
            }
        });
    }

    private static async Task<IResult> TriggerReconcileAsync(
        INuplaneAdminOperations nuplaneAdmin,
        ILogger logger,
        string hostDisplayName,
        CancellationToken cancellationToken)
    {
        var outcome = await nuplaneAdmin.TriggerReconcileAsync(cancellationToken);
        return Results.Json(new ModuleManagementOperationResponse(
            "reconcile",
            ModuleManagementReconcileResponse.FromOutcome(outcome, logger),
            RequiresReload: true,
            RequiresRestart: false,
            $"Reconciliation completed for the {hostDisplayName} host."), options: WireJson);
    }

    private static async Task<IResult> PrunePackagesAsync(
        ModuleManagementPruneRequest request,
        INuplaneAdminOperations nuplaneAdmin,
        IWebHostEnvironment environment,
        ModuleManagementApiOptions options,
        IOptions<CleanupPolicyOptions> cleanupOptions,
        CancellationToken cancellationToken)
    {
        var packages = await nuplaneAdmin.GetPackagesAsync(cancellationToken);
        var config = await ReadManagementConfigurationAsync(environment, options, cancellationToken);
        var policy = ReadRetentionPolicy(config, cleanupOptions.Value).ToCleanupPolicyOptions();
        var decisions = PrunePackageInstallDirectories(packages.Packages, policy, request.DryRun, cancellationToken);

        return Results.Json(new ModuleManagementPruneResponse(request.DryRun, decisions), options: WireJson);
    }

    private static async Task<IResult> AddFeedAsync(
        ModuleManagementFeed feed,
        [FromServices] IWebHostEnvironment environment,
        [FromServices] IOptions<ModuleManagementApiOptions> options,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(feed.Name))
            return Results.Json(new ModuleManagementErrorResponse("Feed name is required."), options: WireJson, statusCode: 400);

        var config = await ReadManagementConfigurationAsync(environment, options.Value, cancellationToken);
        if (FeedSettings(config) is JsonObject)
            return KeyedFeedsAreReadOnly();
        var feeds = GetOrCreateFeedsArray(config);
        if (feeds.Any(node => string.Equals((string?)node?["Name"], feed.Name, StringComparison.OrdinalIgnoreCase)))
            return Results.Json(new ModuleManagementErrorResponse($"Feed '{feed.Name}' already exists."), options: WireJson, statusCode: 409);

        feeds.Add(ToJson(feed));
        await WriteManagementConfigurationAsync(environment, options.Value, config, cancellationToken);
        return Results.Json(new ModuleManagementConfigurationWriteResponse(true, "Feed added. Restart the host to activate feed registration changes."), options: WireJson);
    }

    private static async Task<IResult> UpdateFeedAsync(
        string name,
        ModuleManagementFeed feed,
        [FromServices] IWebHostEnvironment environment,
        [FromServices] IOptions<ModuleManagementApiOptions> options,
        CancellationToken cancellationToken)
    {
        var config = await ReadManagementConfigurationAsync(environment, options.Value, cancellationToken);
        if (FeedSettings(config) is JsonObject)
            return KeyedFeedsAreReadOnly();
        var feeds = GetOrCreateFeedsArray(config);
        var index = FindFeedIndex(feeds, name);
        if (index < 0)
            return Results.Json(new ModuleManagementErrorResponse($"Feed '{name}' was not found."), options: WireJson, statusCode: 404);
        if (IsCacheFeed(feeds[index]))
            return CacheFeedIsReadOnly(name);

        feeds[index] = ToJson(feed with { Name = name });
        await WriteManagementConfigurationAsync(environment, options.Value, config, cancellationToken);
        return Results.Json(new ModuleManagementConfigurationWriteResponse(true, "Feed updated. Restart the host to activate feed registration changes."), options: WireJson);
    }

    private static async Task<IResult> DeleteFeedAsync(
        string name,
        [FromServices] IWebHostEnvironment environment,
        [FromServices] IOptions<ModuleManagementApiOptions> options,
        CancellationToken cancellationToken)
    {
        var config = await ReadManagementConfigurationAsync(environment, options.Value, cancellationToken);
        if (FeedSettings(config) is JsonObject)
            return KeyedFeedsAreReadOnly();
        var feeds = GetOrCreateFeedsArray(config);
        var index = FindFeedIndex(feeds, name);
        if (index < 0)
            return Results.Json(new ModuleManagementErrorResponse($"Feed '{name}' was not found."), options: WireJson, statusCode: 404);
        if (IsCacheFeed(feeds[index]))
            return CacheFeedIsReadOnly(name);

        feeds.RemoveAt(index);
        await WriteManagementConfigurationAsync(environment, options.Value, config, cancellationToken);
        return Results.Json(new ModuleManagementConfigurationWriteResponse(true, "Feed deleted. Restart the host to activate feed registration changes."), options: WireJson);
    }

    private static bool IsCacheFeed(JsonNode? feed) =>
        feed?["Directory"]?["Role"] is JsonValue role &&
        Enum.TryParse<DirectoryFeedRole>(role.ToString(), ignoreCase: true, out var parsedRole) &&
        parsedRole == DirectoryFeedRole.Cache;

    private static IResult CacheFeedIsReadOnly(string name) =>
        Results.Conflict(new ModuleManagementErrorResponse($"Cache feed '{name}' is read-only through this API. Edit it in the host configuration."));

    private static IResult KeyedFeedsAreReadOnly() =>
        Results.Conflict(new ModuleManagementErrorResponse("Keyed feed declarations are read-only through this API. Edit them in the host configuration."));

    private static IResult CacheDropFolderIsReadOnly() =>
        Results.Conflict(new ModuleManagementErrorResponse("The package drop folder is used by a read-only cache feed. Configure a separate directory for package management."));

    private static async Task<IResult> UpdateRetentionPolicyAsync(
        ModuleManagementRetentionPolicy policy,
        [FromServices] IWebHostEnvironment environment,
        [FromServices] IOptions<ModuleManagementApiOptions> options,
        CancellationToken cancellationToken)
    {
        var config = await ReadManagementConfigurationAsync(environment, options.Value, cancellationToken);
        var nuplane = GetOrCreateObject(config.Document, "Nuplane");
        // Configuration keys belong to Nuplane's established configuration contract.
        nuplane["CleanupPolicy"] = new JsonObject
        {
            ["RetainLastNVersions"] = policy.RetainLastNVersions,
            ["RetainYoungerThanDays"] = policy.RetainYoungerThanDays,
            ["Mode"] = policy.Mode,
            ["ProtectLastKnownGood"] = policy.ProtectLastKnownGood
        };
        await WriteManagementConfigurationAsync(environment, options.Value, config, cancellationToken);
        return Results.Json(new ModuleManagementConfigurationWriteResponse(false, "Retention policy updated. It will be used by the next prune operation and after host restart by Nuplane cleanup."), options: WireJson);
    }

    private static IReadOnlyList<ModuleManagementPruneDecision> PrunePackageInstallDirectories(
        IReadOnlyList<ActivePackage> activePackages,
        CleanupPolicyOptions policy,
        bool dryRun,
        CancellationToken cancellationToken)
    {
        var decisions = new List<ModuleManagementPruneDecision>();
        var activeByPackage = activePackages
            .Where(package => !string.IsNullOrWhiteSpace(package.InstallPath))
            .GroupBy(package => package.PackageId, StringComparer.OrdinalIgnoreCase);

        foreach (var group in activeByPackage)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var activeVersions = group.Select(package => package.Version).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var packageRoot = group
                .Select(package => Directory.GetParent(package.InstallPath)?.FullName)
                .FirstOrDefault(Directory.Exists);
            if (packageRoot is null)
                continue;

            var versions = Directory.EnumerateDirectories(packageRoot)
                .Select(path => new DirectoryInfo(path))
                .OrderByDescending(directory => directory.LastWriteTimeUtc)
                .ThenByDescending(directory => directory.Name, StringComparer.OrdinalIgnoreCase)
                .ToArray();

            for (var i = 0; i < versions.Length; i++)
            {
                var directory = versions[i];
                var ageDays = Math.Max(0, (int)(DateTimeOffset.UtcNow - directory.LastWriteTimeUtc).TotalDays);
                var isActive = activeVersions.Contains(directory.Name);
                var keepByPolicy = policy.IsRetainedByUnion(i + 1, ageDays);
                var action = isActive || keepByPolicy ? "kept" : dryRun ? "would-delete" : "deleted";
                var reason = isActive ? "active-version" : keepByPolicy ? "retained-policy" : "eligible-for-deletion";

                if (action == "deleted")
                    Directory.Delete(directory.FullName, recursive: true);

                decisions.Add(new(group.Key, directory.Name, directory.FullName, action, reason));
            }
        }

        return decisions;
    }

    private static IReadOnlyList<ModuleManagementDropFolderPackage> ListDropFolderPackages(string dropFolder)
    {
        if (!Directory.Exists(dropFolder))
            return [];

        return Directory.EnumerateFiles(dropFolder, "*.nupkg", SearchOption.TopDirectoryOnly)
            .Select(path =>
            {
                var file = new FileInfo(path);
                return new ModuleManagementDropFolderPackage(file.Name, file.FullName, file.Length, file.LastWriteTimeUtc);
            })
            .OrderBy(x => x.FileName, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static ModuleManagementFeed[] ReadFeeds(ManagementConfiguration config, bool includeCacheFeeds = true) =>
        ReadFeedEntries(config)
            .Where(entry => includeCacheFeeds || !IsCacheFeed(entry.Settings))
            .Select(entry => ReadFeed(entry.Name, entry.Settings))
            .Where(feed => !string.IsNullOrWhiteSpace(feed.Name))
            .OrderBy(feed => feed.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();

    private static ModuleManagementFeed ReadFeed(string name, JsonObject feed) =>
        new(
            name,
            (string?)feed["ServiceIndex"],
            (string?)feed["DirectoryPath"],
            (string?)feed["Credentials"],
            (bool?)feed["IncludeAll"] ?? false,
            feed["IncludePatterns"]?.AsArray().Select(x => (string?)x).Where(x => !string.IsNullOrWhiteSpace(x)).Cast<string>().ToArray() ?? [],
            new(
                (bool?)feed["Directory"]?["Watch"] ?? true,
                (string?)feed["Directory"]?["DebounceWindow"] ?? "00:00:01"));

    private static ModuleManagementFeed[] ReadRegistryFeeds(ManagementConfiguration config) =>
        ReadFeeds(config)
            .Select(feed => feed with { Credentials = null })
            .ToArray();

    private static ModuleManagementRetentionPolicy ReadRetentionPolicy(ManagementConfiguration config, CleanupPolicyOptions fallback)
    {
        var node = config.Document["Nuplane"]?["CleanupPolicy"];
        return new(
            (int?)node?["RetainLastNVersions"] ?? fallback.RetainLastNVersions,
            (int?)node?["RetainYoungerThanDays"] ?? fallback.RetainYoungerThanDays,
            (string?)node?["Mode"] ?? fallback.Mode.ToString(),
            (bool?)node?["ProtectLastKnownGood"] ?? fallback.ProtectLastKnownGood);
    }

    private static string? ResolveDropFolder(IWebHostEnvironment environment, ManagementConfiguration config)
    {
        var feed = ReadFeeds(config, includeCacheFeeds: false).FirstOrDefault(x => !string.IsNullOrWhiteSpace(x.DirectoryPath));
        var dropFolder = NormalizeDirectory(feed?.DirectoryPath ?? "packages");
        var comparison = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

        // An editable feed or the default drop folder can point to the same directory as a cache.
        var isCacheDirectory = ReadFeedEntries(config).Select(entry => entry.Settings)
            .Where(IsCacheFeed)
            .Select(cache => (string?)cache["DirectoryPath"])
            .Any(path => !string.IsNullOrWhiteSpace(path) && string.Equals(NormalizeDirectory(path), dropFolder, comparison));
        return isCacheDirectory ? null : dropFolder;

        string NormalizeDirectory(string path) => Path.TrimEndingDirectorySeparator(
            Path.GetFullPath(Path.IsPathRooted(path) ? path : Path.Combine(environment.ContentRootPath, path)));
    }

    private static async Task<ManagementConfiguration> ReadManagementConfigurationAsync(
        IWebHostEnvironment environment,
        ModuleManagementApiOptions options,
        CancellationToken cancellationToken)
    {
        var path = GetManagementFilePath(environment, options);
        if (!File.Exists(path))
            return new(path, new JsonObject { ["Nuplane"] = new JsonObject { ["Setup"] = new JsonObject { ["Feeds"] = new JsonArray() } } });

        var json = await File.ReadAllTextAsync(path, cancellationToken);
        return new(path, JsonNode.Parse(json,
            nodeOptions: new JsonNodeOptions { PropertyNameCaseInsensitive = true },
            documentOptions: ConfigurationDocumentOptions)?.AsObject() ?? new JsonObject());
    }

    private static async Task WriteManagementConfigurationAsync(
        IWebHostEnvironment environment,
        ModuleManagementApiOptions options,
        ManagementConfiguration config,
        CancellationToken cancellationToken)
    {
        var path = GetManagementFilePath(environment, options);
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(directory))
            Directory.CreateDirectory(directory);

        await File.WriteAllTextAsync(path, config.Document.ToJsonString(JsonOptions) + Environment.NewLine, cancellationToken);
    }

    private static string GetManagementFilePath(IWebHostEnvironment environment, ModuleManagementApiOptions options) =>
        Path.Combine(environment.ContentRootPath, options.ConfigurationFileName);

    private static JsonNode? FeedSettings(ManagementConfiguration config) =>
        config.Document["Nuplane"] is JsonObject nuplane && nuplane["Setup"] is JsonObject setup ? setup["Feeds"] : null;

    private static IEnumerable<(string Name, JsonObject Settings)> ReadFeedEntries(ManagementConfiguration config) =>
        FeedSettings(config) switch
        {
            JsonArray array => array.OfType<JsonObject>().Select(feed => ((string?)feed["Name"] ?? "", feed)),
            JsonObject keyed => ReadKeyedFeedEntries(keyed),
            _ => []
        };

    private static IEnumerable<(string Name, JsonObject Settings)> ReadKeyedFeedEntries(JsonObject feeds)
    {
        foreach (var (key, value) in feeds)
        {
            if (value is not JsonObject settings)
                continue;
            if (!IsFeedIndex(key))
            {
                yield return (key, settings);
                continue;
            }

            // Nuplane reads numeric children as array entries and gives named keys precedence.
            var name = (string?)settings["Name"] ?? "";
            if (IsFeedIndex(name) || feeds[name] is not JsonObject)
                yield return (name, settings);
        }
    }

    private static bool IsFeedIndex(string key) => key.Length > 0 && key.All(char.IsAsciiDigit);

    private static JsonArray GetOrCreateFeedsArray(ManagementConfiguration config)
    {
        var nuplane = GetOrCreateObject(config.Document, "Nuplane");
        var setup = GetOrCreateObject(nuplane, "Setup");
        return GetOrCreateArray(setup, "Feeds");
    }

    private static JsonObject GetOrCreateObject(JsonObject parent, string name)
    {
        if (parent[name] is JsonObject existing)
            return existing;

        var created = new JsonObject();
        parent[name] = created;
        return created;
    }

    private static JsonArray GetOrCreateArray(JsonObject parent, string name)
    {
        if (parent[name] is JsonArray existing)
            return existing;

        var created = new JsonArray();
        parent[name] = created;
        return created;
    }

    private static int FindFeedIndex(JsonArray feeds, string name)
    {
        for (var i = 0; i < feeds.Count; i++)
        {
            if (string.Equals((string?)feeds[i]?["Name"], name, StringComparison.OrdinalIgnoreCase))
                return i;
        }

        return -1;
    }

    private static JsonObject ToJson(ModuleManagementFeed feed)
    {
        var node = JsonSerializer.SerializeToNode(feed, JsonOptions)?.AsObject() ?? [];
        Rename(node, "name", "Name");
        Rename(node, "serviceIndex", "ServiceIndex");
        Rename(node, "directoryPath", "DirectoryPath");
        Rename(node, "credentials", "Credentials");
        Rename(node, "includeAll", "IncludeAll");
        Rename(node, "includePatterns", "IncludePatterns");
        if (node.Remove("directory", out var directory))
            node["Directory"] = directory;
        if (node["Directory"] is JsonObject dir)
        {
            Rename(dir, "watch", "Watch");
            Rename(dir, "debounceWindow", "DebounceWindow");
        }

        return node;
    }

    private static void Rename(JsonObject node, string from, string to)
    {
        if (node.Remove(from, out var value))
            node[to] = value;
    }

    private static string EnsureChildPath(string root, string fileName)
    {
        var rootPath = Path.GetFullPath(root);
        var path = Path.GetFullPath(Path.Combine(rootPath, fileName));
        if (!path.StartsWith(rootPath + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The resolved path is outside the package drop folder.");

        return path;
    }

    private static ValueTask<object?> RequireManagementApiKeyAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var failure = ManagementApiKeyAuthentication.Validate(context.HttpContext);
        if (failure is not null)
            return new ValueTask<object?>(failure);

        return next(context);
    }

    private sealed record ManagementConfiguration(string Path, JsonObject Document);
}

internal sealed record ModuleManagementRegistryResponse(
    ModuleManagementHost Host,
    DateTimeOffset GeneratedAt,
    IReadOnlyList<ModuleManagementModule> Modules,
    IReadOnlyList<ModuleManagementDropFolderPackage> DropFolderPackages,
    IReadOnlyList<ModuleManagementFeed> Feeds,
    ModuleManagementRetentionPolicy RetentionPolicy,
    ModuleManagementCapabilities Capabilities,
    IReadOnlyList<ModuleManagementDiagnostic> Diagnostics);

internal sealed record ModuleManagementHost(string Id, string DisplayName, string Runtime, string ContentRootPath);

internal interface IModuleRegistryService
{
    Task<IReadOnlyList<ModuleManagementModule>> ListModulesAsync(CancellationToken cancellationToken = default);
}

internal sealed class ModuleRegistryService(
    IFeatureManagementService featureManagement,
    INuplaneAdminOperations nuplaneAdmin,
    IOptions<ModuleManagementApiOptions> options,
    IWebHostEnvironment environment) : IModuleRegistryService
{
    public async Task<IReadOnlyList<ModuleManagementModule>> ListModulesAsync(CancellationToken cancellationToken = default)
    {
        var features = await featureManagement.GetCatalogAsync(cancellationToken);
        var packages = await nuplaneAdmin.GetPackagesAsync(cancellationToken);
        return ModuleManagementRegistryBuilder.BuildModules(
            features.Features,
            packages.Packages,
            ModuleManagementApiOptions.ResolveHostOwner(options.Value, environment));
    }
}

internal sealed record ModuleManagementModule(
    string Id,
    string DisplayName,
    string PackageId,
    string Version,
    string SourceKind,
    string FeedName,
    string SourceName,
    string InstallPath,
    string Status,
    string Compatibility,
    ModuleManagementPackageManifest? Manifest,
    IReadOnlyList<ModuleManagementPackageDependency> Dependencies,
    IReadOnlyList<ModuleManagementFeature> Features,
    IReadOnlyList<ModuleManagementDiagnostic> Diagnostics);

internal sealed record ModuleManagementFeature(
    string Id,
    string DisplayName,
    string? Description,
    IReadOnlyList<string> Categories,
    bool Enabled,
    string SourceKind,
    bool Advanced,
    bool Experimental,
    JsonElement Configuration,
    IReadOnlyList<FeatureSettingDescriptor> Settings,
    string? ManifestPath,
    string? ManifestHash,
    IReadOnlyList<ModuleManagementDiagnostic> Diagnostics);

internal static class ModuleManagementRegistryBuilder
{
    public static IReadOnlyList<ModuleManagementModule> BuildModules(
        IReadOnlyList<FeatureCatalogItem> features,
        IReadOnlyList<ActivePackage> packages,
        string hostOwner)
    {
        var modules = new List<ModuleManagementModule>();
        var packageFeatures = features
            .Where(x => !string.IsNullOrWhiteSpace(x.PackageId) && !string.IsNullOrWhiteSpace(x.PackageVersion))
            .ToLookup(x => PackageKey(x.PackageId!, x.PackageVersion!), StringComparer.OrdinalIgnoreCase);

        foreach (var package in packages.OrderBy(x => x.PackageId, StringComparer.OrdinalIgnoreCase).ThenBy(x => x.Version, StringComparer.OrdinalIgnoreCase))
            modules.Add(BuildPackageModule(package, packageFeatures[PackageKey(package.PackageId, package.Version)].ToArray()));

        var serverFeatures = features
            .Where(x => string.IsNullOrWhiteSpace(x.PackageId) || string.IsNullOrWhiteSpace(x.PackageVersion))
            .Where(x => !IsManifestError(x))
            .OrderBy(x => x.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(x => x.Id, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        if (serverFeatures.Length > 0)
            modules.Insert(0, BuildServerModule(serverFeatures, hostOwner));

        return modules;
    }

    private static ModuleManagementModule BuildPackageModule(ActivePackage package, IReadOnlyList<FeatureCatalogItem> features)
    {
        var manifest = ModuleManagementPackageManifest.Read(package.InstallPath);
        var dependencies = ModuleManagementPackageDependency.Read(package.InstallPath);
        var diagnostics = BuildPackageDiagnostics(package, manifest, features);
        var childFeatures = features
            .Where(x => !IsManifestError(x))
            .OrderBy(x => x.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(x => x.Id, StringComparer.OrdinalIgnoreCase)
            .Select(ToFeature)
            .ToArray();

        return new(
            PackageKey(package.PackageId, package.Version),
            package.PackageId,
            package.PackageId,
            package.Version,
            "package",
            package.FeedName ?? "",
            package.SourceName ?? "",
            package.InstallPath,
            diagnostics.Any(x => x.Status == "failed") ? "failed" : "loaded",
            diagnostics.Count > 0 ? "warning" : "compatible",
            manifest,
            dependencies,
            childFeatures,
            diagnostics);
    }

    private static ModuleManagementModule BuildServerModule(IReadOnlyList<FeatureCatalogItem> features, string hostOwner) =>
        new(
            hostOwner,
            hostOwner,
            hostOwner,
            "",
            "server",
            "",
            "",
            "",
            "loaded",
            "compatible",
            null,
            [],
            features.Select(ToFeature).ToArray(),
            []);

    private static IReadOnlyList<ModuleManagementDiagnostic> BuildPackageDiagnostics(
        ActivePackage package,
        ModuleManagementPackageManifest? manifest,
        IReadOnlyList<FeatureCatalogItem> features)
    {
        var diagnostics = new List<ModuleManagementDiagnostic>();

        foreach (var feature in features.Where(x => !string.IsNullOrWhiteSpace(x.ReadError)))
            diagnostics.Add(new(feature.Id, "failed", feature.ReadError!));

        if (manifest is null && diagnostics.Count == 0)
            diagnostics.Add(new(package.PackageId, "warning", "Package manifest not found."));
        else if (manifest?.Kind == "manifest-error")
            diagnostics.Add(new(package.PackageId, "failed", manifest.Text ?? "Package manifest could not be read."));

        var manifestIdentity = ReadManifestIdentity(manifest);
        if (manifestIdentity is not null)
        {
            if (!string.Equals(manifestIdentity.Value.PackageId, package.PackageId, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(manifestIdentity.Value.Version, package.Version, StringComparison.OrdinalIgnoreCase))
            {
                diagnostics.Add(new(
                    "manifest",
                    "warning",
                    $"Manifest package identity '{manifestIdentity.Value.PackageId}@{manifestIdentity.Value.Version}' differs from active package identity '{package.PackageId}@{package.Version}'."));
            }
        }

        return diagnostics
            .GroupBy(x => (x.Source, x.Status, x.Reason))
            .Select(x => x.First())
            .ToArray();
    }

    private static ModuleManagementFeature ToFeature(FeatureCatalogItem feature)
    {
        var diagnostics = string.IsNullOrWhiteSpace(feature.ReadError)
            ? Array.Empty<ModuleManagementDiagnostic>()
            : [new ModuleManagementDiagnostic(feature.Id, "failed", feature.ReadError!)];

        return new(
            feature.Id,
            feature.DisplayName,
            feature.Description,
            feature.Categories,
            feature.Enabled,
            feature.SourceKind,
            feature.Advanced,
            feature.Experimental,
            feature.Configuration,
            feature.Settings,
            feature.ManifestPath,
            feature.ManifestHash,
            diagnostics);
    }

    private static (string PackageId, string Version)? ReadManifestIdentity(ModuleManagementPackageManifest? manifest)
    {
        if (manifest?.Content is not JsonObject content)
            return null;

        var package = content["package"] as JsonObject;
        if (package is null)
            return null;

        var packageId = ReadString(package, "id", "packageId");
        var version = ReadString(package, "version");
        return string.IsNullOrWhiteSpace(packageId) || string.IsNullOrWhiteSpace(version)
            ? null
            : (packageId, version);
    }

    private static string? ReadString(JsonObject obj, params string[] names)
    {
        foreach (var name in names)
        {
            if (obj[name] is JsonValue value && value.TryGetValue<string>(out var text))
                return text;
        }

        return null;
    }

    private static bool IsManifestError(FeatureCatalogItem feature) =>
        string.Equals(feature.SourceKind, FeatureSourceKinds.ManifestError, StringComparison.OrdinalIgnoreCase);

    private static string PackageKey(string packageId, string version) => $"{packageId}@{version}";
}

internal sealed record ModuleManagementPackageManifest(string Kind, string Path, JsonNode? Content, string? Text)
{
    public static ModuleManagementPackageManifest? Read(string installPath)
    {
        if (string.IsNullOrWhiteSpace(installPath))
            return null;

        var manifestBytes = PackageContent.TryReadFile(installPath, "elsa-package.json")
            ?? PackageContent.TryReadFile(installPath, "build/elsa-package.json");
        if (manifestBytes is not null)
            return ReadJsonManifest(manifestBytes);

        var nuspec = PackageContent.TryFindByExtension(installPath, ".nuspec");
        return nuspec is null
            ? null
            : new("nuspec", nuspec.Name, null, Encoding.UTF8.GetString(nuspec.Content));
    }

    private static ModuleManagementPackageManifest ReadJsonManifest(byte[] bytes)
    {
        var text = Encoding.UTF8.GetString(bytes);
        try
        {
            return new("elsa-package", "elsa-package.json", JsonNode.Parse(text), null);
        }
        catch (JsonException)
        {
            return new("elsa-package", "elsa-package.json", null, text);
        }
    }
}

internal sealed record ModuleManagementPackageDependency(string Id, string VersionRange, string? Group, string Source)
{
    public static IReadOnlyList<ModuleManagementPackageDependency> Read(string installPath)
    {
        if (string.IsNullOrWhiteSpace(installPath))
            return [];

        var dependencies = new List<ModuleManagementPackageDependency>();

        var elsaManifest = PackageContent.TryReadFile(installPath, "elsa-package.json")
            ?? PackageContent.TryReadFile(installPath, "build/elsa-package.json");
        if (elsaManifest is not null)
            dependencies.AddRange(ReadElsaPackageDependencies(elsaManifest));

        var nuspec = PackageContent.TryFindByExtension(installPath, ".nuspec");
        if (nuspec is not null)
            dependencies.AddRange(ReadNuspecDependencies(nuspec.Content));

        return dependencies
            .GroupBy(x => (x.Id, x.VersionRange, x.Group, x.Source))
            .Select(x => x.First())
            .OrderBy(x => x.Id, StringComparer.OrdinalIgnoreCase)
            .ThenBy(x => x.VersionRange, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static IReadOnlyList<ModuleManagementPackageDependency> ReadElsaPackageDependencies(byte[] bytes)
    {
        try
        {
            var manifest = JsonNode.Parse(Encoding.UTF8.GetString(bytes))?.AsObject();
            if (manifest?["dependencies"] is not JsonArray dependencies)
                return [];

            return dependencies
                .Select(ParseElsaDependency)
                .Where(x => x is not null)
                .Cast<ModuleManagementPackageDependency>()
                .ToArray();
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return [];
        }
    }

    private static ModuleManagementPackageDependency? ParseElsaDependency(JsonNode? dependency)
    {
        if (dependency is null)
            return null;

        if (dependency is JsonValue value && value.TryGetValue<string>(out var id) && !string.IsNullOrWhiteSpace(id))
            return new(id, "", null, "elsa-package");

        if (dependency is not JsonObject obj)
            return null;

        var packageId = ReadString(obj, "id", "packageId", "name");
        if (string.IsNullOrWhiteSpace(packageId))
            return null;

        return new(
            packageId,
            ReadString(obj, "versionRange", "version", "range") ?? "",
            ReadString(obj, "group", "targetFramework"),
            "elsa-package");
    }

    private static IReadOnlyList<ModuleManagementPackageDependency> ReadNuspecDependencies(byte[] bytes)
    {
        try
        {
            using var stream = new MemoryStream(bytes);
            var document = XDocument.Load(stream);
            return document.Descendants()
                .Where(x => x.Name.LocalName == "dependency")
                .Select(dependency =>
                {
                    var id = dependency.Attribute("id")?.Value;
                    if (string.IsNullOrWhiteSpace(id))
                        return null;

                    var group = dependency.Ancestors().FirstOrDefault(x => x.Name.LocalName == "group")?.Attribute("targetFramework")?.Value;
                    return new ModuleManagementPackageDependency(id, dependency.Attribute("version")?.Value ?? "", group, "nuspec");
                })
                .Where(x => x is not null)
                .Cast<ModuleManagementPackageDependency>()
                .ToArray();
        }
        catch (System.Xml.XmlException)
        {
            return [];
        }
    }

    private static string? ReadString(JsonObject obj, params string[] names)
    {
        foreach (var name in names)
        {
            if (obj[name] is JsonValue value && value.TryGetValue<string>(out var text))
                return text;
        }

        return null;
    }
}

internal sealed record ModuleManagementDropFolderPackage(string FileName, string Path, long Size, DateTimeOffset LastWriteTimeUtc);

internal sealed record ModuleManagementFeed(
    string Name,
    string? ServiceIndex,
    string? DirectoryPath,
    string? Credentials,
    bool IncludeAll,
    IReadOnlyList<string> IncludePatterns,
    ModuleManagementDirectoryFeedSettings Directory);

internal sealed record ModuleManagementDirectoryFeedSettings(bool Watch, string DebounceWindow);

internal sealed record ModuleManagementRetentionPolicy(
    int? RetainLastNVersions,
    int? RetainYoungerThanDays,
    string Mode,
    bool ProtectLastKnownGood)
{
    public CleanupPolicyOptions ToCleanupPolicyOptions() =>
        new()
        {
            RetainLastNVersions = RetainLastNVersions,
            RetainYoungerThanDays = RetainYoungerThanDays,
            Mode = Enum.TryParse<CleanupExecutionMode>(Mode, ignoreCase: true, out var mode) ? mode : CleanupExecutionMode.Automatic,
            ProtectLastKnownGood = ProtectLastKnownGood
        };
}

internal sealed record ModuleManagementCapabilities(
    bool CanUploadPackages,
    bool CanManageFeeds,
    bool CanReconcile,
    bool CanPrunePackages,
    bool FeedChangesRequireRestart);

internal sealed record ModuleManagementDiagnostic(string Source, string Status, string Reason);

internal sealed record ModuleManagementErrorResponse(string Error);

internal sealed record ModuleManagementUploadResponse(
    string FileName,
    string Path,
    long Size,
    ModuleManagementReconcileResponse Reconcile,
    bool RequiresReload,
    bool RequiresRestart);

internal sealed record ModuleManagementDeleteResponse(
    string FileName,
    string Path,
    ModuleManagementReconcileResponse Reconcile,
    bool RequiresReload,
    bool RequiresRestart);

internal sealed record ModuleManagementOperationResponse(
    string Operation,
    ModuleManagementReconcileResponse Reconcile,
    bool RequiresReload,
    bool RequiresRestart,
    string Message);

internal sealed record ModuleManagementReconcileResponse(
    string Outcome,
    string CorrelationId,
    string? ReasonCode,
    bool? IsDegraded,
    IReadOnlyList<string> FailedPackages)
{
    /// <summary>The reason code of a failure the reconcile service reported: what it said can hold paths, feed addresses or connection details, so it is logged with the correlation id and never returned.</summary>
    private const string ServiceFailed = "reconcile-service-failed";

    public static ModuleManagementReconcileResponse FromOutcome(ManualReconcileOutcome outcome, ILogger logger)
    {
        var reasonCode = outcome.ReasonCode;
        if (outcome.OutcomeCode == ManualReconcileOutcomeCode.Unavailable)
        {
            logger.LogError("The reconcile service failed to run the cycle. CorrelationId={CorrelationId}, Reason={Reason}", outcome.CorrelationId, outcome.ReasonCode);
            reasonCode = ServiceFailed;
        }

        return new(
            outcome.OutcomeCode.ToString(),
            outcome.CorrelationId,
            reasonCode,
            outcome.RunResult?.IsDegraded,
            outcome.RunResult?.FailedPackages ?? []);
    }

    public static ModuleManagementReconcileResponse Deferred(string reason) =>
        new("Deferred", "", reason, null, []);
}

internal sealed record ModuleManagementPruneRequest(bool DryRun = true);

internal sealed record ModuleManagementPruneResponse(bool DryRun, IReadOnlyList<ModuleManagementPruneDecision> Decisions);

internal sealed record ModuleManagementPruneDecision(string PackageId, string Version, string Path, string Action, string Reason);

internal sealed record ModuleManagementConfigurationWriteResponse(bool RequiresRestart, string Message);
