using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Xunit;

namespace Elsa.Architecture.Analyzers.Tests;

public sealed class CapabilityBoundaryTests
{
    private const string Management = """
        namespace Example.Core.Management
        {
            public interface ISecretAdministration { void Rotate(); }
            internal sealed class SecretAdministration : ISecretAdministration { public void Rotate() { } }
            public static class SecretPolicy
            {
                internal static void Apply() { }
                public static void Validate() { }
            }
        }
        """;

    private const string Transport = """
        namespace MinimalEndpoints { public abstract class ApiEndpointBase { public void HandleAsync() { } } public abstract class ApiEndpoint<T> : ApiEndpointBase { } }
        namespace FastEndpoints { public abstract class BaseEndpoint { } public abstract class Endpoint<T> : BaseEndpoint { } }
        """;

    private const string Api = """
        namespace Example.Core.Management
        {
            public abstract class Operation : MinimalEndpoints.ApiEndpointBase { }
            public sealed class RotateSecret : Operation { public void Execute() { } }
            public sealed class ListSecrets : FastEndpoints.BaseEndpoint { }
            public sealed class PromptEndpoint { }
        }
        """;

    [Fact]
    public async Task Supported_calls_and_local_implementation_details_are_allowed()
    {
        Assert.Empty(await AnalyzeAsync("""
            using Contract = Example.Core.Management.ISecretAdministration;
            namespace Example.Core.Reporting
            {
                public class Report(Contract administration)
                {
                    public void Run()
                    {
                        administration.Rotate();
                        Management.SecretPolicy.Validate();
                        _ = new Management.PromptEndpoint();
                    }
                }
            }
            namespace Example.Core.Management.Rotation.Models
            {
                internal class Rotation { public void Run() => new SecretAdministration().Rotate(); }
            }
            """, Management + Api));
    }

    [Theory]
    [InlineData("using Impl = Example.Core.Management.SecretAdministration;", "new Impl().Rotate()")]
    [InlineData("", "new global::Example.Core.Management.SecretAdministration().Rotate()")]
    [InlineData("using Example.Core.Management;", "new SecretAdministration().Rotate()")]
    [InlineData("", "_ = typeof(Management.SecretAdministration)")]
    [InlineData("using Alias = System.Collections.Generic.List<Example.Core.Management.SecretAdministration>;", "_ = new Alias()")]
    [InlineData("using Alias = System.Collections.Generic.List<Example.Core.Management.SecretAdministration>.Enumerator;", "_ = typeof(Alias)")]
    [InlineData("", "_ = new System.Collections.Generic.List<Management.SecretAdministration>()")]
    public async Task A_private_implementation_has_one_finding_regardless_of_spelling(string imports, string statement)
    {
        var findings = await AnalyzeAsync($$"""
            {{imports}}
            namespace Example.Core.Reporting;
            internal class Report { public void Run() { {{statement}}; } }
            """, Management);
        AssertFinding(findings, "ELSAARCH001", "Example.Core.Management.SecretAdministration");
    }

    [Theory]
    [InlineData("using static Example.Core.Management.SecretPolicy;", "Apply()")]
    [InlineData("", "Management.SecretPolicy.Apply()")]
    public async Task Public_types_do_not_expose_their_internal_operations(string imports, string call)
    {
        var findings = await AnalyzeAsync($$"""
            {{imports}}
            namespace Example.Core.Reporting;
            internal class Report { public void Run() => {{call}}; }
            """, Management);
        AssertFinding(findings, "ELSAARCH001", "SecretPolicy.Apply");
    }

