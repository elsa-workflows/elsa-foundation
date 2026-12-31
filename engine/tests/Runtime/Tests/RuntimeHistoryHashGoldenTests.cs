using System.Buffers.Binary;
using System.Text.Json;
using Elsa.Workflows.Runtime.Core.Models;
using Xunit;

namespace Elsa.Workflows.Runtime.Tests;

public sealed class RuntimeHistoryHashGoldenTests
{
    public static IEnumerable<object[]> Vectors()
    {
        using var source = typeof(RuntimeHistoryHashGoldenTests).Assembly.GetManifestResourceStream("history-hash-vectors.json")!;
        using var document = JsonDocument.Parse(source);
        return document.RootElement.EnumerateArray().Select(item => new object[] { item.Clone() }).ToArray();
    }

    [Theory]
    [MemberData(nameof(Vectors))]
    public void Replay_identity_pins_independent_canonical_preimages(JsonElement vector)
    {
        var family = vector.GetProperty("family").GetString();
        var fields = vector.GetProperty("fields").EnumerateArray().Select(Decode).ToArray();
        var actual = family == "id"
            ? RuntimeHistoryIdentity.CreateId(fields[0]!, fields[1]!, fields[2]!)
            : RuntimeHistoryIdentity.CreateBinding(fields);
        var expected = (family == "id" ? "history:" : "") + vector.GetProperty("sha256").GetString();
        Assert.True(actual == expected, family + "/" + vector.GetProperty("name").GetString() +
            ": First-stable hash freeze: changes require an explicit identity/migration decision.");
    }

    private static string? Decode(JsonElement encoded)
    {
        if (encoded.ValueKind == JsonValueKind.Null) return null;
        var bytes = Convert.FromBase64String(encoded.GetString()!);
        var chars = new char[bytes.Length / 2];
        for (var i = 0; i < chars.Length; i++) chars[i] = (char)BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(i * 2, 2));
        return new string(chars);
    }
}
