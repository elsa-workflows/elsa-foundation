using Elsa.Activities.Design.Api.Commands;
using Elsa.Activities.Design.Api.Requests;
using Elsa.Activities.Design.Core.Contracts;
using Elsa.Activities.Design.Core.Models;
using Elsa.Activities.Design.Core.Options;
using Elsa.Activities.Design.Core.Stores;
using Elsa.Activities.Design.Persistence.Core.Entities;
using Elsa.Activities.Design.Persistence.Core.Filters;
using Elsa.Activities.Design.Persistence.Core.Stores;
using Microsoft.Extensions.Options;

namespace Elsa.Activities.Design.Api.Services;

/// <summary>The availability settings and diagnostics operations the Design endpoints dispatch to.</summary>
public sealed class ActivityAvailabilityOperations(
    IActivityDefinitionStore definitionStore,
    IActivityAvailabilitySettingsStore settingsStore,
    IActivityAvailabilityDiagnosticsProjector diagnosticsProjector,
    IOptions<ActivityAvailabilityOptions> options,
    IActivityRegistry? activityRegistry = null,
    IActivityDefinitionVersionStore? versionStore = null) : IActivityAvailabilityOperations
{
    public async Task<ActivityAvailabilitySettings> GetSettingsAsync(GetActivityAvailabilitySettings request, CancellationToken cancellationToken)
    {
        var scope = string.IsNullOrWhiteSpace(request.Scope)
            ? ActivityAvailabilitySettings.HostDefaultScope
            : request.Scope;

        return await settingsStore.LoadAsync(scope, cancellationToken) ?? new ActivityAvailabilitySettings { Scope = scope };
    }

    public async Task<ActivityAvailabilityDiagnostics> ListDiagnosticsAsync(ListActivityAvailabilityDiagnostics request, CancellationToken cancellationToken)
    {
        var definitions = await definitionStore.ListAsync(new ActivityDefinitionFilter(), cancellationToken);
        var settings = await settingsStore.LoadAsync(ActivityAvailabilitySettings.HostDefaultScope, cancellationToken);

        var diagnostics = diagnosticsProjector.Project(definitions, options.Value, settings);
        if (activityRegistry is null || versionStore is null)
            return diagnostics;

        var registry = new ActivityRegistry(activityRegistry.All);
        var versions = await versionStore.ListByDefinitionIdsAsync(definitions.Select(definition => definition.Id), cancellationToken);
        var byId = definitions.ToDictionary(definition => definition.Id, StringComparer.Ordinal);
        var registeredTypes = registry.All.Select(registration => registration.Descriptor.Type).ToHashSet(StringComparer.Ordinal);
        var blocked = versions.GroupBy(version => version.DefinitionId, StringComparer.Ordinal)
            .Select(group => (group.Key, Refusals: group.OrderByDescending(version => version.SemVerSortKey, StringComparer.Ordinal)
                .Select(version => Refusal(version, byId[group.Key].ActivityTypeKey)).ToArray()))
            .Where(group => group.Refusals.All(reason => reason is not null))
            .ToDictionary(group => group.Key, group => group.Refusals[0]!, StringComparer.Ordinal);
        return diagnostics with
        {
            Items = diagnostics.Items.Select(item =>
                item.ActivityDefinitionId is { } id && blocked.TryGetValue(id, out var reason)
                    ? item with { State = ActivityAvailabilityDiagnosticState.BlockedByHostBaseline, Layer = ActivityAvailabilityPolicyLayer.HostBaseline, Reason = reason }
                    : item).ToArray()
        };

        string? Refusal(ActivityDefinitionVersion version, string key)
        {
            if (version.ConsumerKey is not (Constants.ActivityProvenanceConstants.ClrActivityConsumerKey or ActivityRegistry.CatalogConsumer) && !registeredTypes.Contains(key))
                return null;
            return registry.Find(key, version.Version) is { } registration
                ? registration.Unavailable
                : $"Install a compatible registration for {key} at pinned version {version.Version}.";
        }
    }

    public async Task<ActivityAvailabilitySettings> SaveSettingsAsync(SaveActivityAvailabilitySettings command, CancellationToken cancellationToken)
    {
        var settings = new ActivityAvailabilitySettings
        {
            Scope = string.IsNullOrWhiteSpace(command.Scope)
                ? ActivityAvailabilitySettings.HostDefaultScope
                : command.Scope,
            Mode = command.Mode,
            Rules = command.Rules ?? new ActivityAvailabilityRuleSet()
        };

        await settingsStore.SaveAsync(settings, cancellationToken);

        return settings;
    }
}

/// <summary>The availability operations seam, one method per route.</summary>
public interface IActivityAvailabilityOperations
{
    Task<ActivityAvailabilitySettings> GetSettingsAsync(GetActivityAvailabilitySettings request, CancellationToken cancellationToken);
    Task<ActivityAvailabilityDiagnostics> ListDiagnosticsAsync(ListActivityAvailabilityDiagnostics request, CancellationToken cancellationToken);
    Task<ActivityAvailabilitySettings> SaveSettingsAsync(SaveActivityAvailabilitySettings command, CancellationToken cancellationToken);
}
