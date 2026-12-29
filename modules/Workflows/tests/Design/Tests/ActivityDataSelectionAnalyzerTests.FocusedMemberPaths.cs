using System.Collections.Immutable;
using Elsa.Activities.Design.Core.Contracts;
using Elsa.Activities.Design.Core.Models;
using Elsa.Expressions.Core.Models;
using Elsa.Primitives.Models;
using Elsa.Workflows.Design.Core.Models;
using Elsa.Workflows.Design.Validations.Core.Contracts;
using Elsa.Workflows.Design.Validations.Core.Models;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Elsa.Workflows.Design.Tests;

/// <summary>
/// A focused query with a member path asks for a member read and is never answered with the whole read: with member
/// reads off it is refused as a stored member read is, and a source that has no member read is invalid. Every answer
/// says whether member reads are on.
/// </summary>
public sealed partial class ActivityDataSelectionAnalyzerTests
{
    public static TheoryData<string, string> FocusedMemberSources => new()
    {
        // focused source, the member read it offers with member reads on
        { "result", "ActivityResultMember" },
        { "variable", "VariableMember" },
        { "request", "WorkflowRequestMember" },
        { "workflow-input", "WorkflowRequestMember" },
        { "body-input", "InputMember" }
    };

    [Theory]
    [MemberData(nameof(FocusedMemberSources))]
    public async Task With_member_reads_off_a_member_path_query_is_refused_and_offers_no_source(string source, string _)
    {
        using var provider = Provider(services => { MemberReadsOff(services); services.AddSingleton<IActivitySerializedShapeSource>(new FixedShape(Known())); });
        var (document, focused) = Focused(source);

        var result = await Analyzer(provider).AnalyzeAsync(document, new("consumer", "CustomerId"),
            new() { Source = focused, MemberPath = ["customerId"] });

        Assert.Empty(result.Sources);
        Assert.Equal(("consumer/inputs/CustomerId", "ActivityData/UnsupportedMemberBinding"),
            (Assert.Single(result.Findings).Path, result.Findings[0].Type));
        Assert.False(result.MemberReadsEnabled);
    }

    [Theory]
    [MemberData(nameof(FocusedMemberSources))]
    public async Task With_member_reads_on_a_member_path_query_offers_the_member_read(string source, string offeredRole)
    {
        using var provider = MemberProvider(Known());
        var (document, focused) = Focused(source);

        var result = await Analyzer(provider).AnalyzeAsync(document, new("consumer", "CustomerId"),
            new() { Source = focused, MemberPath = ["customerId"] });

        Assert.Empty(result.Findings);
        Assert.Equal(offeredRole, Assert.Single(result.Sources).Binding!.ExpressionType);
        Assert.True(result.MemberReadsEnabled);
    }

    public static TheoryData<string, int, bool> ProtectedMembers => new()
    {
        // focused source, how many segments of the path lead to the protected value, credential rather than sensitive
        { "result", 0, false }, { "result", 1, false }, { "result", 2, false }, { "result", 2, true },
        { "variable", 2, false }, { "request", 2, false }, { "workflow-input", 2, false }, { "body-input", 2, false }
    };

