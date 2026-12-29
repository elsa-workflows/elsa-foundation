using Xunit;

namespace Elsa.Secrets.Tests.Support;

internal static class SecretResponseAssertions
{
    internal static async Task AssertDoesNotContainMarkersAsync(this HttpResponseMessage response, params string[] markers)
    {
        var body = await response.Content.ReadAsStringAsync();
        var headerValues = response.Headers.Concat(response.Content.Headers).SelectMany(header => header.Value).ToArray();
        foreach (var marker in markers)
        {
            Assert.DoesNotContain(marker, body, StringComparison.Ordinal);
            Assert.DoesNotContain(headerValues, value => value.Contains(marker, StringComparison.Ordinal));
        }
    }
}
