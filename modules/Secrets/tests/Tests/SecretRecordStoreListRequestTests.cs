using Elsa.Secrets.Core.Management;
using Elsa.Secrets.Core.Persistence;
using Elsa.Secrets.Core.Types;
using Xunit;

namespace Elsa.Secrets.Tests;

public sealed class SecretRecordStoreListRequestTests
{
    [Fact]
    public void Name_filters_reject_invalid_names_and_oversized_selections()
    {
        Assert.Throws<InvalidSecretException>(() => SecretNameFilter.Except(["not valid"]));
        var oversized = Enumerable.Range(0, SecretNameFilter.MaximumNames + 1).Select(index => $"secret.{index}").ToArray();
        Assert.Throws<ArgumentOutOfRangeException>(() => SecretNameFilter.Only(oversized));
        Assert.Throws<ArgumentOutOfRangeException>(() => SecretNameFilter.Except(oversized));
    }

    [Fact]
    public void RejectsUnboundedOrNondeterministicInputsAndDefensivelyCopiesFacets()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new SecretRecordStoreListRequest(skip: -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new SecretRecordStoreListRequest(take: 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new SecretRecordStoreListRequest(take: SecretRecordStoreListRequest.MaximumTake + 1));
        Assert.Throws<InvalidSecretException>(() => new SecretRecordStoreListRequest(typeNames: [""]));
        Assert.Throws<InvalidSecretException>(() => new SecretRecordStoreListRequest(
            typeNames: Enumerable.Range(0, SecretRecordStoreListRequest.MaximumFacetValues + 1).Select(index => index.ToString()).ToArray()));
        Assert.Throws<ArgumentException>(() => new SecretRecordStoreListRequest(activeOnly: true));
        Assert.Throws<InvalidSecretException>(() => new SecretRecordStoreListRequest(
            search: new string('x', SecretRecordStoreListRequest.MaximumSearchLength + 1)));

        var mutable = new List<string> { SecretTypeNames.Text, SecretTypeNames.Text.ToUpperInvariant() };
        var request = new SecretRecordStoreListRequest(typeNames: mutable);
        mutable.Clear();

        Assert.Equal([SecretTypeNames.Text], request.TypeNames, StringComparer.OrdinalIgnoreCase);
    }
}
