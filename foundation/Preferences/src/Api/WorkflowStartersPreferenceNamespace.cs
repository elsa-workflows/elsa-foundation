using System.Text.Json;
using Elsa.Studio.Preferences.Core;

namespace Elsa.Studio.Preferences.Api;

/// <summary>The built-in workflow starting points that an administrator hides: <c>{ "hidden": ["http"] }</c>.</summary>
internal sealed class WorkflowStartersPreferenceNamespace : ObjectPreferenceNamespace
{
    public override string Name => "workflow-starters";
    public override int MaxBytes => 4096;

    public override bool Validate(JsonElement value) =>
        value.ValueKind == JsonValueKind.Object
        && value.EnumerateObject().Count() == 1
        && value.TryGetProperty("hidden", out var hidden)
        && hidden.ValueKind == JsonValueKind.Array
        && hidden.EnumerateArray().All(id => id.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(id.GetString()));
}