    [Theory]
    [InlineData("value.Rotate();")]
    [InlineData("SecretExtensions.Rotate(value);")]
    [InlineData("value.Rotate(); SecretExtensions.Rotate(value);")]
    public async Task Both_extension_spellings_identify_the_same_declaring_method(string statements)
    {
        var findings = await AnalyzeAsync($$"""
            using Example.Core.Management;
            namespace Example.Core.Reporting;
            internal class Report
            {
                public void Run(string value)
                {
                    {{statements}}
                }
            }
            """, """
            namespace Example.Core.Management;
            public static class SecretExtensions { internal static void Rotate(this string value) { } }
            """);
        AssertFinding(findings, "ELSAARCH001", "Management.SecretExtensions.Rotate");
    }

    [Theory]
    [InlineData("Management.Dispatch.Current().HandleAsync()")]
    [InlineData("Management.Dispatch.Current()?.HandleAsync()")]
    [InlineData("System.Action run = Management.Dispatch.Current().HandleAsync")]
    public async Task A_framework_member_used_on_an_inferred_endpoint_identifies_the_endpoint(string statement)
    {
        var findings = await AnalyzeAsync($$"""
            namespace Example.Core.Reporting;
            internal class Report { public void Run() { {{statement}}; } }
            """, Api + """
            namespace Example.Core.Management
            {
                public static class Dispatch { public static RotateSecret Current() => new(); }
            }
            """);
        AssertFinding(findings, "ELSAARCH002", "Management.RotateSecret");
    }

    [Theory]
    [InlineData("var values = new Management.Batch { 1, 2 };", "Add")]
    [InlineData("Management.Batch values = [1, 2];", "Add")]
    [InlineData("Management.Batch values = [..new int[] { 1, 2 }];", "Add")]
    [InlineData("_ = new Management.Batch() is (1, 2);", "Deconstruct")]
    [InlineData("var (left, right) = new Management.Batch();", "Deconstruct")]
    [InlineData("var results = from value in new Management.Batch() select value + 1;", "Select")]
    public async Task Implicit_calls_to_an_internal_operation_identify_its_owner(string statement, string operation)
    {
        var findings = await AnalyzeAsync($$"""
            namespace Example.Core.Reporting;
            internal class Report { public void Run() { {{statement}} } }
            """, DeclareBatch("""
                internal void Add(int value) { }
                public void Add(string other) { }
                internal void Deconstruct(out int left, out int right) { left = right = 0; }
                internal int Select(System.Func<int, int> selector) => selector(0);
                """));
        AssertFinding(findings, "ELSAARCH001", "Management.Batch." + operation);
    }

    [Theory]
    [InlineData("new Management.DispatchResult().Execute()")]
    [InlineData("Management.Dispatch.Current().Execute()")]
    public async Task An_inherited_application_method_identifies_the_actual_endpoint(string call)
    {
        var findings = await AnalyzeAsync($$"""
            namespace Example.Core.Reporting;
            internal class Report { public void Run() => {{call}}; }
            """, """
            namespace Example.Core.Reporting
            {
                public abstract class Operation : MinimalEndpoints.ApiEndpointBase { public void Execute() { } }
            }
            namespace Example.Core.Management
            {
                public sealed class DispatchResult : Reporting.Operation { }
                public static class Dispatch { public static DispatchResult Current() => new(); }
            }
            """);
        // The base declaration in Owner.cs is independently visible across the capability boundary.
        var calls = findings.Where(finding => finding.Location.SourceTree?.FilePath == "Caller.cs").ToImmutableArray();
        AssertFinding(calls, "ELSAARCH002", "Management.DispatchResult");
        Assert.Single(findings, finding => finding.Location.SourceTree?.FilePath == "Owner.cs");
    }

    [Theory]
    [InlineData("var batch = new Management.Batch { other.Value };", true)]
    [InlineData("var batch = new Report { 1 };", false)]
    [InlineData("Report batch = [1];", false)]
    [InlineData("Management.Batch batch = [other.Value];", true)]
    [InlineData("Management.Batch batch = [];", false)]
    public async Task Access_to_add_depends_on_the_collection_instead_of_the_element(string statement, bool needsGrant)
    {
        var findings = await AnalyzeAsync($$"""
            namespace Example.Core.Reporting;
            internal class Report : Management.Batch
            {
                public int Value => 1;
                public void Run(Report other) { {{statement}} }
            }
            """, DeclareBatch("protected internal void Add(int value) { }"));
        if (needsGrant)
            AssertFinding(findings, "ELSAARCH001", "Management.Batch.Add");
        else
            Assert.Empty(findings);
    }

