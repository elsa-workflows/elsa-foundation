using System.Text.Json;
using Elsa.Workflows.Publishing.Releases.Core;
using Elsa.Workflows.Publishing.Releases.Runtime.Core;
using Elsa.Workflows.Runtime.Core.Constants;
using Elsa.Workflows.Runtime.Core.Models;
using Xunit;

namespace Elsa.Workflows.Publishing.Releases.Runtime.Tests.Verification;

public sealed class RuntimeIntrinsicReleaseTests
{
    [Theory]
    [InlineData("workflow-execution-vertical-slice", false, ReleaseSemanticStatus.Verified)]
    [InlineData("future-slice", false, ReleaseSemanticStatus.Unsupported)]
    [InlineData("workflow-execution-vertical-slice", true, ReleaseSemanticStatus.Unsupported)]
    public async Task Published_compatibility_slice_is_owned_explicitly_and_unknown_metadata_stays_unsupported(string value, bool extra, ReleaseSemanticStatus expected)
    {
        var fixture = new RuntimeReleaseFixture(); var original = RuntimeReleaseFixture.Workflow();
        var compatibility = new Dictionary<string, string> { ["slice"] = value };
        if (extra) compatibility.Add("unknown", "opaque");
        var workflow = new WorkflowExecutable(original.Identity, original.RootActivity, original.ResumeTargets, original.CreatedAt,
            compatibility, original.InputContract, original.Dependencies, original.RuntimeRequirements, original.StorageDriverRequirements, original.IncidentStrategy);
        var member = fixture.Add(fixture.Codec.EncodeWorkflow(new(RuntimeReleaseFixture.Scope, workflow)));
        var facts = await fixture.Verify(member); var site = Assert.Single(facts.Sites);
        var result = await new RuntimeIntrinsicReleaseInspector(new ReleaseRuntimeSiteReader(fixture.Cache)).InspectAsync(site, fixture);
        Assert.Equal(expected, result.Status);
    }
}
