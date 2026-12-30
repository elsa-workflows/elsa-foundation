using Elsa.Cluster.Core.Contracts;
using Elsa.Cluster.Core.Exceptions;
using Elsa.Cluster.Core.Models;
using Elsa.Cluster.Testing;

namespace Elsa.Cluster.Tests.Core;

public sealed class MemberReportTests
{
    private static readonly ReadabilityEntry Orders = new("orders", "OrdersModule", ["1", "2"], "db-a");

    [Fact]
    public void Reports_with_the_same_content_are_equal()
    {
        var copy = new ReadabilityEntry("orders", "OrdersModule", ["1", "2"], "db-a");

        Assert.Equal(Report(Orders), Report(copy));
        Assert.Equal(Report(Orders).GetHashCode(), Report(copy).GetHashCode());
    }

    [Theory]
    [InlineData("customers", "OrdersModule", "db-a")]
    [InlineData("orders", "SalesModule", "db-a")]
    [InlineData("orders", null, "db-a")]
    [InlineData("orders", "OrdersModule", "db-b")]
    [InlineData("orders", "OrdersModule", null)]
    [InlineData("orders", "OrdersModule", "db-a", "1")]
    [InlineData("orders", "OrdersModule", "db-a", null, false)]
    public void Any_difference_in_an_entry_makes_a_different_report(
        string family, string? efModule, string? databaseIdentity, string? observedFinalizedVersion = null, bool moduleActive = true)
    {
        var different = new ReadabilityEntry(family, efModule, Orders.ReadableVersions, databaseIdentity, observedFinalizedVersion, moduleActive);
        Assert.NotEqual(Report(Orders), Report(different));
    }

    [Fact]
    public void Reordering_readable_versions_changes_the_report() =>
        Assert.NotEqual(Report(Orders), ReportWithVersions("2", "1"));

    [Fact]
    public void Removing_a_readable_version_changes_the_report() =>
        Assert.NotEqual(Report(Orders), ReportWithVersions("1"));

    [Fact]
    public void An_unknown_report_differs_from_every_known_one()
    {
        Assert.True(MemberReport.Unknown.IsUnknown);
        Assert.NotEqual(MemberReport.Empty, MemberReport.Unknown);
        Assert.Null(MemberReport.Unknown.Readability);
    }

    [Fact]
    public void An_entry_needs_a_family_and_non_blank_version_labels_but_its_module_may_be_blank_only_by_being_null()
    {
        Assert.ThrowsAny<ArgumentException>(() => new ReadabilityEntry(" ", "OrdersModule", ["1"]));
        Assert.ThrowsAny<ArgumentException>(() => new ReadabilityEntry("orders", "", ["1"]));
        Assert.ThrowsAny<ArgumentException>(() => new ReadabilityEntry("orders", " ", ["1"]));
        Assert.ThrowsAny<ArgumentException>(() => new ReadabilityEntry("orders", "OrdersModule", ["1", " "]));
        Assert.ThrowsAny<ArgumentException>(() => new ReadabilityEntry("orders", "OrdersModule", ["1"], " "));
        Assert.ThrowsAny<ArgumentException>(() => new ReadabilityEntry("orders", "OrdersModule", ["1"], observedFinalizedVersion: " "));
    }

    /// <summary>A family shared by no single EF module reports <see langword="null"/> rather than
    /// throwing: the null-module invariant is "blank is refused", not "absent is refused".</summary>
    [Fact]
    public void An_entry_may_name_no_module_for_a_family_shared_by_none()
    {
        var shared = new ReadabilityEntry("finalization", null, ["1"]);

        Assert.Null(shared.EfModule);
        Assert.Equal(new ReadabilityEntry("finalization", null, ["1"]), shared);
        Assert.Equal(new ReadabilityEntry("finalization", null, ["1"]).GetHashCode(), shared.GetHashCode());
        Assert.NotEqual(Orders, shared);
    }

    [Fact]
    public async Task A_report_holds_what_its_source_reports_at_that_moment()
    {
        var source = new ConformanceReadabilitySource([Orders]);

        Assert.Equal(Report(Orders), await MemberReportComposition.ComposeAsync(source));
        Assert.Equal(new MemberReport(), await MemberReportComposition.ComposeAsync(readability: null));
    }

    [Fact]
    public void A_section_has_at_most_one_source()
    {
        Assert.Null(MemberReportComposition.SingleSource(Array.Empty<IMemberReportSource<ReadabilitySection>>()));
        var only = new ConformanceReadabilitySource([]);
        Assert.Same(only, MemberReportComposition.SingleSource([only]));

        var refusal = Assert.Throws<ClusterMembershipConfigurationException>(() =>
            MemberReportComposition.SingleSource<ReadabilitySection>([only, new SecondSource()]));
        Assert.Contains(typeof(ConformanceReadabilitySource).FullName!, refusal.Message, StringComparison.Ordinal);
        Assert.Contains(typeof(SecondSource).FullName!, refusal.Message, StringComparison.Ordinal);
    }

    private static MemberReport ReportWithVersions(params string[] versions) =>
        Report(new ReadabilityEntry(Orders.Family, Orders.EfModule, versions, Orders.DatabaseIdentity));

    private static MemberReport Report(ReadabilityEntry entry) => new(new ReadabilitySection([entry]));

    private sealed class SecondSource : IMemberReportSource<ReadabilitySection>
    {
        public ValueTask<ReadabilitySection> ReadAsync(CancellationToken cancellationToken = default) => ValueTask.FromResult(new ReadabilitySection([]));
    }
}
