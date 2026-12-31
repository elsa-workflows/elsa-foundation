#pragma warning disable ELSAEXP001 // The store of the engine is the only user of this API.
using System.Text;
using Elsa.Actors.Persistence.EntityFrameworkCore;
using Xunit;

namespace Elsa.Persistence.EntityFrameworkCore.Migrations.Tests.StoredData;

public sealed class CompressedContentTests
{
    private static readonly byte[] Large = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("""{"customer":"Zoë"}""", 200)));

    /// <summary>A database holds this value. When it can't be read any more, neither can the runs that are stored like it.</summary>
    [Fact]
    public void Content_that_an_earlier_build_compressed_can_still_be_read() =>
        Assert.Equal(Large, CompressedContent.Decompress(Convert.FromHexString("FED80E00008B6B070080AAAAAAEAFF74E7CB514E47B90AC8514000B693801C4F72390A1CC0C5AF149D620F07C0995006D2596E1A20B0FF61FB3E030003")));

    [Fact]
    public void Large_content_comes_back_and_takes_less_room()
    {
        var stored = CompressedContent.Compress(Large);
        Assert.True(stored.Length < Large.Length / 10, $"{Large.Length} bytes became {stored.Length}.");
        Assert.Equal(Large, CompressedContent.Decompress(stored));
    }

    /// <summary>The state of a run repeats a whole document, so that the copies are as far apart as the document is long.</summary>
    [Fact]
    public void A_document_that_stands_twice_in_the_content_is_stored_once()
    {
        var random = new byte[750_000];
        new Random(1).NextBytes(random);
        var document = Encoding.UTF8.GetBytes(Convert.ToBase64String(random));
        var stored = CompressedContent.Compress([.. document, .. document]);
        Assert.True(stored.Length < document.Length, $"Two copies of {document.Length} bytes became {stored.Length}.");
    }

    [Fact]
    public void Small_or_incompressible_content_is_stored_as_it_is()
    {
        var small = Large[..2_047];
        var random = new byte[10_000];
        new Random(1).NextBytes(random);
        // Text never starts with the byte that marks compressed content.
        random[0] = (byte)'a';
        Assert.Same(small, CompressedContent.Compress(small));
        Assert.Same(random, CompressedContent.Compress(random));
        Assert.Same(random, CompressedContent.Decompress(random));
        Assert.Null(CompressedContent.Decompress(CompressedContent.Compress(null)));
    }

    [Fact]
    public void Damaged_content_is_refused()
    {
        var stored = CompressedContent.Compress(Large);
        Assert.Throws<FormatException>(() => CompressedContent.Decompress(stored[..^1]));
        Assert.Throws<FormatException>(() => CompressedContent.Decompress(stored[..3]));
        // Any byte of the length, of which the last would have reserved 2 GiB.
        Assert.All(new[] { 1, 4 }, position =>
        {
            var damaged = stored.ToArray();
            damaged[position] = 0x7f;
            Assert.Throws<FormatException>(() => CompressedContent.Decompress(damaged));
        });
    }
}
