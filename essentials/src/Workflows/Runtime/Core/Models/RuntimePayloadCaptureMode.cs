namespace Elsa.Workflows.Runtime.Core.Models;

/// <summary>What a run keeps of a value: the value itself, or only that it existed.</summary>
public enum RuntimePayloadCaptureMode
{
    MetadataOnly,
    Payload
}
