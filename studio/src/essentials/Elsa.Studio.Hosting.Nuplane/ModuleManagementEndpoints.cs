using Elsa.Api.AspNetCore;
using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.Studio.Api.Authorization;
using Elsa.Studio.Api.Contracts;
using Microsoft.Extensions.Options;
using global::Nuplane.Admin;
using global::Nuplane.Abstractions;
using global::Nuplane.Abstractions.PackageStoreProtection;
using global::Nuplane.Feeds.Configuration;
using global::Nuplane.Feeds.Setup;

namespace Elsa.Studio.Hosting.Nuplane;

internal static class ModuleManagementEndpoints
{
    private static readonly System.Text.Json.JsonSerializerOptions WireJson = CreateWireJson();

    private static System.Text.Json.JsonSerializerOptions CreateWireJson()
    {
        var options = Elsa.Serialization.Core.JsonBaseline.CreateCopy();
        Elsa.Serialization.Core.StrictDateTimeConverters.Configure(options, apiMode: true);
        options.MakeReadOnly();
        return options;
    }

    internal const string FeedPrefix = "Nuplane:Setup:Feeds";
    private static readonly JsonSerializerOptions JsonOptions = new(Elsa.Serialization.Core.JsonBaseline.Options);

    public static void Map(IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/_elsa/module-management").WithElsaJsonResponseHeaders();
        group.MapGet("/registry", RegistryAsync).RequireAuthorization(StudioBridgeAuthorization.ModuleManagementReadPolicyName);
        group.MapPost("/packages/upload", UploadAsync).RequireAuthorization(StudioBridgeAuthorization.ModuleManagementManagePolicyName)
            .Accepts<IFormFile>("multipart/form-data").DisableAntiforgery();
        group.MapDelete("/packages/drop-folder/{fileName}", DeleteAsync).RequireAuthorization(StudioBridgeAuthorization.ModuleManagementManagePolicyName);
        group.MapPost("/reconcile", ReconcileAsync).RequireAuthorization(StudioBridgeAuthorization.ModuleManagementManagePolicyName);
        group.MapPost("/feeds", AddFeedAsync).RequireAuthorization(StudioBridgeAuthorization.ModuleManagementManagePolicyName);
        group.MapPut("/feeds/{name}", UpdateFeedAsync).RequireAuthorization(StudioBridgeAuthorization.ModuleManagementManagePolicyName);
        group.MapDelete("/feeds/{name}", DeleteFeedAsync).RequireAuthorization(StudioBridgeAuthorization.ModuleManagementManagePolicyName);
    }

    private static async Task<IResult> RegistryAsync(IStudioModuleManifestProvider manifests, PackageContentReader reader,
        StudioNuplaneSettings settings, ManagementConfigurationStore management, IConfiguration configuration,
        IWebHostEnvironment environment, HttpContext context)
    {
        try
        {
            // Hosting's root adapter borrows the selected shell across the asynchronous manifest query.
            var modules = await manifests.GetModuleRegistry(context.RequestAborted);
            var snapshot = await reader.GetPackagesAsync(context.RequestAborted);
            var diagnostics = new List<ModuleManagementDiagnostic>();
            var packages = new List<ModuleManagementPackage>();
            foreach (var package in snapshot.Packages)
                packages.Add(await PackageRegistryReader.ReadAsync(package, reader, diagnostics, context.RequestAborted));
            var policy = management.ReadRetention();
            var feedDeclarations = StudioNuplaneSettings.ReadFeeds(configuration.GetSection(FeedPrefix));
            var canManageFeeds = management.CanWrite(FeedPrefix) &&
                feedDeclarations.All(feed => feed.IsArray);
            return Results.Json(new ModuleManagementRegistryResponse(
                new("studio", "Studio", environment.ApplicationName, environment.ContentRootPath), DateTimeOffset.UtcNow,
                modules.Modules.Select(module => ModuleManagementModule.FromStudioModule(module, environment.ApplicationName)).ToArray(),
                packages, DropFolderPackages(settings.DropFolder), ReadFeeds(feedDeclarations),
                new(policy.KeepNewestInactiveVersionsPerPackage, policy.Status),
                new(true, canManageFeeds, true, true, true,
                    management.CanWrite(ManagementConfigurationStore.RetentionPrefix)), diagnostics), options: WireJson);
        }
        catch (StudioModuleDiscoveryBusyException)
        {
            return ActiveShellStudioApiEndpoint.Busy(context);
        }
        catch (PackageStoreAdmissionException error)
        {
            context.Response.Headers.RetryAfter = "1";
            return Results.Json(new { Error = "The package registry is temporarily unavailable.", Reason = error.Reason.ToString() }, statusCode: 503, options: WireJson);
        }
    }