    [Theory]
    [InlineData("Management.Batch batch = [];", "Batch.Batch")]
    [InlineData("var (a, b) = parent;", "Batch.Deconstruct")]
    [InlineData("var (a, b) = other;", null)]
    [InlineData("var ((a, b), c) = (other, 1);", null)]
    [InlineData("var ((a, b), c) = (parent, 1);", "Batch.Deconstruct")]
    [InlineData("var ((a, b), c) = new Pair<Report>(other);", null)]
    [InlineData("var ((a, b), c) = new Pair<Management.Batch>(parent);", "Batch.Deconstruct")]
    [InlineData("_ = parent is (1, 2);", "Batch.Deconstruct")]
    [InlineData("_ = other is (1, 2);", null)]
    [InlineData("foreach (var (a, b) in new[] { other }) { }", null)]
    public async Task Implicit_access_distinguishes_inheritance_from_an_assembly_grant(string statement, string? dependency)
    {
        var findings = await AnalyzeAsync($$"""
            namespace Example.Core.Reporting;
            internal class Report : Management.Batch
            {
                public void Run(Report other, Management.Batch parent) { {{statement}} }
            }
            internal record Pair<T>(T First, int Second = 0);
            """, DeclareBatch("""
                protected internal Batch() { }
                protected internal void Deconstruct(out int a, out int b) { a = b = 0; }
                public void Add(int value) { }
                """));
        if (dependency is null)
            Assert.Empty(findings);
        else
            AssertFinding(findings, "ELSAARCH001", dependency);
    }

    [Fact]
    public async Task Public_collection_operations_and_calls_on_the_framework_itself_are_allowed()
    {
        Assert.Empty(await AnalyzeAsync("""
            namespace Example.Core.Reporting;
            internal class Report
            {
                public void Run(MinimalEndpoints.ApiEndpointBase handler)
                {
                    handler.HandleAsync();
                    var values = new System.Collections.Generic.List<int> { 1, 2 };
                    System.Collections.Generic.List<int> more = [1, ..values];
                    var (left, right) = (1, 2);
                }
            }
            """));
    }

    [Theory]
    [InlineData("using Action = Example.Core.Management.RotateSecret;", "new Action().Execute()", "RotateSecret")]
    [InlineData("", "new global::Example.Core.Management.RotateSecret().Execute()", "RotateSecret")]
    [InlineData("", "_ = typeof(Management.ListSecrets)", "ListSecrets")]
    public async Task Transport_entry_points_remain_private_even_when_public(string imports, string call, string target)
    {
        var findings = await AnalyzeAsync($$"""
            {{imports}}
            namespace Example.Core.Reporting;
            internal class Report { public void Run() { {{call}}; } }
            """, Api);
        AssertFinding(findings, "ELSAARCH002", target);
    }

    [Theory]
    [InlineData("MinimalEndpoints.ApiEndpoint<string>")]
    [InlineData("FastEndpoints.Endpoint<string>")]
    public async Task Inheriting_a_framework_base_does_not_invoke_an_endpoint(string frameworkBase)
    {
        Assert.Empty(await AnalyzeAsync($$"""
            namespace Example.Core.Reporting;
            internal class Report : {{frameworkBase}} { }
            """));
    }

    [Theory]
    [InlineData("new { Version = 1 }.Version", false)]
    [InlineData("new { Job = new Management.SecretAdministration() }.Job", true)]
    public async Task An_anonymous_projection_has_no_capability_but_its_values_are_checked(string expression, bool usesPrivateType)
    {
        var findings = await AnalyzeAsync($$"""
            namespace Example.Core.Reporting;
            internal class Report { public object Read() => {{expression}}; }
            """, Management);
        if (usesPrivateType)
            AssertFinding(findings, "ELSAARCH001", "Management.SecretAdministration");
        else
            Assert.Empty(findings);
    }

