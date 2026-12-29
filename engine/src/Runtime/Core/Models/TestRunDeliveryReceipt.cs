using System.Text.Json;

namespace Elsa.Workflows.Runtime.Core.Models;

/// <summary>Identifies one manual delivery to a waiting test run, so that a retry of the same delivery is recognized.</summary>
public sealed record TestRunDeliveryReceipt
{
    public TestRunDeliveryReceipt(string testRunId, string deliveryId, string waitId, string configurationDigest, string? stimulusDigest = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(testRunId);
        ArgumentException.ThrowIfNullOrWhiteSpace(waitId);
        if (!Guid.TryParseExact(deliveryId, "D", out _))
            throw new ArgumentException("Test delivery ID must be a UUID.", nameof(deliveryId));
        ArgumentNullException.ThrowIfNull(configurationDigest);
        if (configurationDigest.Length != 64 || configurationDigest.Any(character => !Uri.IsHexDigit(character)))
            throw new ArgumentException("Test delivery digest must be SHA-256 hex.", nameof(configurationDigest));
        TestRunId = testRunId;
        DeliveryId = Guid.Parse(deliveryId).ToString("D");
        WaitId = waitId;
        ConfigurationDigest = configurationDigest.ToLowerInvariant();
        if (stimulusDigest is not null && (stimulusDigest.Length != 64 || stimulusDigest.Any(character => !Uri.IsHexDigit(character))))
            throw new ArgumentException("Test stimulus digest must be SHA-256 hex.", nameof(stimulusDigest));
        StimulusDigest = stimulusDigest?.ToLowerInvariant();
    }

    public string TestRunId { get; }
    public string DeliveryId { get; }
    public string WaitId { get; }
    public string ConfigurationDigest { get; }
    public string? StimulusDigest { get; }

    public static string Digest(JsonElement? payload) =>
        payload is { } value ? Elsa.Serialization.Core.JsonHashInput.Hash(value) : Elsa.Serialization.Core.JsonHashInput.HashJson("null");
}
