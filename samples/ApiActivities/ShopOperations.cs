using System.Text.Json;
using Elsa.Activities;
using Microsoft.Extensions.DependencyInjection;

namespace ApiActivities;

/// <summary>One operation of the shop's API, as operations.json describes it.</summary>
public sealed record Operation(string Activity, string Description, string Path, Operation.Input[] Inputs, string Result, bool NeedsApiKey = false)
{
    public sealed record Input(string Name, string Type);
}

/// <summary>Makes an activity of each operation in operations.json. None of them has a class of its own.</summary>
public sealed class ShopOperations : IActivitySource
{
    /// <summary>The credential input of the operations that need the shop's API key.</summary>
    public const string ApiKey = "ApiKey";

    // Elsa asks for the activities in every service scope, so the file is read once.
    private static readonly Operation[] Operations = Read();

    public IEnumerable<ActivityRegistration> Activities() => Operations.Select(operation =>
        new ActivityRegistration(Describe(operation), (services, inputs) => new CallOperation(operation, inputs, services.GetRequiredService<HttpClient>())));

    /// <summary>Tells Elsa what it reads from a class otherwise: the name, the inputs, the result, and that the activity can wait.</summary>
    private static ActivityDescriptor Describe(Operation operation)
    {
        var inputs = operation.Inputs.Select(input => new ActivityInputDescriptor(input.Name, input.Type, Required: true));
        if (operation.NeedsApiKey)
            inputs = inputs.Append(new(ApiKey, "String", Required: true, IsSensitive: true, IsCredential: true));
        var name = operation.Activity[(operation.Activity.LastIndexOf('.') + 1)..];

        return new(operation.Activity, "1.0.0", ActivityKind.Waiting, [.. inputs], Outputs: [], Outcomes: ["Done"], Slots: [], Structure: null,
            IsTrigger: false, SideEffectProfile.External, EffectFree: false, WaitsOnTimerOnly: false, Background: null,
            new ActivityPresentation(name, Category: "Shop", operation.Description))
        {
            Result = new(operation.Result)
        };
    }

    private static Operation[] Read()
    {
        using var file = typeof(ShopOperations).Assembly.GetManifestResourceStream("operations.json")!;
        return JsonSerializer.Deserialize<Operation[]>(file, JsonSerializerOptions.Web)!;
    }
}