    [Theory]
    [InlineData("routes.MapEndpoint<Management.RotateSecret>()", false)]
    [InlineData("MinimalEndpoints.ApiEndpointMapper.MapEndpoint<Management.RotateSecret>(routes)", false)]
    [InlineData("Local.MapEndpoint<Management.RotateSecret>()", true)]
    [InlineData("routes.MapEndpoint<Management.RotateSecret>(new Management.RotateSecret().ToString())", true)]
    public async Task Only_the_framework_registration_can_name_an_endpoint_without_calling_it(string statement, bool violatesBoundary)
    {
        var reference = Compile("MinimalEndpoints", ("Transport.cs", Transport), ("Mapper.cs", """
            namespace MinimalEndpoints;
            public class EndpointGroup { }
            public static class ApiEndpointMapper
            {
                public static void MapEndpoint<T>(this EndpointGroup group, string route = "") { }
            }
            """)).ToMetadataReference();
        var findings = await AnalyzeAsync($$"""
            using MinimalEndpoints;
            namespace Example.Core.Reporting;
            internal static class Local
            {
                private static void MapEndpoint<T>() { }
                public static void Register(EndpointGroup routes) => {{statement}};
            }
            """, Api, reference: reference);
        if (violatesBoundary)
            AssertFinding(findings, "ELSAARCH002", "Management.RotateSecret");
        else
            Assert.Empty(findings);
    }

    [Theory]
    [InlineData("Dispatch.Run(new Management.RotateSecret())", true)]
    [InlineData("Dispatch.Run(new())", true)]
    [InlineData("Dispatch.Describe(new())", false)]
    public async Task Target_typed_creation_preserves_the_endpoint_boundary(string expression, bool usesEndpoint)
    {
        var findings = await AnalyzeAsync($$"""
            using Dispatch = Example.Core.Management.Dispatch;
            namespace Example.Core.Reporting;
            internal class Report { public void Run() => {{expression}}; }
            """, Api + """
            namespace Example.Core.Management
            {
                public static class Dispatch
                {
                    public static void Run(RotateSecret endpoint) => endpoint.Execute();
                    public static void Describe(PromptEndpoint model) { }
                }
            }
            """);
        if (usesEndpoint)
            AssertFinding(findings, "ELSAARCH002", "Management.RotateSecret");
        else
            Assert.Empty(findings);
    }

    [Theory]
    [InlineData("", "Management.Policy.Apply()", true)]
    [InlineData(": Management.Policy", "Management.Policy.Apply()", false)]
    [InlineData(": Management.Policy", "base.Check()", false)]
    [InlineData(": Management.Policy", "other.Check()", false)]
    [InlineData(": Management.Policy", "other?.Check()", false)]
    [InlineData(": Management.Policy", "other.Callback()", false)]
    [InlineData(": Management.Policy", "other.Callback.Invoke()", false)]
    [InlineData(": Management.Policy", "policy.Callback()", true)]
    [InlineData(": Management.Policy", "other?.Notify()", false)]
    [InlineData(": Management.Policy", "policy?.Notify()", true)]
    [InlineData(": Management.Policy", "policy.Check()", true)]
    [InlineData(": Management.Policy", "policy?.Check()", true)]
    [InlineData(": Management.Policy", "policy.State = 1", true)]
    [InlineData(": Management.Policy", "other.State = 1", false)]
    [InlineData(": Management.Policy", "_ = new Management.Policy()", true)]
    public async Task Protected_internal_access_requires_a_supported_protected_path_or_the_same_capability(
        string inheritance, string statement, bool dependsOnAssembly)
    {
        var findings = await AnalyzeAsync($$"""
            namespace Example.Core.Reporting;
            public class Report {{inheritance}}
            {
                public void Run(Report other, Management.Policy policy) { {{statement}}; }
            }
            """, """
            namespace Example.Core.Management;
            public class Policy
            {
                protected internal Policy() { }
                protected internal static void Apply() { }
                protected internal void Check() { }
                protected internal System.Action Callback = () => { };
                protected internal System.Action Notify => () => { };
                public int State { get; protected internal set; }
            }
            internal class CheckPolicy { public void Run() => Policy.Apply(); }
            """);
        if (dependsOnAssembly)
            AssertFinding(findings, "ELSAARCH001", "Management.Policy");
        else
            Assert.Empty(findings);
    }