    [Theory]
    [MemberData(nameof(ProtectedMembers))]
    public async Task A_member_read_of_a_protected_member_is_refused_stored_and_focused(string source, int protectedDepth, bool credential)
    {
        // The input accepts every one of these sources, so the member's protection is the only reason to refuse.
        using var provider = ProtectedProvider(protectedDepth, credential, services =>
            services.AddSingleton<IActivityInputSourceConstraintProvider>(new Constraint(["ActivityResult", "Variable", "WorkflowRequest", "Input"])));
        var (document, focused) = Focused(source);
        // Without the shape's mark the same query gives the binding to store.
        using var unprotected = MemberProvider(Known());
        var query = new ActivityDataSelectionQuery { Source = focused, MemberPath = ["account", "password"] };
        var binding = Assert.Single((await Analyzer(unprotected).AnalyzeAsync(document, new("consumer", "CustomerId"), query)).Sources).Binding!;

        var offered = await Analyzer(provider).AnalyzeAsync(document, new("consumer", "CustomerId"), query);
        var stored = await Analyzer(provider).AnalyzeAsync(document with { RootActivity = Sequence(Node("producer"), Node("consumer",
            Input(binding) with { Conversion = new(AuthoredValueConversionMode.None) })) });

        Assert.Equal("ActivityData/ProtectedSource", Assert.Single(offered.Findings).Type);
        var refused = Assert.Single(offered.Sources);
        Assert.Null(refused.Binding);
        Assert.Equal("ProtectedSource", refused.ReasonCode);
        Assert.Equal(("consumer/inputs/CustomerId", "ActivityData/ProtectedSource"), (Assert.Single(stored.Findings).Path, stored.Findings[0].Type));
        Assert.Empty(stored.MemberReads);
    }

    [Fact]
    public async Task A_member_beside_a_protected_one_is_read_as_before()
    {
        using var provider = ProtectedProvider(2);

        var result = await Analyzer(provider).AnalyzeAsync(Document(Sequence(Node("producer"), Node("consumer", Input(Member("producer", ["account", "name"]))))));

        Assert.Empty(result.Findings);
        Assert.True(Assert.Single(result.MemberReads).IsKnown);
    }

    [Fact]
    public async Task A_whole_read_of_a_protected_result_is_admitted_as_before()
    {
        using var provider = ProtectedProvider(0);

        var result = await Analyzer(provider).AnalyzeAsync(Document(Sequence(Node("producer"), Node("consumer", Input(ScopeFree("producer"))))));

        Assert.Empty(result.Findings);
    }

    [Fact]
    public async Task A_protected_member_of_a_producer_that_cannot_be_read_reports_only_the_producer()
    {
        using var provider = ProtectedProvider(2);

        var result = await Analyzer(provider).AnalyzeAsync(Document(Sequence(Node("consumer", Input(Member("producer", ["account", "password"]))), Node("producer"))));

        Assert.Equal("ValueFlow/UnavailableProducer", Assert.Single(result.Findings).Type);
    }

    [Fact]
    public async Task A_member_of_an_output_or_input_marked_sensitive_as_a_whole_is_read_as_before()
    {
        using var provider = MemberProvider(Known());
        var producer = Node("producer") with { Outputs = [ArgumentState.Null("sum") with { IsSensitive = true }] };
        var request = RequestDocument();
        request = request with { Inputs = [.. request.Inputs.Select(input => input with { IsSensitive = true, IsCredential = true })] };

        var output = await Analyzer(provider).AnalyzeAsync(Document(Sequence(producer, Node("consumer", Input(Member("producer"))))));
        var input = await Analyzer(provider).AnalyzeAsync(request, new("consumer", "CustomerId"),
            new() { Source = Json("WorkflowRequest", """{"memberKey":"customer"}"""), MemberPath = ["customerId"] });

        Assert.Empty(output.Findings);
        Assert.Empty(input.Findings);
        Assert.NotNull(Assert.Single(input.Sources).Binding);
    }

    public static TheoryData<string, bool> SourcesWithoutMemberRead => new()
    {
        { """{"producerNodeId":"producer","projectionKey":"$result","producerScopeId":"main"}""", false },
        { """{"producerNodeId":"producer","projectionKey":"$result","producerScopeId":"main"}""", true },
        { """{"memberKey":"customer","path":"a"}""", false },
        { """{"memberKey":"customer","path":"a"}""", true }
    };

