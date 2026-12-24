using System.Collections.Immutable;
using System.Text.Json;
using Elsa.Activities.Design.Core.Contracts;
using Elsa.Activities.Design.Core.Models;
using Elsa.Expressions.Core.Models;
using Elsa.Primitives.Models;
using Elsa.Workflows.Design.Core.Models;
using Elsa.Workflows.Design.Validations;
using Elsa.Workflows.Design.Validations.Core.Contracts;
using Elsa.Workflows.Design.Validations.Core.Models;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Elsa.Workflows.Design.Tests;

/// <summary>
/// Member reads of an activity result: refused while member reads are off; with them on, offered and admitted by the
/// same decision as the whole read of the same result, then typed by the producer's serialized shape.
/// </summary>
public sealed partial class ActivityDataSelectionAnalyzerTests
{
    [Fact]
    public async Task With_member_reads_off_a_result_member_read_is_refused_and_a_member_path_query_offers_nothing()
    {
        using var provider = Provider(services => { MemberReadsOff(services); services.AddSingleton<IActivitySerializedShapeSource>(new FixedShape(Known())); });

        var stored = await Analyzer(provider).AnalyzeAsync(Document(Sequence(Node("producer"), Node("consumer", Input(Member("producer"))))));
        var offered = await Analyzer(provider).AnalyzeAsync(Document(Sequence(Node("producer"), Node("consumer"))),
            new("consumer", "CustomerId"), new() { Source = ScopeFree("producer"), MemberPath = ["customerId"] });

        Assert.Equal("ActivityData/UnsupportedMemberBinding", Assert.Single(stored.Findings).Type);
        Assert.Empty(stored.MemberReads);
        Assert.Empty(offered.Sources);
        Assert.Equal("ActivityData/UnsupportedMemberBinding", Assert.Single(offered.Findings).Type);
    }

    [Fact]
    public async Task A_typed_member_read_is_admitted_with_the_selected_member_facts()
    {
        using var provider = MemberProvider(Known());

        var result = await Analyzer(provider).AnalyzeAsync(Document(Sequence(Node("producer"), Node("consumer", Input(Member("producer", ["address", "a.b", ""]))))));

        Assert.Empty(result.Findings);
        var facts = Assert.Single(result.MemberReads);
        Assert.Equal("consumer/inputs/CustomerId", facts.Path);
        Assert.Equal("producer", facts.ProducerNodeId);
        Assert.Equal("$result", facts.ProjectionKey);
        Assert.Equal(["address", "a.b", ""], facts.MemberPath.ToArray());
        Assert.True(facts.IsKnown);
        Assert.Equal("String", facts.SelectedType!.Alias);
        Assert.True(facts.MayBeAbsent);
        Assert.False(facts.MayBeNull);
        Assert.Equal(ValueRepresentation.TextValue, facts.Representation);
        Assert.Equal("profile", facts.ProfileRevision);
    }

    [Theory]
    [InlineData("activity.shape.dynamic-json")]
    [InlineData("activity.shape.converter-opaque")]
    [InlineData("activity.shape.metadata-unavailable")]
    public async Task A_member_read_whose_shape_is_uncertain_is_admitted_as_not_known(string reason)
    {
        using var provider = MemberProvider(new ActivitySerializedShape(ActivitySerializedShapeState.Unknown, ActivitySerializedValueKind.Unknown, null,
            "contract", "profile", "metadata") { ReasonCode = reason });

        var result = await Analyzer(provider).AnalyzeAsync(Document(Sequence(Node("producer"), Node("consumer", Input(Member("producer"))))));

        Assert.Empty(result.Findings);
        var facts = Assert.Single(result.MemberReads);
        Assert.False(facts.IsKnown);
        Assert.Null(facts.SelectedType);
    }

    [Fact]
    public async Task A_member_read_without_a_shape_owner_is_admitted_as_not_known()
    {
        using var provider = Provider(MemberReadsOn);

        var result = await Analyzer(provider).AnalyzeAsync(Document(Sequence(Node("producer"), Node("consumer", Input(Member("producer"))))));

        Assert.Empty(result.Findings);
        Assert.False(Assert.Single(result.MemberReads).IsKnown);
    }