    [Fact]
    public async Task A_nested_converter_can_use_its_protected_base_constructor()
    {
        Assert.Empty(await AnalyzeAsync("""
            namespace Example.Core.Reporting;
            internal class Report
            {
                private sealed class Converter : Management.Converter<int> { }
            }
            """, """
            namespace Example.Core.Management;
            public abstract class Converter<T> { protected internal Converter() { } }
            """));
    }

    [Fact]
    public async Task An_endpoint_in_another_project_is_not_a_supported_service_even_in_the_same_namespace()
    {
        var reference = Compile("Example.Api", ("Transport.cs", Transport), ("Api.cs", Api)).ToMetadataReference();
        var findings = await AnalyzeAsync("""
            namespace Example.Core.Management;
            internal class Report { public void Run() => new RotateSecret().Execute(); }
            """, reference: reference);
        AssertFinding(findings, "ELSAARCH002", "RotateSecret");
    }

    [Theory]
    [InlineData("internal class Endpoint { }")]
    [InlineData("public record Request(int Id);")]
    [InlineData("public struct Response { }")]
    [InlineData("public delegate void Handler();")]
    [InlineData("internal class Validator<T> { }")]
    public async Task Standalone_roles_need_an_operation_name(string declaration)
    {
        var finding = Assert.Single(await AnalyzeAsync($"namespace Example.Core.Management; {declaration}"));
        Assert.Equal("ELSAARCH003", finding.Id);
        Assert.Contains("Example.Core.Management.", finding.GetMessage());
    }

    [Fact]
    public async Task Nested_supporting_types_and_external_contracts_are_not_standalone_local_roles()
    {
        var reference = Compile("Partner", ("Wire.cs", "namespace Partner; public class Request { }")).ToMetadataReference();
        Assert.Empty(await AnalyzeAsync("""
            namespace Example.Core.Management;
            public class RotateSecret
            {
                public record Request(Partner.Request Original);
                public void Handle(Request request) { }
            }
            """, reference: reference));
    }

    [Theory]
    [InlineData("Elsa.Workflows.Engine", "Turns", "Ownership")]
    [InlineData("Elsa.Actors", "Ownership", "Storage")]
    [InlineData("Elsa.Workflows.Runtime.Graph", "Internal", "Models")]
    public async Task Shared_execution_concerns_can_use_the_same_state_machine(string assembly, string caller, string owner)
    {
        Assert.Empty(await AnalyzeAsync(
            $"namespace {assembly}.{caller}; internal class Run : {assembly}.{owner}.State {{ }}",
            $"namespace {assembly}.{owner}; internal class State {{ }}", assembly));
    }

    [Fact]
    public async Task Unresolved_ownership_is_visible_for_review()
    {
        var findings = await AnalyzeAsync("""
            namespace Example.Core.Reporting;
            internal class Report : UndeclaredOwner.State { }
            """, "namespace UndeclaredOwner; internal class State { }");
        AssertFinding(findings, "ELSAARCH004", "UndeclaredOwner.State");
    }