    /// <summary>A scoped result read and a legacy dotted request read have no member read, so a member path on them is
    /// invalid rather than answered with the whole read's binding and the member's shape.</summary>
    [Theory]
    [MemberData(nameof(SourcesWithoutMemberRead))]
    public async Task A_member_path_on_a_source_without_a_member_read_is_invalid(string payload, bool memberReads)
    {
        using var provider = memberReads
            ? MemberProvider(Known())
            : Provider(services => { MemberReadsOff(services); services.AddSingleton<IActivitySerializedShapeSource>(new FixedShape(Known())); });
        var role = payload.Contains("memberKey", StringComparison.Ordinal) ? "WorkflowRequest" : "ActivityResult";
        var document = RequestDocument() with { RootActivity = Sequence(Node("producer"), Node("consumer")) };

        var result = await Analyzer(provider).AnalyzeAsync(document, new("consumer", "CustomerId"),
            new() { Source = Json(role, payload), MemberPath = ["customerId"] });

        Assert.Empty(result.Sources);
        Assert.Contains(result.Findings, finding => finding.Type == "ActivityData/InvalidSource");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Every_answer_says_whether_member_reads_are_on(bool memberReads)
    {
        using var provider = memberReads ? MemberProvider(Known()) : Provider(MemberReadsOff);
        var document = Document(Sequence(Node("producer"), Node("consumer", Input(ScopeFree("producer")))));

        var discovery = await Analyzer(provider).AnalyzeAsync(document, new("consumer", "CustomerId"));
        var whole = await Analyzer(provider).AnalyzeAsync(document);

        Assert.Equal(memberReads, discovery.MemberReadsEnabled);
        Assert.Equal(memberReads, whole.MemberReadsEnabled);
    }

    private static (ActivityDataSelectionDocument Document, ArgumentValue Source) Focused(string source) => source switch
    {
        "result" => (Document(Sequence(Node("producer"), Node("consumer"))), ScopeFree("producer")),
        "variable" => (VariableDocument(), ArgumentValue.FromClr(new VariableReference("customer", "workflow"), "Variable")),
        "request" => (RequestDocument(), Json("WorkflowRequest", """{"memberKey":"customer"}""")),
        "workflow-input" => (RequestDocument(), Json("Input", """{"referenceKey":"customer-ref"}""")),
        "body-input" => (RequestDocument() with { ResourceKind = "ActivityDefinition" }, Json("Input", """{"referenceKey":"customer-ref"}""")),
        _ => throw new ArgumentOutOfRangeException(nameof(source))
    };

    private static ServiceProvider ProtectedProvider(int protectedDepth, bool credential = false, Action<IServiceCollection>? configure = null) => Provider(services =>
    {
        MemberReadsOn(services);
        services.AddSingleton<IActivitySerializedShapeSource>(new ProtectedMemberShape(protectedDepth, credential));
        configure?.Invoke(services);
    });

    // An object with "account.password" and "account.name", protected at one depth of the path to the password.
    private sealed class ProtectedMemberShape(int protectedDepth, bool credential) : IActivitySerializedShapeSource
    {
        public ValueTask<ActivitySerializedShape?> DescribeResultAsync(IActivityDefinitionVersion admittedVersion, string projectionKey,
            ImmutableArray<string> memberPath, ActivitySerializedShapeLimits limits, CancellationToken cancellationToken = default) => Describe(memberPath);

        public ValueTask<ActivitySerializedShape?> DescribeDeclaredTypeAsync(TypeReference declaredType, string ownerContractIdentity,
            ImmutableArray<string> memberPath, ActivitySerializedShapeLimits limits, CancellationToken cancellationToken = default) => Describe(memberPath);

        private ValueTask<ActivitySerializedShape?> Describe(ImmutableArray<string> path)
        {
            var isProtected = path.Length == protectedDepth && path.SequenceEqual(new[] { "account", "password" }.Take(protectedDepth));
            return ValueTask.FromResult<ActivitySerializedShape?>(Known() with
            {
                IsSensitive = isProtected && !credential ? true : null,
                IsCredential = isProtected && credential ? true : null
            });
        }
    }
}