    [Theory]
    [InlineData("activity.shape.member-not-declared", "ActivityData/UnknownMember")]
    [InlineData("activity.shape.member-parent-not-object", "ActivityData/MemberParentNotObject")]
    public async Task A_member_the_shape_proves_unreadable_is_refused_and_not_offered(string reason, string finding)
    {
        using var provider = MemberProvider(new ActivitySerializedShape(ActivitySerializedShapeState.Unknown, ActivitySerializedValueKind.Unknown, null,
            "contract", "profile", "metadata") { ReasonCode = reason });

        var stored = await Analyzer(provider).AnalyzeAsync(Document(Sequence(Node("producer"), Node("consumer", Input(Member("producer"))))));
        var offered = await Analyzer(provider).AnalyzeAsync(Document(Sequence(Node("producer"), Node("consumer"))),
            new("consumer", "CustomerId"), new() { Source = ScopeFree("producer"), MemberPath = ["customerId"] });

        Assert.Equal(("consumer/inputs/CustomerId", finding), (Assert.Single(stored.Findings).Path, stored.Findings[0].Type));
        Assert.Empty(stored.MemberReads);
        var source = Assert.Single(offered.Sources);
        Assert.Null(source.Binding);
        Assert.Equal(finding["ActivityData/".Length..], source.ReasonCode);
    }

    public static TheoryData<string, string> MalformedMemberReads => new()
    {
        { """{"producerNodeId":"producer","projectionKey":"$result","producerScopeId":"root","memberPath":["a"]}""", "ActivityData/InvalidSource" },
        { """{"producerNodeId":"producer","projectionKey":"$result","path":"a","memberPath":["a"]}""", "ActivityData/InvalidSource" },
        { """{"projectionKey":"$result","memberPath":["a"]}""", "ActivityData/InvalidSource" },
        { """{"producerNodeId":"producer","memberPath":["a"]}""", "ActivityData/InvalidSource" },
        { """{"producerNodeId":"producer","projectionKey":"$result"}""", "ActivityData/InvalidMemberPath" },
        { """{"producerNodeId":"producer","projectionKey":"$result","memberPath":[]}""", "ActivityData/InvalidMemberPath" },
        { """{"producerNodeId":"producer","projectionKey":"$result","memberPath":"a"}""", "ActivityData/InvalidMemberPath" },
        { """{"producerNodeId":"producer","projectionKey":"$result","memberPath":["a",null]}""", "ActivityData/InvalidMemberPath" },
        { """{"producerNodeId":"producer","projectionKey":"$result","memberPath":["a",1]}""", "ActivityData/InvalidMemberPath" }
    };

    [Theory]
    [MemberData(nameof(MalformedMemberReads))]
    public async Task A_malformed_member_read_is_a_finding_not_an_exception(string payload, string finding)
    {
        using var provider = MemberProvider(Known());

        var result = await Analyzer(provider).AnalyzeAsync(Document(Sequence(Node("producer"),
            Node("consumer", Input(new(JsonDocument.Parse(payload).RootElement.Clone(), "ActivityResultMember"))))));

        Assert.Equal(("consumer/inputs/CustomerId", finding), (Assert.Single(result.Findings).Path, result.Findings[0].Type));
    }

    [Theory]
    [InlineData(64, 1, true)]
    [InlineData(65, 1, false)]
    [InlineData(1, 4096, true)]
    [InlineData(2, 2049, false)]
    public async Task A_member_path_is_bounded_in_segments_and_length(int segments, int length, bool admitted)
    {
        using var provider = MemberProvider(Known());
        string[] path = [.. Enumerable.Repeat(new string('a', length), segments)];

        var result = await Analyzer(provider).AnalyzeAsync(Document(Sequence(Node("producer"), Node("consumer", Input(Member("producer", path))))));

        Assert.Equal(admitted, result.Findings.IsEmpty);
        if (!admitted)
            Assert.Equal("ActivityData/InvalidMemberPath", Assert.Single(result.Findings).Type);
    }

