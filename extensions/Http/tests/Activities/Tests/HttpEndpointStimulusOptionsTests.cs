using Elsa.Activities.Http.Receiving;
using Elsa.Http.Core.Routing;
using Xunit;

namespace Elsa.Activities.Http.Tests;

/// <summary>
/// Unit coverage for <see cref="HttpEndpointStimulusOptions"/> as the single owner of the endpoint-options wire
/// format (#592 item 14): <see cref="HttpEndpointStimulusOptions.ToMetadata"/> (write) and
/// <see cref="HttpEndpointStimulusOptions.FromMetadata"/> (read) must round-trip, and defaults must contribute no
/// metadata so bindings stay lean.
/// </summary>
public sealed class HttpEndpointStimulusOptionsTests
{
    public static TheoryData<HttpEndpointStimulusOptions> RoundTripCases() => new()
    {
        HttpEndpointStimulusOptions.None,
        new HttpEndpointStimulusOptions(Authorize: true),
        new HttpEndpointStimulusOptions(Authorize: true, Policy: "admins"),
        new HttpEndpointStimulusOptions(RequestTimeout: TimeSpan.FromSeconds(30)),
        new HttpEndpointStimulusOptions(RequestSizeLimit: 1048576),
        new HttpEndpointStimulusOptions(ResponseMode: ResponseMode.Sync),
        new HttpEndpointStimulusOptions(
            Authorize: true,
            Policy: "admins",
            RequestTimeout: TimeSpan.FromMinutes(2) + TimeSpan.FromMilliseconds(500),
            RequestSizeLimit: 4096,
            ResponseMode: ResponseMode.Sync)
    };

    [Theory]
    [MemberData(nameof(RoundTripCases))]
    public void FromMetadata_InvertsToMetadata(HttpEndpointStimulusOptions original)
    {
        var roundTripped = HttpEndpointStimulusOptions.FromMetadata(original.ToMetadata());

        Assert.Equal(original, roundTripped);
    }

    [Fact]
    public void Defaults_StampResponseModeOnly()
    {
        var metadata = HttpEndpointStimulusOptions.None.ToMetadata();

        Assert.Equal(new Dictionary<string, string>
        {
            [HttpEndpointRouting.ResponseModeMetadataKey] = "Async"
        }, metadata);
    }

    [Fact]
    public void FromMetadata_Null_YieldsDefaults()
    {
        Assert.Equal(HttpEndpointStimulusOptions.None, HttpEndpointStimulusOptions.FromMetadata(null));
    }

    [Fact]
    public void FromMetadata_EmptyDictionary_YieldsDefaults()
    {
        Assert.Equal(
            HttpEndpointStimulusOptions.None,
            HttpEndpointStimulusOptions.FromMetadata(new Dictionary<string, string>()));
    }

    [Fact]
    public void FromMetadata_MalformedTimeoutAndSize_FallBackToNull()
    {
        var metadata = new Dictionary<string, string>
        {
            [HttpEndpointRouting.RequestTimeoutMetadataKey] = "not-a-timespan",
            [HttpEndpointRouting.RequestSizeLimitMetadataKey] = "-5"
        };

        var options = HttpEndpointStimulusOptions.FromMetadata(metadata);

        Assert.Null(options.RequestTimeout);
        Assert.Null(options.RequestSizeLimit);
    }

    [Fact]
    public void OnlyNonDefaultValuesEmitKeys()
    {
        var metadata = new HttpEndpointStimulusOptions(Authorize: true).ToMetadata();

        Assert.True(metadata.ContainsKey(HttpEndpointRouting.AuthorizeMetadataKey));
        Assert.False(metadata.ContainsKey(HttpEndpointRouting.PolicyMetadataKey));
        Assert.False(metadata.ContainsKey(HttpEndpointRouting.RequestTimeoutMetadataKey));
        Assert.False(metadata.ContainsKey(HttpEndpointRouting.RequestSizeLimitMetadataKey));
        Assert.Equal("Async", metadata[HttpEndpointRouting.ResponseModeMetadataKey]);
    }

    // ---- Response-mode round-trip ----

    [Fact]
    public void ResponseModeAsync_EmitsKey_AsEnumName()
    {
        var metadata = new HttpEndpointStimulusOptions(ResponseMode: ResponseMode.Async).ToMetadata();

        Assert.Equal("Async", metadata[HttpEndpointRouting.ResponseModeMetadataKey]);
    }

    [Fact]
    public void ResponseModeSync_EmitsKey_AsEnumName()
    {
        var metadata = new HttpEndpointStimulusOptions(ResponseMode: ResponseMode.Sync).ToMetadata();

        Assert.Equal("Sync", metadata[HttpEndpointRouting.ResponseModeMetadataKey]);
    }

    [Theory]
    [InlineData("not-a-mode")]
    [InlineData("sync")] // wrong case: parse is case-sensitive, unparseable ⇒ Async
    [InlineData("99")]
    public void FromMetadata_InvalidResponseMode_FallsBackToAsync(string raw)
    {
        var metadata = new Dictionary<string, string>
        {
            [HttpEndpointRouting.ResponseModeMetadataKey] = raw
        };

        Assert.Equal(ResponseMode.Async, HttpEndpointStimulusOptions.FromMetadata(metadata).ResponseMode);
    }

    [Fact]
    public void FromMetadata_AbsentResponseMode_IsAsync()
    {
        Assert.Equal(ResponseMode.Async, HttpEndpointStimulusOptions.FromMetadata(new Dictionary<string, string>()).ResponseMode);
    }
}