    private static async Task<IResult> UploadAsync(HttpRequest request, StudioNuplaneSettings settings,
        IServiceScopeFactory scopes, IHostApplicationLifetime lifetime, ILoggerFactory logs, CancellationToken cancellationToken)
    {
        if (!request.HasFormContentType) return Error("Expected multipart form data.");
        IFormCollection form;
        try { form = await request.ReadFormAsync(cancellationToken); }
        catch (InvalidDataException) { return Error("The multipart form is invalid."); }
        var file = form.Files.GetFile("package") ?? form.Files.FirstOrDefault();
        if (file is null || file.Length == 0) return Error("Choose a non-empty .nupkg file.");
        if (FileNameError(file.FileName) is { } invalid) return Error(invalid);
        Directory.CreateDirectory(settings.DropFolder);
        var destination = Path.Combine(settings.DropFolder, file.FileName);
        var temporary = Path.Combine(settings.DropFolder, $".{Guid.NewGuid():N}.upload");
        try
        {
            await using (var output = File.Create(temporary)) await file.CopyToAsync(output, cancellationToken);
            try
            {
                using var archive = ZipFile.OpenRead(temporary);
                _ = archive.Entries.Count;
            }
            catch (Exception error) when (error is InvalidDataException or IOException)
            {
                return Error("The uploaded file is not a valid .nupkg package.");
            }
            File.Move(temporary, destination, overwrite: true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
        QueueReconciliation(scopes, lifetime, logs, "package upload");
        return Results.Json(new ModuleManagementUploadResponse(file.FileName, destination, file.Length,
            ModuleManagementReconcileResponse.Deferred("Package uploaded; Nuplane reconciliation is scheduled. Discovery and activation depend on the configured sources and loading policy."), true, false), options: WireJson);
    }

    private static Task<IResult> DeleteAsync(string fileName, StudioNuplaneSettings settings, IServiceScopeFactory scopes,
        IHostApplicationLifetime lifetime, ILoggerFactory logs)
    {
        if (FileNameError(fileName) is { } invalid) return Task.FromResult(Error(invalid));
        var path = Path.Combine(settings.DropFolder, fileName);
        if (!File.Exists(path)) return Task.FromResult<IResult>(Results.Json(new ModuleManagementErrorResponse("Package was not found in the installed drop folder."), options: WireJson, statusCode: 404));
        File.Delete(path);
        QueueReconciliation(scopes, lifetime, logs, "package deletion");
        return Task.FromResult<IResult>(Results.Json(new ModuleManagementDeleteResponse(fileName, path,
            ModuleManagementReconcileResponse.Deferred("Package deleted from the drop folder; Nuplane reconciliation is scheduled."), true, false), options: WireJson));
    }

    private static async Task<IResult> ReconcileAsync(INuplaneAdminOperations admin, CancellationToken cancellationToken)
    {
        var outcome = await admin.TriggerReconcileAsync(cancellationToken);
        return Results.Json(new ModuleManagementOperationResponse("reconcile", ModuleManagementReconcileResponse.FromOutcome(outcome), true, false,
            "Nuplane reconciliation returned the reported outcome."), options: WireJson);
    }

    private static void QueueReconciliation(IServiceScopeFactory scopes, IHostApplicationLifetime lifetime, ILoggerFactory logs, string operation)
    {
        var stopping = lifetime.ApplicationStopping;
        var logger = logs.CreateLogger("Elsa.Studio.Hosting.Nuplane.ModuleManagement");
        _ = Task.Run(async () =>
        {
            if (stopping.IsCancellationRequested) return;
            try
            {
                using var scope = scopes.CreateScope();
                var outcome = await scope.ServiceProvider.GetRequiredService<INuplaneAdminOperations>().TriggerReconcileAsync(stopping);
                logger.LogInformation("Nuplane reconciliation after {Operation}: {Outcome}, correlation {CorrelationId}, reason {ReasonCode}.",
                    operation, outcome.OutcomeCode, outcome.CorrelationId, outcome.ReasonCode);
            }
            catch (OperationCanceledException) when (stopping.IsCancellationRequested) { }
            catch (ObjectDisposedException) when (stopping.IsCancellationRequested) { }
            catch (Exception error) { logger.LogError(error, "Nuplane reconciliation failed after {Operation}.", operation); }
        });
    }

    private static Task<IResult> AddFeedAsync(ModuleManagementFeed feed, ManagementConfigurationStore store, CancellationToken token)
    {
        if (FeedError(feed) is { } invalid) return Task.FromResult(Error(invalid));
        return MutateFeedsAsync(store, token, (feeds, _) =>
        {
            if (IndexOf(feeds, feed.Name) >= 0) return Results.Json(new ModuleManagementErrorResponse($"Feed '{feed.Name}' already exists."), options: WireJson, statusCode: 409);
            feeds.Add(FeedJson(feed, feed.Name));
            return Results.Json(new ModuleManagementConfigurationWriteResponse(true, "Feed added. Restart the host to activate registration changes."), options: WireJson, statusCode: StatusCodes.Status200OK);
        });
    }

    private static Task<IResult> UpdateFeedAsync(string name, ModuleManagementFeed feed, ManagementConfigurationStore store,
        IOptionsSnapshot<FeedResolutionOptions> options, CancellationToken token)
    {
        if (FeedError(feed with { Name = name }) is { } invalid) return Task.FromResult(Error(invalid));
        return MutateFeedsAsync(store, token, (feeds, document) =>
        {
            var index = IndexOf(feeds, name);
            if (index < 0) return Results.Json(new ModuleManagementErrorResponse($"Feed '{name}' was not found."), options: WireJson, statusCode: 404);
            var existing = feeds[index] as JsonObject;
            if (IsCacheOnlyFeed(existing)) return ReadOnlyFeed(name);
            if (!SameAddress(feed, existing) && HasTrustOverrides(name, document, options)) return FeedHasTrustOverrides(name);
            feeds[index] = FeedJson(feed, name, existing);
            return Results.Json(new ModuleManagementConfigurationWriteResponse(true, "Feed updated. Restart the host to activate registration changes."), options: WireJson, statusCode: StatusCodes.Status200OK);
        });
    }

    private static Task<IResult> DeleteFeedAsync(string name, ManagementConfigurationStore store,
        IOptionsSnapshot<FeedResolutionOptions> options, CancellationToken token) =>
        MutateFeedsAsync(store, token, (feeds, document) =>
        {
            var index = IndexOf(feeds, name);
            if (index < 0) return Results.Json(new ModuleManagementErrorResponse($"Feed '{name}' was not found."), options: WireJson, statusCode: 404);
            if (IsCacheOnlyFeed(feeds[index] as JsonObject)) return ReadOnlyFeed(name);
            if (HasTrustOverrides(name, document, options)) return FeedHasTrustOverrides(name);
            feeds.RemoveAt(index);
            return Results.Json(new ModuleManagementConfigurationWriteResponse(true, "Feed deleted. Restart the host to activate registration changes."), options: WireJson, statusCode: StatusCodes.Status200OK);
        });

    private static async Task<IResult> MutateFeedsAsync(ManagementConfigurationStore store, CancellationToken token, Func<JsonArray, JsonObject, IResult> mutate)
    {
        IResult result = Results.BadRequest();
        try
        {
            await store.MutateIfAsync(FeedPrefix, document =>
            {
                var setup = ManagementConfigurationStore.Object(ManagementConfigurationStore.Object(document, "Nuplane"), "Setup");
                var existing = setup["Feeds"];
                var feeds = existing switch
                {
                    JsonArray array => array,
                    // Nuplane treats configuration keys made up entirely of ASCII digits as array entries.
                    JsonObject keyed when keyed.All(entry => entry.Key.Length > 0 && entry.Key.All(char.IsAsciiDigit)) =>
                        new JsonArray(keyed.OrderBy(entry => entry.Key, ConfigurationKeyComparer.Instance)
                            .Select(entry => entry.Value?.DeepClone()).ToArray()),
                    null => new JsonArray(),
                    _ => null
                };
                if (feeds is null)
                {
                    result = ReadOnlyConfiguration("Studio feed management requires feeds to be configured as a JSON array.");
                    return false;
                }

                result = mutate(feeds, document);
                if (result is not IStatusCodeHttpResult { StatusCode: >= 200 and < 300 })
                    return false;

                if (existing is not JsonArray)
                    setup["Feeds"] = feeds;
                return true;
            }, token);
            return result;
        }
        catch (ConfigurationReadOnlyException error) { return ReadOnlyConfiguration(error.Message); }
        catch (OptionsValidationException)
        {
            return ReadOnlyConfiguration("Correct the Nuplane feed resolution settings before changing feed addresses or deleting feeds.");
        }
        catch (StudioHostingException error) { return Results.Json(new { Error = error.Message }, statusCode: StatusCodes.Status503ServiceUnavailable, options: WireJson); }
    }

    // The response projects public feed fields only; credentials stay in host configuration (#3735).
    private static IReadOnlyList<ModuleManagementRegistryFeed> ReadFeeds(
        IReadOnlyList<StudioNuplaneSettings.FeedSection> declarations) =>
        declarations.Where(declaration => !string.IsNullOrWhiteSpace(declaration.Name))
            .OrderBy(declaration => declaration.Name, StringComparer.OrdinalIgnoreCase)
            .Select(declaration =>
            {
                var feed = declaration.Section;
                return new ModuleManagementRegistryFeed(
                    declaration.Name, feed["ServiceIndex"], feed["DirectoryPath"], feed.GetValue<bool>("IncludeAll"),
                    feed.GetSection("IncludePatterns").GetChildren().Select(item => item.Value).OfType<string>().ToArray(),
                    new(feed.GetValue<bool?>("Directory:Watch") ?? true, feed["Directory:DebounceWindow"] ?? "00:00:01"))
                {
                    Trust = feed.GetValue<FeedTrustLevel>("Trust") == FeedTrustLevel.Trusted
                        ? nameof(FeedTrustLevel.Trusted)
                        : nameof(FeedTrustLevel.Untrusted)
                };
            }).ToArray();

    private static JsonObject FeedJson(ModuleManagementFeed feed, string name, JsonObject? previous = null)
    {
        var result = previous?.DeepClone().AsObject() ?? new JsonObject();
        result["Name"] = name;
        if (feed.Trust is { } trust)
            result["Trust"] = IsTrustDecision(trust, FeedTrustLevel.Trusted) ? nameof(FeedTrustLevel.Trusted) : nameof(FeedTrustLevel.Untrusted);
        else if (!SameAddress(feed, previous))
            result.Remove("Trust");
        result["ServiceIndex"] = feed.ServiceIndex;
        result["DirectoryPath"] = feed.DirectoryPath;
        // A write without a credential keeps the stored one for the same service index: the browser never receives it, so it
        // cannot send it back. A new service index never inherits the credential issued for the old one.
        if (!string.IsNullOrWhiteSpace(feed.Credentials)) result["Credentials"] = feed.Credentials;
        else if (!string.Equals((string?)previous?["ServiceIndex"], feed.ServiceIndex, StringComparison.Ordinal)) result.Remove("Credentials");
        result["IncludeAll"] = feed.IncludeAll;
        result["IncludePatterns"] = JsonSerializer.SerializeToNode(feed.IncludePatterns ?? [], JsonOptions);
        var directory = ManagementConfigurationStore.Object(result, "Directory");
        directory["Watch"] = feed.Directory?.Watch ?? true;
        directory["DebounceWindow"] = feed.Directory?.DebounceWindow ?? "00:00:01";
        return result;
    }

    private static bool SameAddress(ModuleManagementFeed feed, JsonObject? previous) =>
        string.Equals((string?)previous?["ServiceIndex"], feed.ServiceIndex, StringComparison.Ordinal) &&
        string.Equals((string?)previous?["DirectoryPath"], feed.DirectoryPath, StringComparison.Ordinal);

    private static bool HasTrustOverrides(string name, JsonObject document, IOptionsSnapshot<FeedResolutionOptions> options)
    {
        // The owned file can contain a pending override before its configuration provider reloads.
        var overrides = (document["Nuplane"] as JsonObject)?["FeedResolution"] as JsonObject;
        IEnumerable<JsonNode?> stored = overrides?["TrustOverrides"] switch
        {
            JsonArray array => array,
            JsonObject keyed => keyed.Select(entry => entry.Value),
            _ => []
        };
        return stored.OfType<JsonObject>().Any(entry =>
                   string.Equals(entry["FeedName"]?.ToString(), name, StringComparison.OrdinalIgnoreCase)) ||
               options.Value.TrustOverrides.Any(item => string.Equals(item.FeedName, name, StringComparison.OrdinalIgnoreCase));
    }

    private static IResult FeedHasTrustOverrides(string name) =>
        ReadOnlyConfiguration($"Remove the package trust overrides for '{name}' before changing its address or deleting it.");

    private static int IndexOf(JsonArray feeds, string name)
    {
        for (var index = 0; index < feeds.Count; index++)
            if (string.Equals((string?)feeds[index]?["Name"], name, StringComparison.OrdinalIgnoreCase)) return index;
        return -1;
    }

    private static bool IsCacheOnlyFeed(JsonObject? feed) =>
        !string.IsNullOrWhiteSpace((string?)feed?["DirectoryPath"]) &&
        feed?["Directory"] is JsonObject directory && StudioNuplaneSettings.IsCacheRole(directory["Role"]?.ToString());

    private static IResult ReadOnlyFeed(string name) =>
        ReadOnlyConfiguration($"Cache-only feed '{name}' is read-only.");

    private static IResult ReadOnlyConfiguration(string error) =>
        Results.Json(new { Error = error, Code = "configuration-read-only" }, options: WireJson, statusCode: 409);

    private static bool IsTrustDecision(string? trust, FeedTrustLevel level) =>
        string.Equals(trust, level.ToString(), StringComparison.OrdinalIgnoreCase);

    private static string? FeedError(ModuleManagementFeed feed)
    {
        if (string.IsNullOrWhiteSpace(feed.Name)) return "Feed name is required.";
        if (feed.Name != feed.Name.Trim()) return "Feed names cannot start or end with whitespace.";
        if (string.Equals(feed.Name, StudioNuplaneSettings.FallbackFeedName, StringComparison.OrdinalIgnoreCase)) return "That feed name is reserved for Studio.";
        if (feed.Trust is { } trust && !IsTrustDecision(trust, FeedTrustLevel.Trusted) && !IsTrustDecision(trust, FeedTrustLevel.Untrusted))
            return "Feed trust must be Trusted or Untrusted.";
        if (!string.IsNullOrWhiteSpace(feed.ServiceIndex) && !string.IsNullOrWhiteSpace(feed.DirectoryPath)) return "Choose a service index or a directory path, not both.";
        if (string.IsNullOrWhiteSpace(feed.ServiceIndex) && string.IsNullOrWhiteSpace(feed.DirectoryPath)) return "A service index or directory path is required.";
        if (!string.IsNullOrWhiteSpace(feed.ServiceIndex) && (!Uri.TryCreate(feed.ServiceIndex, UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http"))) return "The service index must be an absolute HTTP or HTTPS URL.";
        if (feed.DirectoryPath?.Contains('\0') == true) return "The directory path is invalid.";
        if (feed.IncludePatterns?.Any(string.IsNullOrWhiteSpace) == true) return "Include patterns must be non-blank strings.";
        if (feed.Directory is { } directory && (!TimeSpan.TryParse(directory.DebounceWindow, out var delay) || delay < TimeSpan.Zero)) return "Directory debounce must be a nonnegative time span.";
        return null;
    }

    private static string? FileNameError(string? name) =>
        string.IsNullOrWhiteSpace(name) || name.IndexOfAny(['/', '\\', ':', '\0']) >= 0 || Path.GetFileName(name) != name
            ? "A bare .nupkg file name is required."
            : !string.Equals(Path.GetExtension(name), ".nupkg", StringComparison.OrdinalIgnoreCase) ? "Only .nupkg files can be uploaded." : null;

    private static IReadOnlyList<ModuleManagementDropFolderPackage> DropFolderPackages(string path) => !Directory.Exists(path) ? [] :
        Directory.EnumerateFiles(path, "*.nupkg", SearchOption.TopDirectoryOnly).Select(path => new FileInfo(path))
            .Select(file => new ModuleManagementDropFolderPackage(file.Name, file.FullName, file.Length, file.LastWriteTimeUtc))
            .OrderBy(file => file.FileName, StringComparer.OrdinalIgnoreCase).ToArray();

    private static IResult Error(string message) => Results.Json(new ModuleManagementErrorResponse(message), options: WireJson, statusCode: 400);
}