    /// <summary>
    /// What is offered is what is admitted: the member binding offered for a focused result and path is stored
    /// unchanged and admitted, with the exact segments echoed and no scope.
    /// </summary>
    [Fact]
    public async Task The_offered_member_read_is_the_admitted_one()
    {
        using var provider = MemberProvider(Known());
        var document = Document(Sequence(Node("producer"), Node("consumer")));

        var offered = await Analyzer(provider).AnalyzeAsync(document, new("consumer", "CustomerId"),
            new() { Source = ScopeFree("producer"), MemberPath = ["a.b", ""] });
        var binding = Assert.Single(offered.Sources).Binding!;
        var stored = await Analyzer(provider).AnalyzeAsync(Document(Sequence(Node("producer"), Node("consumer", Input(binding)))));

        Assert.Empty(offered.Findings);
        Assert.Equal("ActivityResultMember", binding.ExpressionType);
        var payload = Assert.IsType<JsonElement>(binding.Value);
        Assert.Equal(["a.b", ""], payload.GetProperty("memberPath").EnumerateArray().Select(segment => segment.GetString()));
        Assert.False(payload.TryGetProperty("producerScopeId", out _));
        Assert.Empty(stored.Findings);
        Assert.Single(stored.MemberReads);
    }

    /// <summary>A member read is refused exactly where, and with the same code as, the whole read of the same result.</summary>
    [Fact]
    public async Task A_member_read_is_refused_with_the_whole_reads_reason_where_the_whole_read_is()
    {
        using var provider = MemberProvider(Known());

        var whole = await Analyzer(provider).AnalyzeAsync(Document(Sequence(Node("consumer", Input(ScopeFree("producer"))), Node("producer"))));
        var member = await Analyzer(provider).AnalyzeAsync(Document(Sequence(Node("consumer", Input(Member("producer"))), Node("producer"))));

        Assert.NotEmpty(whole.Findings);
        Assert.Equal(whole.Findings.Select(finding => (finding.Path, finding.Type)), member.Findings.Select(finding => (finding.Path, finding.Type)));
        Assert.Empty(member.MemberReads);
    }

    [Fact]
    public async Task A_member_read_passes_an_owning_restriction_that_admits_the_whole_result_read()
    {
        using var provider = MemberProvider(Known(), services =>
            services.AddSingleton<IActivityInputSourceConstraintProvider>(new Constraint(["ActivityResult"])));

        var result = await Analyzer(provider).AnalyzeAsync(Document(Sequence(Node("producer"), Node("consumer", Input(Member("producer"))))));

        Assert.DoesNotContain(result.Findings, finding => finding.Type == "ActivityData/SourceRestricted");
    }

    /// <summary>
    /// A result member read the whole-read rules refuse is not typed as well, so a read that names an undeclared member
    /// of a producer that is not available reports the one refusal of the whole read, not two.
    /// </summary>
    [Fact]
    public async Task A_member_read_the_whole_read_refuses_reports_one_finding_even_for_an_unknown_member()
    {
        using var provider = MemberProvider(new ActivitySerializedShape(ActivitySerializedShapeState.Unknown, ActivitySerializedValueKind.Unknown, null,
            "contract", "profile", "metadata") { ReasonCode = "activity.shape.member-not-declared" });

        var result = await Analyzer(provider).AnalyzeAsync(Document(Sequence(Node("consumer", Input(Member("producer"))), Node("producer"))));

        var finding = Assert.Single(result.Findings);
        Assert.NotEqual("ActivityData/UnknownMember", finding.Type);
    }

    [Fact]
    public async Task With_member_reads_off_a_variable_member_read_is_refused()
    {
        using var provider = Provider(MemberReadsOff);

        var result = await Analyzer(provider).AnalyzeAsync(VariableDocument(Input(VariableMember("customer", "workflow"))));

        Assert.Equal("ActivityData/UnsupportedMemberBinding", Assert.Single(result.Findings).Type);
    }

    [Fact]
    public async Task A_variable_member_read_is_admitted_like_the_whole_read_and_never_typed()
    {
        using var provider = MemberProvider(Known());

        var result = await Analyzer(provider).AnalyzeAsync(VariableDocument(Input(VariableMember("customer", "workflow", ["address", "a.b", ""]))));

        Assert.Empty(result.Findings);
        Assert.Empty(result.MemberReads);
    }

    public static TheoryData<string, string> MalformedVariableMemberReads => new()
    {
        { """{"referenceKey":"customer","memberPath":["a"]}""", "ActivityData/InvalidSource" },
        { """{"referenceKey":"customer","declaringScopeId":"","memberPath":["a"]}""", "ActivityData/InvalidSource" },
        { """{"declaringScopeId":"workflow","memberPath":["a"]}""", "ActivityData/InvalidSource" },
        { """{"referenceKey":"customer","declaringScopeId":"workflow","path":"a","memberPath":["a"]}""", "ActivityData/InvalidSource" },
        { """{"referenceKey":"customer","declaringScopeId":"workflow"}""", "ActivityData/InvalidMemberPath" },
        { """{"referenceKey":"customer","declaringScopeId":"workflow","memberPath":[]}""", "ActivityData/InvalidMemberPath" },
        { """{"referenceKey":"customer","declaringScopeId":"workflow","memberPath":["a",1]}""", "ActivityData/InvalidMemberPath" }
    };

