namespace Elsa.Integrations.Connectors.Microsoft365;

/// <summary>Upload-session chunking. Tests override the chunk size to force multiple chunks.</summary>
internal sealed class Microsoft365UploadOptions
{
    public static Microsoft365UploadOptions Default { get; } = new();

    public int SimpleUploadMaxBytes { get; init; } = Microsoft365Api.SimpleUploadMaxBytes;

    public int ChunkSizeBytes { get; init; } = Microsoft365Api.DefaultUploadChunkSizeBytes;
}
