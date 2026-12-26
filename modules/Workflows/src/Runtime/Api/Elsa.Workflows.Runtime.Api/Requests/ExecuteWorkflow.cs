using System.Text.Json;
using Elsa.Mediator.Core.Contracts;
using Elsa.Workflows.Runtime.Api.Models;

namespace Elsa.Workflows.Runtime.Api.Requests;

/// <summary>
/// Starts a published workflow by artifact id. <see cref="Inputs"/> carries caller-supplied workflow inputs
/// (name → JSON value) threaded into the start dispatch so <c>input.*</c> expressions resolve to them (#286);
/// null/empty when the caller supplies none. <see cref="SourceReferenceId"/> disambiguates multiple live publications;
/// the server validates it against the route artifact and derives all version facts from the matched reference.
/// <see cref="IdempotencyKey"/> makes a retried start return the first run instead of starting another: the server scopes
/// it to the tenant and artifact, remembers it for the engine's receipt window, and refuses it with a conflict when the
/// repeat would start something different.
/// <see cref="CorrelationId"/> becomes the correlation id of the run. An activation strategy such as Correlated singleton needs one.
/// The artifact id is bound from the route, the remaining values from the body.
/// </summary>
public sealed record ExecuteWorkflow(
    string ArtifactId,
    IReadOnlyDictionary<string, JsonElement>? Inputs = null,
    string? SourceReferenceId = null,
    string? IdempotencyKey = null,
    string? CorrelationId = null)
    : IRequest<WorkflowExecutionStartDispatchView>;
