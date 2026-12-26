using Elsa.Secrets.Core.Management;
using Elsa.Secrets.Core.Persistence;
using Elsa.Secrets.Core.Types;
using Xunit;

namespace Elsa.Secrets.Tests;

public sealed class SecretRepositoryListRequestTests
{
    [Fact]
    public void RejectsUnboundedOrNondeterministicInputsAndDefensivelyCopiesFacets()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new SecretRepositoryListRequest(skip: -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new SecretRepositoryListRequest(take: 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new SecretRepositoryListRequest(take: SecretRepositoryListRequest.MaximumTake + 1));
        Assert.Throws<InvalidSecretException>(() => new SecretRepositoryListRequest(typeNames: [""]));
        Assert.Throws<InvalidSecretException>(() => new SecretRepositoryListRequest(
            typeNames: Enumerable.Range(0, SecretRepositoryListRequest.MaximumFacetValues + 1).Select(index => index.ToString()).ToArray()));
        Assert.Throws<ArgumentException>(() => new SecretRepositoryListRequest(activeOnly: true));
        Assert.Throws<InvalidSecretException>(() => new SecretRepositoryListRequest(
            search: new string('x', SecretRepositoryListRequest.MaximumSearchLength + 1)));

        var mutable = new List<string> { SecretTypeNames.Text, SecretTypeNames.Text.ToUpperInvariant() };
        var request = new SecretRepositoryListRequest(typeNames: mutable);
        mutable.Clear();

        Assert.Equal([SecretTypeNames.Text], request.TypeNames, StringComparer.OrdinalIgnoreCase);
    }
}
