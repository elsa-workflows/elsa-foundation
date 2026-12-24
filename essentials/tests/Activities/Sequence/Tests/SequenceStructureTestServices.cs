using System.Text.Json;
using Elsa.Activities.Sequence.Models;
using Elsa.Workflows.Design.Core.Contracts;
using Elsa.Workflows.Design.Core.Models;
using Elsa.Workflows.Design.Core.Services;
using Microsoft.Extensions.DependencyInjection;
using SequenceActivity = Elsa.Activities.Sequence.Activities.Sequence;

namespace Elsa.Activities.Sequence.Tests;

/// <summary>Fresh Sequence structure services for one test; dispose it with the test.</summary>
internal sealed class SequenceStructureTestServices : IDisposable
{
    private readonly ServiceProvider _provider;

    public SequenceStructureTestServices()
    {
        var services = new ServiceCollection();
        new ActivitiesSequenceFeature().ConfigureServices(services);
        services.AddSingleton<IActivityStructureService, DefaultActivityStructureService>();
        _provider = services.BuildServiceProvider();
        Structures = _provider.GetRequiredService<IActivityStructureService>();
    }

    public IActivityStructureService Structures { get; }

    public void Dispose() => _provider.Dispose();

    // Written with the baseline naming the structure owner reads with, so member names match.
    public static ActivityNode Sequence(params string[] children) =>
        new("sequence", "sequence@1", [], [], new ActivityNodeStructure(
            SequenceActivity.StructureKind,
            SequenceActivity.StructureSchemaVersion,
            JsonSerializer.SerializeToElement(new SequenceAuthoredStructure(
                children.Select(id => new ActivityNode(id, "test@1", [], [])).ToArray()), Elsa.Serialization.Core.JsonBaseline.Options)));
}
