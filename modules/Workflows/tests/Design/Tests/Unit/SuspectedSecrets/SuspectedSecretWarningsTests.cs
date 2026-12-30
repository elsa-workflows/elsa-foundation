using System.Text.Json;
using Elsa.Activities.Design.Core.Models;
using Elsa.Expressions.Core.Models;
using Elsa.Primitives.Models;
using Elsa.Workflows.Design.Core.Models;
using Elsa.Workflows.Design.Tests.Unit.BaselineValidatorTests;
using Elsa.Workflows.Design.Validations.Core.Contracts;
using Elsa.Workflows.Design.Validations.Core.Models;
using Elsa.Workflows.Design.Validations.SuspectedSecrets;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Elsa.Workflows.Design.Tests.Unit.BaselineValidatorTests.ValidatorTestHelpers;

namespace Elsa.Workflows.Design.Tests.Unit.SuspectedSecrets;

public sealed class SuspectedSecretWarningsTests
{
    private const string MadeUp = "made-up-value";

    [Fact]
    public async Task An_input_with_a_suspected_secret_gets_a_warning_that_names_the_place_and_never_the_value()
    {
        var warning = Assert.Single(await Validate(State([Node("call", inputs: [LiteralInput("body-key", $"grant_type=x&client_secret={MadeUp}")])])));

        Assert.Equal(("call/inputs/body-key", SuspectedSecretWarnings.Type, ValidationSeverities.Warning), (warning.Path, warning.Type, warning.Severity));
        Assert.Contains("Input 'Body' of activity 'call'", warning.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(MadeUp, warning.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Default_values_of_variables_and_workflow_inputs_are_searched()
    {
        var token = Variable("v1", "ApiToken") with { Default = ArgumentValue.FromClr(MadeUp) };
        var container = Node("container", containerVariables: [token with { ReferenceKey = "v2", Name = "Password" }]);
        var input = Input("i1", "ClientSecret") with { DefaultValue = JsonSerializer.SerializeToElement(MadeUp) };

        var warnings = await Validate(StateWithRoot(container, variables: [token], inputs: [input]));

        Assert.Equal(["$workflow/inputs/i1", "$workflow/variables/ApiToken", "container/variables/Password"], warnings.Select(warning => warning.Path).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task The_value_of_a_step_that_sets_a_variable_is_judged_by_the_name_of_the_variable()
    {
        var set = Node("set", activityVersionId: "", inputs: [LiteralInput("value", MadeUp)]) with
        {
            Intrinsic = new(AuthoredWorkflowIntrinsicKind.Set, new TypeReference("String"), new VariableReference("v1"))
        };

        Assert.Equal("set/inputs/value", Assert.Single(await Validate(State([set], variables: [Variable("v1", "ApiToken")]))).Path);
        Assert.Empty(await Validate(State([set], variables: [Variable("v1", "Region")])));
    }

    [Theory]
    [InlineData("Region", "ApiToken", 1)]
    [InlineData("ApiToken", "Region", 0)]
    public async Task A_step_that_sets_a_variable_of_a_container_is_judged_by_that_variable(string workflowVariable, string containerVariable, int warnings)
    {
        var set = Node("set", activityVersionId: "", inputs: [LiteralInput("value", MadeUp)]) with
        {
            Intrinsic = new(AuthoredWorkflowIntrinsicKind.Set, new TypeReference("String"), new VariableReference("v1", "container"))
        };
        var container = Node("container", childActivities: [set], containerVariables: [Variable("v1", containerVariable)]);

        Assert.Equal(warnings, (await Validate(StateWithRoot(container, variables: [Variable("v1", workflowVariable)]))).Count);
    }

    [Fact]
    public async Task The_value_of_a_step_that_sets_an_output_is_judged_by_the_name_of_the_output()
    {
        var set = Node("set", activityVersionId: "", inputs: [LiteralInput("name", "ApiToken"), LiteralInput("value", MadeUp)]) with
        {
            Intrinsic = new(AuthoredWorkflowIntrinsicKind.SetOutput, new TypeReference("String"))
        };

        Assert.Equal("set/inputs/value", Assert.Single(await Validate(State([set]))).Path);
    }

    [Fact]
    public async Task An_input_declared_a_credential_is_left_to_the_rule_that_refuses_it() =>
        Assert.Empty(await Validate(State([Node("call", inputs: [LiteralInput("password-key", MadeUp)])])));

    [Theory]
    [InlineData("Authorization", 0)]
    [InlineData("X-Api-Key", 1)]
    public async Task A_map_that_the_rule_refuses_for_its_credential_key_gets_no_warning_as_well(string header, int warnings)
    {
        var headers = JsonSerializer.Serialize(new Dictionary<string, string> { [header] = $"Bearer {MadeUp}" });

        Assert.Equal(warnings, (await Validate(State([Node("call", inputs: [LiteralInput("headers-key", headers)])]))).Count);
    }

    [Fact]
    public async Task The_script_of_a_script_activity_is_read_as_a_script()
    {
        Assert.Empty(await Validate(State([Node("script", "script-v1", inputs: [LiteralInput("code", "const page = 1;token=getToken();")])])));
        Assert.Single(await Validate(State([Node("script", "script-v1", inputs: [LiteralInput("code", $"const token = '{MadeUp}';")])])));
    }

    [Fact]
    public void The_feature_adds_the_warnings_as_one_more_draft_validator()
    {
        var services = new ServiceCollection();

        new WorkflowSecretWarningsFeature().ConfigureServices(services);

        var service = Assert.Single(services);
        Assert.Equal((typeof(IDraftValidator), typeof(SuspectedSecretWarnings)), (service.ServiceType, service.ImplementationType));
    }

    private static Task<IReadOnlyList<ValidationError>> Validate(WorkflowDefinitionState state) =>
        ValidatorTestHelpers.Validate(new SuspectedSecretWarnings(CatalogResolver(Catalog), Options(), Walker(), StructureService()), state);

    private static StubActivityCatalog Catalog => new StubActivityCatalog()
        .Add("av-1", [Input("body-key", "Body"), Input("password-key", "Password") with { IsCredential = true }, Input("headers-key", "Headers") with { CredentialKeys = ["Authorization"] }])
        .Add("script-v1", [Input("code", "Script")], designFacets: [new("elsa.outcomes", "1", JsonSerializer.SerializeToElement(new { scriptInput = "code" }))]);

    private static InputDefinition Input(string referenceKey, string name) =>
        new(referenceKey, name, new TypeReference("String"), StorageDriverType: null, DisplayName: name, Category: null, IsNullable: true);
}
