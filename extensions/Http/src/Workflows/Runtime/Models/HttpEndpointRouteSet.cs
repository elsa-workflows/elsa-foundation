using Elsa.Http.Core.Models;

namespace Elsa.Workflows.Runtime.Http.Models;

/// <summary>The routes to load into the per-shell route table.</summary>
/// <param name="Routes">The routes to load.</param>
/// <param name="Fingerprint">Identifies the durable rows <paramref name="Routes"/> came from.</param>
public sealed record HttpEndpointRouteSet(IReadOnlyCollection<HttpRouteData> Routes, string Fingerprint);