    [Theory]
    [InlineData("new Management.SecretService()")]
    [InlineData("new()")]
    public async Task An_internal_constructor_is_private_even_on_a_public_type(string creation)
    {
        var findings = await AnalyzeAsync($$"""
            namespace Example.Core.Reporting;
            internal class Report { public Management.SecretService Create() => {{creation}}; }
            """, "namespace Example.Core.Management; public class SecretService { internal SecretService() { } }");
        AssertFinding(findings, "ELSAARCH001", "SecretService");
    }

    [Fact]
    public async Task A_private_base_class_is_owned_by_its_declaring_capability()
    {
        var findings = await AnalyzeAsync("namespace Example.Core.Reporting; internal class Report : Management.State { }",
            "namespace Example.Core.Management; internal class State { }");
        AssertFinding(findings, "ELSAARCH001", "Management.State");
    }

    [Fact]
    public async Task Private_access_from_an_independent_capability_inside_the_engine_is_still_checked()
    {
        var findings = await AnalyzeAsync("""
            namespace Elsa.Workflows.Engine.Inspection;
            internal class Report { public object Read() => new Turns.State(); }
            """, "namespace Elsa.Workflows.Engine.Turns; internal class State { }", "Elsa.Workflows.Engine");
        Assert.Equal("ELSAARCH001", Assert.Single(findings).Id);
    }

    [Fact]
    public async Task The_DI_registration_can_name_a_default_but_its_factory_cannot_call_private_behavior()
    {
        const string registration = """
            namespace Microsoft.Extensions.DependencyInjection;
            public static class ServiceCollectionServiceExtensions
            {
                public static void AddScoped<TContract, TDefault>() { }
                public static void AddScoped(System.Action factory) { }
            }
            """;
        var reference = Compile("Microsoft.Extensions.DependencyInjection.Abstractions", ("DI.cs", registration)).ToMetadataReference();
        var findings = await AnalyzeAsync("""
            using static Microsoft.Extensions.DependencyInjection.ServiceCollectionServiceExtensions;
            namespace Example.Core;
            public class Composition
            {
                public void Register()
                {
                    AddScoped<Management.ISecretAdministration, Management.SecretAdministration>();
                    AddScoped(() => Management.SecretPolicy.Apply());
                }
            }
            """, Management, reference: reference);
        AssertFinding(findings, "ELSAARCH001", "SecretPolicy.Apply");
    }

    [Fact]
    public async Task JSON_metadata_can_name_an_internal_wire_model_but_application_code_cannot_use_it()
    {
        var findings = await AnalyzeAsync("""
            using System.Text.Json.Serialization;
            namespace Example.Core.Reporting;
            [JsonSerializable(typeof(Management.RotateSecretRequest))]
            internal class JsonContext { }
            internal class Report { public object Read() => new Management.RotateSecretRequest(); }
            """, """
            namespace System.Text.Json.Serialization
            {
                public class JsonSerializableAttribute(System.Type type) : System.Attribute { }
            }
            namespace Example.Core.Management { internal class RotateSecretRequest { } }
            """);
        AssertFinding(findings, "ELSAARCH001", "Example.Core.Management.RotateSecretRequest");
        Assert.Contains("Reporting.Report", findings.Single().GetMessage());
    }

    [Fact]
    public async Task Partial_declarations_still_have_one_subject_and_one_name_finding()
    {
        var findings = await AnalyzeAsync("namespace Example.Core; public partial class Handler { }",
            "namespace Example.Core; public partial class Handler { }");
        Assert.Equal("ELSAARCH003", Assert.Single(findings).Id);
    }

    [Fact]
    public async Task The_same_target_reached_from_two_callers_has_two_subjects()
    {
        var findings = await AnalyzeAsync("""
            namespace Example.Core.Reporting;
            internal class First { public object Read() => new Management.SecretAdministration(); }
            internal class Second { public object Read() => new Management.SecretAdministration(); }
            """, Management);
        Assert.Equal(2, findings.Length);
        Assert.Contains(findings, finding => finding.GetMessage().Contains("Reporting.First"));
        Assert.Contains(findings, finding => finding.GetMessage().Contains("Reporting.Second"));
    }

