using System.Security.Claims;
using Elsa.AI.Api;
using Elsa.AI.Api.Authorization;
using Elsa.AI.Context;
using Elsa.AI.Core.Context;
using Elsa.AI.Core.Policy;
using Elsa.AI.Policy;

namespace Elsa.AI.Tests;

public sealed class AssistantPolicyTests
{
    [Fact]
    public void Default_policy_opens_on_auto_read_only_but_offers_autopilot_up_to_the_ceiling()
    {
        var policy = AssistantPolicy.Default;

        // A new session opens on the safe default, while the ceiling makes Autopilot (FullAuto) selectable.
        Assert.Equal(AssistantAutonomyMode.AutoReadOnly, policy.AutonomyMode);
        Assert.Equal(AssistantAutonomyMode.FullAuto, policy.MaxAutonomyMode);
        Assert.True(policy.RequiresApprovalForMutations);
        Assert.Equal([AssistantAutonomyMode.Manual, AssistantAutonomyMode.AutoReadOnly, AssistantAutonomyMode.FullAuto], policy.AllowedAutonomyModes);
    }

    [Fact]
    public void Full_auto_does_not_require_approval_for_mutations()
    {
        var policy = AssistantPolicy.Default with { AutonomyMode = AssistantAutonomyMode.FullAuto, MaxAutonomyMode = AssistantAutonomyMode.FullAuto };

        Assert.False(policy.RequiresApprovalForMutations);
        Assert.Equal([AssistantAutonomyMode.Manual, AssistantAutonomyMode.AutoReadOnly, AssistantAutonomyMode.FullAuto], policy.AllowedAutonomyModes);
    }

    [Theory]
    [InlineData(AssistantAutonomyMode.FullAuto, AssistantAutonomyMode.AutoReadOnly, AssistantAutonomyMode.AutoReadOnly)] // request above ceiling is clamped down
    [InlineData(AssistantAutonomyMode.Manual, AssistantAutonomyMode.AutoReadOnly, AssistantAutonomyMode.Manual)] // request below ceiling is honored
    [InlineData(AssistantAutonomyMode.FullAuto, AssistantAutonomyMode.FullAuto, AssistantAutonomyMode.FullAuto)] // request at ceiling is honored
    public void Clamp_caps_requested_mode_at_the_ceiling(AssistantAutonomyMode requested, AssistantAutonomyMode ceiling, AssistantAutonomyMode expected)
    {
        var policy = AssistantPolicy.Default with { MaxAutonomyMode = ceiling };

        Assert.Equal(expected, policy.Clamp(requested));
    }

    [Theory]
    [InlineData("manual", AssistantAutonomyMode.Manual)]
    [InlineData("auto-read-only", AssistantAutonomyMode.AutoReadOnly)]
    [InlineData("full-auto", AssistantAutonomyMode.FullAuto)]
    [InlineData("FULL-AUTO", AssistantAutonomyMode.FullAuto)]
    public void Autonomy_mode_round_trips_through_the_wire_contract(string wire, AssistantAutonomyMode mode)
    {
        Assert.Equal(mode, AssistantApiMapping.ParseAutonomyMode(wire));
        Assert.Equal(wire.ToLowerInvariant(), mode.ToContractString());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("nonsense")]
    public void Unrecognized_autonomy_mode_parses_to_null(string? wire)
        => Assert.Null(AssistantApiMapping.ParseAutonomyMode(wire));

    [Fact]
    public async Task Policy_denies_requests_when_assistant_is_disabled()
    {
        var evaluator = new DefaultAssistantPolicyEvaluator();
        var decision = await evaluator.EvaluateAvailabilityAsync(AssistantPolicy.Default with { Enabled = false });

        Assert.False(decision.Allowed);
        Assert.Contains(decision.Violations, x => x.Code == "assistant.disabled");
    }

