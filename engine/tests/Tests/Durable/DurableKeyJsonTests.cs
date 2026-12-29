using System.Text.Json;
using Elsa.Actors.Storage;
using Xunit;

namespace Elsa.Workflows.Engine.Tests.Durable;

public sealed class DurableKeyJsonTests
{
    [Fact]
    public void Key_values_keep_plain_strings_and_encode_only_unpaired_surrogates()
    {
        string[] keys = ["~x", "x", "\uD800", "\uDC00", "x\uD800", "\uD800x"];
        const string stored = """["~x","x",["2AA="],["3AA="],["AHjYAA=="],["2AAAeA=="]]""";

        Assert.Equal(stored, DurableKeyJson.WriteKeys(keys));
        Assert.Equal(keys, DurableKeyJson.ReadKeys(stored));
    }

    [Fact]
    public void A_literal_property_name_cannot_alias_an_encoded_key()
    {
        var entries = new Dictionary<string, int> { ["~x"] = 1, ["\uD800"] = 2, ["~2AA="] = 3 };
        const string stored = """{"~AH4AeA==":1,"~2AA=":2,"~AH4AMgBBAEEAPQ==":3}""";

        Assert.Equal(stored, DurableKeyJson.Write(entries));
        Assert.Equal(entries, DurableKeyJson.Read<Dictionary<string, int>>(stored));
    }

    [Fact]
    public void An_incomplete_UTF16_unit_is_rejected_as_a_value_and_as_a_property_name()
    {
        Assert.Throws<JsonException>(() => DurableKeyJson.Read<string>("""["AA=="]"""));
        Assert.Throws<JsonException>(() => DurableKeyJson.Read<Dictionary<string, int>>("""{"~AA==":1}"""));
    }
}