    [Fact]
    public async Task Legacy_endpoint_folders_do_not_merge_unrelated_capabilities()
    {
        var findings = await AnalyzeAsync("""
            namespace Example.Core.Endpoints.Instances.List;
            internal class Report { public object Run() => typeof(History.Event.ShowEvent); }
            """, "namespace Example.Core.Endpoints.History.Event; internal class ShowEvent : MinimalEndpoints.ApiEndpointBase { }");
        AssertFinding(findings, "ELSAARCH002", "ShowEvent");
    }

    [Fact]
    public async Task An_explicit_sibling_grant_needs_review_of_the_shared_capability()
    {
        var reference = Compile("Example.Foundation", ("Contract.cs", """
            [assembly: System.Runtime.CompilerServices.InternalsVisibleTo("Example.Core")]
            namespace Example.Foundation.Management;
            internal class Scope { }
            """)).ToMetadataReference();
        var findings = await AnalyzeAsync("""
            namespace Example.Core.Management;
            internal class Report { public object Read() => new Example.Foundation.Management.Scope(); }
            """, reference: reference);
        AssertFinding(findings, "ELSAARCH004", "Example.Foundation.Management.Scope");
    }

    [Theory]
    [InlineData("record.State = 1", "State")]
    [InlineData("record.Revision++", "Revision")]
    [InlineData("(record.State, _) = (1, 2)", "State")]
    [InlineData("(record.Revision, _) = (1, 2)", null)]
    [InlineData("_ = nameof(record.Revision)", null)]
    [InlineData("_ = record[0]", "this")]
    [InlineData("record[1] = 2", null)]
    [InlineData("_ = record.Revision", "Revision")]
    [InlineData("_ = record with { Acknowledged = true }", "Acknowledged")]
    [InlineData("record.Revision = record.State", null)]
    public async Task Only_the_accessor_used_by_the_caller_is_checked(string expression, string? restricted)
    {
        var findings = await AnalyzeAsync($$"""
            namespace Example.Core.Reporting;
            internal class Report { public void Run(Management.Item record) { {{expression}}; } }
            """, """
            namespace Example.Core.Management;
            public record Item
            {
                public int State { get; internal set; }
                public int this[int index] { internal get => index; set { } }
                public int Revision { internal get; set; }
                public bool Acknowledged { get; internal init; }
            }
            """);
        if (restricted is null)
            Assert.Empty(findings);
        else
            AssertFinding(findings, "ELSAARCH001", restricted);
    }

    [Theory]
    [InlineData("internal class Report : Management.Job { public Report() : base(1) { } }")]
    [InlineData("internal class Report() : Management.Job(1);")]
    public async Task A_base_initializer_cannot_reach_an_internal_constructor(string declaration)
    {
        var findings = await AnalyzeAsync($"namespace Example.Core.Reporting; {declaration}",
            "namespace Example.Core.Management; public class Job { internal Job(int id) { } }");
        AssertFinding(findings, "ELSAARCH001", "Management.Job");
    }

    [Theory]
    [InlineData("internal Job() { }", "", true)]
    [InlineData("internal Job() { }", "public Report() { }", true)]
    [InlineData("internal Job(int id = 0) { }", "", true)]
    [InlineData("internal Job(params int[] ids) { }", "public Report() { }", true)]
    [InlineData("internal Job(int id = 0) { } public Job() { }", "", false)]
    [InlineData("private protected Job(int id) { }", "public Report() : base(1) { }", true)]
    [InlineData("private protected Job() { }", "", true)]
    public async Task Only_the_selected_base_constructor_counts_as_a_dependency(string constructors, string caller, bool restricted)
    {
        var findings = await AnalyzeAsync(
            $"namespace Example.Core.Reporting; internal class Report : Management.Job {{ {caller} }}",
            $"namespace Example.Core.Management; public class Job {{ {constructors} }}");
        if (restricted)
            AssertFinding(findings, "ELSAARCH001", "Management.Job");
        else
            Assert.Empty(findings);
    }