    [Fact]
    public async Task Policy_denies_context_that_exceeds_allowed_sensitivity()
    {
        var evaluator = new DefaultAssistantPolicyEvaluator();
        var policy = AssistantPolicy.Default with
        {
            MaxContextSensitivity = AssistantContextSensitivity.Internal,
            AllowedContextKinds = ["workflow.definition"]
        };

        var decision = await evaluator.EvaluateContextAsync(policy,
        [
            CreateAttachment("workflow", "workflow-definition", AssistantContextSensitivity.Secret)
        ]);

        Assert.False(decision.Allowed);
        Assert.Contains(decision.Violations, x => x.Code == "assistant.context.sensitivity_denied");
    }

    [Fact]
    public async Task Policy_denies_context_kind_that_is_not_allowlisted()
    {
        var evaluator = new DefaultAssistantPolicyEvaluator();
        var policy = AssistantPolicy.Default with { AllowedContextKinds = ["workflow.definition"] };

        var decision = await evaluator.EvaluateContextAsync(policy,
        [
            CreateAttachment("settings", "configuration-secret", AssistantContextSensitivity.Internal)
        ]);

        Assert.False(decision.Allowed);
        Assert.Contains(decision.Violations, x => x.Code == "assistant.context.kind_denied");
    }

    [Fact]
    public async Task Sanitizer_redacts_secret_context_before_policy_evaluation()
    {
        var sanitizer = new DefaultAssistantContextSanitizer();

        var attachments = await sanitizer.SanitizeAsync(
        [
            CreateAttachment("workflow", "workflow-definition", AssistantContextSensitivity.Secret, content: new { token = "secret" })
        ]);

        var attachment = Assert.Single(attachments);
        Assert.Equal(AssistantContextSensitivity.SecretRedacted, attachment.Sensitivity);
        Assert.Null(attachment.Content);
        Assert.All(attachment.References.Values, value => Assert.Equal("[redacted]", value));
    }

    [Fact]
    public void Assistant_endpoint_actor_resolves_claim_owned_actor_and_tenant()
    {
        var principal = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim(ClaimTypes.NameIdentifier, "user-1"),
            new Claim("elsa.identity.tenant_id", "tenant-1")
        ], "test"));

        Assert.Equal("user-1", AssistantEndpointActor.Resolve(principal));
        Assert.Equal("tenant-1", AssistantEndpointActor.ResolveTenant(principal));
        Assert.True(AssistantEndpointActor.CanAccess("user-1", "tenant-1", principal));
        Assert.False(AssistantEndpointActor.CanAccess("user-2", "tenant-1", principal));
        Assert.False(AssistantEndpointActor.CanAccess("user-1", "tenant-2", principal));
    }

    [Fact]
    public void Assistant_endpoint_actor_fails_closed_for_claimless_principals()
    {
        // Issue #374: two distinct principals that both lack the identity/tenant claims must not
        // collide into a shared "anonymous"/"default" identity that grants cross-actor access.
        var claimlessA = new ClaimsPrincipal(new ClaimsIdentity([new Claim("scope", "a")], "test"));
        var claimlessB = new ClaimsPrincipal(new ClaimsIdentity([new Claim("scope", "b")], "test"));

        Assert.Null(AssistantEndpointActor.Resolve(claimlessA));
        Assert.Null(AssistantEndpointActor.ResolveTenant(claimlessA));

        // A session created by one claim-less principal is not accessible to another (nor to itself).
        Assert.False(AssistantEndpointActor.CanAccess("anonymous", "default", claimlessA));
        Assert.False(AssistantEndpointActor.CanAccess("anonymous", "default", claimlessB));

        // A principal with an actor but no tenant claim still fails closed.
        var actorOnly = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "user-1")], "test"));
        Assert.Null(AssistantEndpointActor.ResolveTenant(actorOnly));
        Assert.False(AssistantEndpointActor.CanAccess("user-1", "tenant-1", actorOnly));
    }

    private static AssistantContextAttachment CreateAttachment(string source, string contentType, AssistantContextSensitivity sensitivity, object? content = null)
        => new(
            "ctx-1",
            source,
            "source-1",
            "Context",
            contentType,
            sensitivity,
            "selection",
            "Context summary.",
            AssistantJsonData.From(content),
            new Dictionary<string, string> { ["ref"] = "value" });
}