    [Theory]
    [MemberData(nameof(MalformedVariableMemberReads))]
    public async Task A_malformed_variable_member_read_is_a_finding(string payload, string finding)
    {
        using var provider = MemberProvider(Known());

        var result = await Analyzer(provider).AnalyzeAsync(VariableDocument(
            Input(new(JsonDocument.Parse(payload).RootElement.Clone(), "VariableMember"))));

        Assert.Equal(("consumer/inputs/CustomerId", finding), (Assert.Single(result.Findings).Path, result.Findings[0].Type));
    }

    [Fact]
    public async Task A_variable_member_read_of_an_unknown_variable_is_refused_with_the_whole_reads_code()
    {
        using var provider = MemberProvider(Known());

        var whole = await Analyzer(provider).AnalyzeAsync(VariableDocument(Input(Elsa.Expressions.Core.Models.ArgumentValue.FromClr(new VariableReference("missing", "workflow"), "Variable"))));
        var member = await Analyzer(provider).AnalyzeAsync(VariableDocument(Input(VariableMember("missing", "workflow"))));

        Assert.Equal("Variable/UnresolvableReference", Assert.Single(whole.Findings).Type);
        Assert.Equal(whole.Findings.Select(finding => (finding.Path, finding.Type)), member.Findings.Select(finding => (finding.Path, finding.Type)));
    }

    [Fact]
    public async Task The_offered_variable_member_read_is_the_admitted_one()
    {
        using var provider = MemberProvider(Known());

        var offered = await Analyzer(provider).AnalyzeAsync(VariableDocument(), new("consumer", "CustomerId"),
            new() { Source = Elsa.Expressions.Core.Models.ArgumentValue.FromClr(new VariableReference("customer", "workflow"), "Variable"), MemberPath = ["a.b", ""] });
        var binding = Assert.Single(offered.Sources).Binding!;
        var stored = await Analyzer(provider).AnalyzeAsync(VariableDocument(Input(binding)));

        Assert.Empty(offered.Findings);
        Assert.Equal("VariableMember", binding.ExpressionType);
        var payload = Assert.IsType<JsonElement>(binding.Value);
        Assert.Equal("workflow", payload.GetProperty("declaringScopeId").GetString());
        Assert.Equal(["a.b", ""], payload.GetProperty("memberPath").EnumerateArray().Select(segment => segment.GetString()));
        Assert.Empty(stored.Findings);
    }

    [Fact]
    public async Task A_variable_member_read_passes_an_owning_restriction_that_admits_the_whole_variable_read()
    {
        using var provider = MemberProvider(Known(), services =>
            services.AddSingleton<IActivityInputSourceConstraintProvider>(new Constraint(["Variable"])));

        var result = await Analyzer(provider).AnalyzeAsync(VariableDocument(Input(VariableMember("customer", "workflow"))));

        Assert.Empty(result.Findings);
    }

    [Fact]
    public async Task A_declared_variable_shape_produces_no_findings_and_stays_deferred()
    {
        using var provider = Provider(services =>
        {
            MemberReadsOn(services);
            services.AddSingleton<IActivitySerializedShapeSource>(new DeclaredVariableShape());
        });

        foreach (var path in new[] { "city", "cty" })
        {
            var stored = await Analyzer(provider).AnalyzeAsync(VariableDocument(Input(VariableMember("customer", "workflow", [path]))));
            var offered = await Analyzer(provider).AnalyzeAsync(VariableDocument(), new("consumer", "CustomerId"),
                new() { Source = ArgumentValue.FromClr(new VariableReference("customer", "workflow"), "Variable"), MemberPath = [path] });

            Assert.Empty(stored.Findings);
            Assert.Empty(stored.MemberReads);
            Assert.Empty(offered.Findings);
            Assert.NotNull(Assert.Single(offered.Sources).Binding);
        }
    }

