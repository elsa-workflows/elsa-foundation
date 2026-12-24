namespace Elsa3.Models;

/// <summary>A converted node's source-authored canvas position, keyed by its Elsa 4 node identity.</summary>
public sealed record Elsa3ConvertedNodePosition(string NodeId, double X, double Y);