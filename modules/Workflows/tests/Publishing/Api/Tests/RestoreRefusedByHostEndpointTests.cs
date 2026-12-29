using System.Net;
using Elsa.Workflows.Design.Persistence.Core.Stores;
using Elsa.Workflows.Publishing.Api.Handlers;
using Elsa.Workflows.Publishing.Api.Tests.Support;
using Elsa.Workflows.Publishing.Testing;
using System.Text;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Mediator.Core.Contracts;
using Elsa.Workflows.Design.Core.Models;
using Elsa.Workflows.Design.Persistence.Core.Entities;
using Elsa.Workflows.Design.Validations.Core.Contracts;
using Elsa.Workflows.Publishing.Core.Models;
using Elsa.Workflows.Publishing.Core.Requests;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Services.Executables;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace Elsa.Workflows.Publishing.Api.Tests;

/// <summary>
/// A retired publication that the host no longer accepts cannot be restored: the host's refusal arrives as a failed
/// activation, the restore fails, and the saved executable and the empty slot stay as they were.
/// </summary>
public sealed class RestoreRefusedByHostEndpointTests : IAsyncLifetime
{
    private const string VersionId = "version-restore-refused";
    private const string DefinitionId = "capture-definition";

    private readonly InMemoryWorkflowExecutableStore _executables = new();
    private bool _hostRefuses;
    private PublishingMinimalApiScenarioHost _host = null!;

    public async Task InitializeAsync() =>
        _host = await PublishingMinimalApiScenarioHost.StartAsync(
            requestSenderFactory: services => new PublishHandlerSender(services.GetRequiredService<IHttpContextAccessor>()),
            configureServices: ConfigureServices);

    public async Task DisposeAsync() => await _host.DisposeAsync();

    private void ConfigureServices(IServiceCollection services)
    {
        services.AddSingleton<IWorkflowDefinitionVersionStore>(new FakeVersionStore(
            new WorkflowDefinitionVersion(DefinitionId, "1.0.0")
            {
                Id = VersionId,
                Definition = new WorkflowDefinition { Id = DefinitionId, Name = "RestoreRefused" },
                State = WorkflowDefinitionState.Empty
            }));
        services.AddSingleton<IExpressionDraftSemanticValidator, ValidExpressions>();
        services.RemoveAll<IWorkflowExecutableStore>();
        services.AddSingleton<IWorkflowExecutableStore>(_executables);
        services.AddScoped<IWorkflowActivationCoordinator>(provider =>
        {
            var coordinator = SlotActivationCoordinator.From(provider);
            return _hostRefuses ? coordinator.FailAt(WorkflowActivationStep.ServingCheck, "The host no longer serves this workflow.") : coordinator;
        });
        // The capture seams register canned slot lifecycle stubs; this test needs the real handlers.
        services.RemoveAll<IPublicationSlotUnpublisher>();
        services.AddScoped<IPublicationSlotUnpublisher, PublicationSlotUnpublisher>();
        services.RemoveAll<IPublicationSlotRestorer>();
        services.AddScoped<IPublicationSlotRestorer, PublicationSlotRestorer>();
    }

    [Fact]
    public async Task Restoring_a_retired_publication_the_host_now_refuses_fails_and_keeps_the_executable()
    {
        using var publish = await SendAsync(HttpMethod.Post, $"/publishing/workflows/{VersionId}/publish", "{}");
        Assert.True(publish.IsSuccessStatusCode, $"{(int)publish.StatusCode}: {await publish.Content.ReadAsStringAsync()}");
        using var unpublish = await SendAsync(HttpMethod.Delete, $"/publishing/workflows/{DefinitionId}/slots/default", null);
        Assert.True(unpublish.IsSuccessStatusCode, $"{(int)unpublish.StatusCode}: {await unpublish.Content.ReadAsStringAsync()}");
        var saved = Assert.Single(await _executables.ListAllAsync());

        _hostRefuses = true;
        using var restore = await SendAsync(HttpMethod.Post, $"/publishing/workflows/{DefinitionId}/slots/default/restore", "{}");

        var problem = await restore.Content.ReadAsStringAsync();
        CodedProblemAssertions.AssertCodedProblem(restore, problem, HttpStatusCode.Conflict, "trigger_conflict");
        Assert.Contains("The host no longer serves this workflow.", problem);
        Assert.Equal(saved.Identity.ArtifactHash, Assert.Single(await _executables.ListAllAsync()).Identity.ArtifactHash);
        var slot = await _host.Services.GetRequiredService<IWorkflowActivationAuthority>().FindAsync(DefinitionId, "default");
        Assert.NotNull(slot);
        Assert.Null(slot.ActiveActivationId);
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string route, string? body)
    {
        using var request = new HttpRequestMessage(method, route);
        if (body is not null)
            request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        request.Headers.TryAddWithoutValidation(PublishingCompatibilityCases.IdentityHeader, "trusted-success");
        return await _host.Client.SendAsync(request);
    }

    private sealed class PublishHandlerSender(IHttpContextAccessor accessor) : IRequestSender
    {
        public async Task<T> Send<T>(IRequest<T> request, CancellationToken cancellationToken = default) where T : notnull =>
            (T)(object)await accessor.HttpContext!.RequestServices
                .GetRequiredService<IRequestHandler<PublishWorkflow, PublishedWorkflowView>>()
                .Handle((PublishWorkflow)(object)request, cancellationToken);
    }

    private sealed class ValidExpressions : IExpressionDraftSemanticValidator
    {
        public ValueTask<ExpressionDraftValidationResult> ValidateAsync(
            WorkflowDefinitionState state,
            string documentScope,
            CancellationToken cancellationToken) =>
            ValueTask.FromResult(new ExpressionDraftValidationResult(ExpressionDraftValidationState.Valid, []));
    }
}
