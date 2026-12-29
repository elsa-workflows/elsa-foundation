using Elsa.Workflows.Publishing.Api.Models;

namespace Elsa.Workflows.Publishing.Api.Requests;

/// <summary>
/// Lists catalog rows the publishing surface can construct, optionally filtered by stable Runtime consumer key.
/// </summary>
internal sealed record ListConstructableActivities(string? ConsumerKey = null);
