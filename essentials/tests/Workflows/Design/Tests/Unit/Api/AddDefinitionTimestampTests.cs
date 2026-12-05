using Elsa.Workflows.Design.Api.Endpoints.Definitions.Add;
using Elsa.Workflows.Design.Api.Models;
using Elsa.Workflows.Design.Persistence.Core.Contracts;
using Elsa.Workflows.Design.Persistence.Core.Models;
using Elsa.Workflows.Design.Persistence.Core.Stores;
using Elsa.Workflows.Design.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Elsa.Workflows.Design.Tests.Unit.Api;

public sealed class AddDefinitionTimestampTests
{
    [Fact]
    public async Task Create_and_retry_return_the_timestamps_persisted_at_creation()
    {
        await using var host = await DesignAdmissionTestHost.CreateAsync();
        var request = new AddDefinition("timestamp-regression", "Timestamp example", Description: null);

        Task<WorkflowDefinitionDetailsView> CreateAsync() =>
            host.CallAsync<Endpoint, WorkflowDefinitionDetailsView>(
                endpoint => endpoint.HandleAsync(request, CancellationToken.None));

        var created = await CreateAsync();
        var stored = await host.InScopeAsync(services =>
            services.GetRequiredService<IWorkflowDefinitionStore>().GetAsync(created.Definition.Id));
        var oldName = stored.Name;
        var updated = await host.InScopeAsync(async services =>
        {
            var definition = await services.GetRequiredService<IWorkflowDefinitionStore>().GetAsync(stored.Id);
            definition.Name = "Edited after creation";
            await services.GetRequiredService<ISaveWorkflowDefinitionCommand>().Execute(
                new DesignOperationKey("timestamp-regression-edit"), definition);
            return definition;
        });
        var retried = await CreateAsync();

        Assert.NotEqual(default, stored.CreatedAt);
        Assert.NotEqual(default, stored.LastModifiedAt);
        Assert.NotEqual(oldName, updated.Name);
        Assert.NotEqual(stored.LastModifiedAt, updated.LastModifiedAt);
        Assert.Equal(created.Definition.Id, retried.Definition.Id);
        Assert.Equal(created.Draft!.Id, retried.Draft!.Id);
        Assert.Equal(oldName, retried.Definition.Name);
        Assert.Equal(stored.CreatedAt, created.Definition.CreatedAt);
        Assert.Equal(stored.LastModifiedAt, created.Definition.LastModifiedAt);
        Assert.Equal(stored.CreatedAt, retried.Definition.CreatedAt);
        Assert.Equal(stored.LastModifiedAt, retried.Definition.LastModifiedAt);
    }
}