    [Fact]
    public async Task A_private_protected_getter_is_still_private_to_the_capability()
    {
        var findings = await AnalyzeAsync(
            "namespace Example.Core.Reporting; internal class Report : Management.Job { public int Get() => State; }",
            "namespace Example.Core.Management; public class Job { public int State { private protected get; set; } }");
        AssertFinding(findings, "ELSAARCH001", "Management.Job.State");
    }

    [Theory]
    [InlineData("Resolve<Management.SecretAdministration>()", false)]
    [InlineData("(Management.SecretAdministration)Resolve<object>()", false)]
    [InlineData("Resolve<object>() is Management.SecretAdministration", false)]
    [InlineData("{ _ = new Management.SecretAdministration(); return new object(); }", false)]
    [InlineData("new Management.SecretAdministration() is object ? new object() : new object()", false)]
    [InlineData("new System.Tuple<object>(new Management.SecretAdministration())", false)]
    [InlineData("new Management.SecretAdministration()", true)]
    [InlineData("(new Management.SecretAdministration())", true)]
    [InlineData("{ return (object)(new Management.SecretAdministration()); }", true)]
    [InlineData("Resolve<bool>() ? new Management.SecretAdministration() : new object()", true)]
    public async Task A_registration_factory_can_create_only_the_private_default_it_returns(string expression, bool registersDefault)
    {
        var reference = Compile("Microsoft.Extensions.DependencyInjection.Abstractions", ("DI.cs", """
            namespace Microsoft.Extensions.DependencyInjection;
            public static class ServiceCollectionServiceExtensions
            {
                public static void AddScoped(System.Func<object> factory) { }
            }
            """)).ToMetadataReference();
        var findings = await AnalyzeAsync($$"""
            using static Microsoft.Extensions.DependencyInjection.ServiceCollectionServiceExtensions;
            namespace Example.Core.Reporting;
            internal class Report
            {
                public void Run() => AddScoped(() => {{expression}});
                private static T Resolve<T>() => throw new System.NotSupportedException();
            }
            """, Management, reference: reference);
        if (registersDefault)
            Assert.Empty(findings);
        else
            AssertFinding(findings, "ELSAARCH001", "Management.SecretAdministration");
    }

    private static string DeclareBatch(string members) => $$"""
        namespace Example.Core.Management;
        public class Batch : System.Collections.Generic.IEnumerable<int>
        {
            {{members}}
            public System.Collections.Generic.IEnumerator<int> GetEnumerator() => throw new System.NotSupportedException();
            System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
        }
        """;

    private static void AssertFinding(ImmutableArray<Diagnostic> findings, string id, string target)
    {
        var finding = Assert.Single(findings);
        Assert.Equal(id, finding.Id);
        Assert.Equal("Caller.cs", finding.Location.SourceTree!.FilePath);
        Assert.Contains("Example.Core.", finding.GetMessage());
        Assert.Contains(target, finding.GetMessage());
    }

    private static async Task<ImmutableArray<Diagnostic>> AnalyzeAsync(
        string source, string declarations = "", string assembly = "Example.Core", MetadataReference? reference = null)
    {
        var compilation = Compile(assembly, ("Caller.cs", source), ("Owner.cs", declarations));
        compilation = compilation.AddReferences(reference ?? Compile("Transport", ("Api.cs", Transport)).ToMetadataReference());
        Assert.Empty(compilation.GetDiagnostics().Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error));
        return await compilation.WithAnalyzers([new CapabilityBoundaryAnalyzer()]).GetAnalyzerDiagnosticsAsync();
    }

    private static CSharpCompilation Compile(string assembly, params (string Path, string Source)[] sources) =>
        CSharpCompilation.Create(assembly,
            sources.Select(file => CSharpSyntaxTree.ParseText(file.Source, path: file.Path)),
            [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)],
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
}
