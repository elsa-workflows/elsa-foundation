using Elsa.Actors.Addressing;
using Elsa.Actors.Core;
using Elsa.Actors.Durable;
using Elsa.Actors.Testing.InMemory;

namespace Elsa.Actors.Conformance;

/// <summary>The host supplies its real types, capture rules and mappers for the worker checks.</summary>
public interface IContributionSamples<TValue, TOutput>
    where TValue : class
    where TOutput : class
{
    static abstract ReadOnlySpan<ContributionRule> Supported { get; }
    static abstract ReadOnlySpan<InMemoryMapping> Mappings { get; }
    static abstract ContributionRule Value { get; }
    static abstract ContributionRule Output { get; }
    static abstract TValue Omitted(string key);
    static abstract TValue Recorded(byte[] payload);
    static abstract string Key(TValue value);
    static abstract byte[]? Payload(TValue value);
    static abstract TOutput Projection(string names, byte[]? bytes);
    static abstract byte[]? Body(TOutput output);
    static abstract ActorContributionContext[] Read(IWorkerStore store, CreationAddress address);
}