    [Fact]
    public async Task A_declared_shape_larger_than_the_response_budget_stays_declared()
    {
        using var provider = Provider(services => services.AddSingleton<IActivitySerializedShapeSource>(new DeclaredVariableShape()));

        var result = await Analyzer(provider).AnalyzeAsync(VariableDocument(), new("consumer", "CustomerId"),
            new() { ShapeLimits = new(4, 1), IncludeDeclaredMembers = true });

        var source = Assert.Single(result.Sources, source => source.Id.EndsWith(":customer", StringComparison.Ordinal));
        Assert.Equal(ActivitySerializedShapeState.Declared, source.Shape.State);
        Assert.Single(source.Shape.Members);
    }

    [Fact]
    public async Task Opted_in_declared_members_never_crowd_out_a_proven_result_shape()
    {
        using var provider = Provider(services => services.AddSingleton<IActivitySerializedShapeSource>(new DeclaredVariableShape { ResultMembers = 2 }));

        var result = await Analyzer(provider).AnalyzeAsync(VariableDocument() with { RootActivity = Sequence(Node("producer"), Node("consumer")) },
            new("consumer", "CustomerId"), new() { ShapeLimits = new(4, 2), IncludeDeclaredMembers = true });

        var variable = Assert.Single(result.Sources, source => source.Id.EndsWith(":customer", StringComparison.Ordinal));
        Assert.Equal(ActivitySerializedShapeState.Declared, variable.Shape.State);
        Assert.Equal(2, variable.Shape.Members.Length);
        var produced = Assert.Single(result.Sources, source => source.Id == "activity:producer:$result");
        Assert.Equal(ActivitySerializedShapeState.Known, produced.Shape.State);
        Assert.Equal(2, produced.Shape.Members.Length);
    }

    [Fact]
    public async Task Without_the_opt_in_a_declared_shape_keeps_its_protection_flags()
    {
        using var provider = Provider(services => services.AddSingleton<IActivitySerializedShapeSource>(new DeclaredVariableShape { Protected = true }));

        var result = await Analyzer(provider).AnalyzeAsync(VariableDocument(), new("consumer", "CustomerId"), new());

        var source = Assert.Single(result.Sources, source => source.Id.EndsWith(":customer", StringComparison.Ordinal));
        Assert.Equal(ActivitySerializedShapeState.Unknown, source.Shape.State);
        Assert.True(source.Shape.IsSensitive);
        Assert.True(source.Shape.IsCredential);
    }

    [Fact]
    public async Task Without_the_opt_in_a_declared_shape_is_the_unbound_answer_and_spends_no_member_budget()
    {
        using var provider = Provider(services => services.AddSingleton<IActivitySerializedShapeSource>(new DeclaredVariableShape()));

        var whole = await Analyzer(provider).AnalyzeAsync(VariableDocument(), new("consumer", "CustomerId"), new() { ShapeLimits = new(4, 1) });

        var source = Assert.Single(whole.Sources, source => source.Id.EndsWith(":customer", StringComparison.Ordinal));
        Assert.Equal(ActivitySerializedShapeState.Unknown, source.Shape.State);
        Assert.Equal(ActivitySerializedValueKind.Unknown, source.Shape.Kind);
        Assert.Equal("activity.shape.serialization-profile-unbound", source.Shape.ReasonCode);
        Assert.Equal(new TypeReference("String"), source.Shape.Type);
        Assert.Empty(source.Shape.Members);
        Assert.Empty(source.Shape.ProfileRevision);
    }

    private static ActivityDataSelectionDocument VariableDocument(params ArgumentState[] inputs) =>
        Document(Sequence(Node("consumer", inputs))) with { Variables = [Variable("customer", "Customer")] };

    private static ArgumentValue VariableMember(string key, string scope, string[]? path = null) =>
        new(JsonSerializer.SerializeToElement(new { referenceKey = key, declaringScopeId = scope, memberPath = path ?? ["customerId"] }), "VariableMember");

    private static void MemberReadsOn(IServiceCollection services) =>
        services.Configure<WorkflowDesignValidatorOptions>(options => options.MemberReads = true);

    private static void MemberReadsOff(IServiceCollection services) =>
        services.Configure<WorkflowDesignValidatorOptions>(options => options.MemberReads = false);

    private static ServiceProvider MemberProvider(ActivitySerializedShape shape, Action<IServiceCollection>? configure = null) => Provider(services =>
    {
        MemberReadsOn(services);
        services.AddSingleton<IActivitySerializedShapeSource>(new FixedShape(shape));
        configure?.Invoke(services);
    });

