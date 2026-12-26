using System.Buffers.Binary;
using System.Text;

namespace Elsa.Workflows.Engine.Durable;

/// <summary>The last actor a list page returned: its reference and the time the list sorts it by. The default is the start of a list.</summary>
internal readonly record struct ActorListBookmark(long SortAt, string? Reference)
{
    private const int ReferenceBytes = 64;
    internal const int Size = sizeof(long) + ReferenceBytes;

    internal static ActorListBookmark Read(ReadOnlySpan<byte> bytes) =>
        new(BinaryPrimitives.ReadInt64LittleEndian(bytes), Encoding.ASCII.GetString(bytes.Slice(sizeof(long), ReferenceBytes)));

    internal void Write(Span<byte> bytes)
    {
        BinaryPrimitives.WriteInt64LittleEndian(bytes, SortAt);
        Encoding.ASCII.GetBytes(Reference, bytes[sizeof(long)..]);
    }
}