    private static ActivitySerializedShape Known() => new(ActivitySerializedShapeState.Known, ActivitySerializedValueKind.Scalar, new("String"),
        "contract", "profile", "metadata")
    {
        IsNullable = false, Presence = ActivitySerializedPresence.Optional, Representation = ValueRepresentation.TextValue
    };

    private static ArgumentValue ScopeFree(string producer) =>
        new(JsonSerializer.SerializeToElement(new { producerNodeId = producer, projectionKey = "$result" }), "ActivityResult");

    private static ArgumentValue Member(string producer, string[]? path = null) =>
        new(JsonSerializer.SerializeToElement(new { producerNodeId = producer, projectionKey = "$result", memberPath = path ?? ["customerId"] }), "ActivityResultMember");

    // Describes every result the same way, so the classification of one selected shape can be pinned.
    private sealed class FixedShape(ActivitySerializedShape shape) : IActivitySerializedShapeSource
    {
        public ValueTask<ActivitySerializedShape?> DescribeResultAsync(IActivityDefinitionVersion admittedVersion, string projectionKey,
            ImmutableArray<string> memberPath, ActivitySerializedShapeLimits limits, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult<ActivitySerializedShape?>(memberPath.IsEmpty
                ? new(ActivitySerializedShapeState.Known, ActivitySerializedValueKind.Object, new("Object"), "contract", "profile", "metadata")
                : shape);

        public ValueTask<ActivitySerializedShape?> DescribeDeclaredTypeAsync(TypeReference declaredType, string ownerContractIdentity,
            ImmutableArray<string> memberPath, ActivitySerializedShapeLimits limits, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult<ActivitySerializedShape?>(null);
    }

    // Answers a variable's declared type the way the CLR source does: Declared members for the declared names only.
    private sealed class DeclaredVariableShape : IActivitySerializedShapeSource
    {
        /// <summary>When set, every result is a Known object with this many scalar members; otherwise results are not owned.</summary>
        public int? ResultMembers { get; init; }
        /// <summary>When true, every declared shape is marked sensitive and credential.</summary>
        public bool Protected { get; init; }

        public ValueTask<ActivitySerializedShape?> DescribeResultAsync(IActivityDefinitionVersion admittedVersion, string projectionKey,
            ImmutableArray<string> memberPath, ActivitySerializedShapeLimits limits, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult<ActivitySerializedShape?>(ResultMembers is not { } count ? null
                : new(ActivitySerializedShapeState.Known, ActivitySerializedValueKind.Object, new("Object"), "contract", "profile", "metadata")
                {
                    Members = [.. Enumerable.Range(0, count).Select(i => new ActivitySerializedMember($"m{i}", $"M{i}",
                        new(ActivitySerializedShapeState.Known, ActivitySerializedValueKind.Scalar, new("String"), "contract", "profile", "metadata")))]
                });

        public ValueTask<ActivitySerializedShape?> DescribeDeclaredTypeAsync(TypeReference declaredType, string ownerContractIdentity,
            ImmutableArray<string> memberPath, ActivitySerializedShapeLimits limits, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult<ActivitySerializedShape?>(memberPath switch
            {
                [] => Declared(ActivitySerializedValueKind.Object, declaredType, ownerContractIdentity) with
                {
                    Members = [new("city", "City", Declared(ActivitySerializedValueKind.Scalar, new("String"), ownerContractIdentity)),
                        new("zipCode", "Zip code", Declared(ActivitySerializedValueKind.Scalar, new("String"), ownerContractIdentity))]
                },
                ["city"] or ["zipCode"] => Declared(ActivitySerializedValueKind.Scalar, new("String"), ownerContractIdentity),
                _ => new(ActivitySerializedShapeState.Unknown, ActivitySerializedValueKind.Unknown, null, ownerContractIdentity, "", "")
                    { ReasonCode = "activity.shape.serialization-profile-unbound" }
            });

        private ActivitySerializedShape Declared(ActivitySerializedValueKind kind, TypeReference type, string owner) =>
            new(ActivitySerializedShapeState.Declared, kind, type, owner, "profile", "metadata")
            {
                ReasonCode = "activity.shape.declared-type",
                IsSensitive = Protected ? true : null,
                IsCredential = Protected ? true : null
            };
    }
}
