using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Elsa.Primitives.Models;
using Elsa.Serialization.Core;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Services.Executables;
using Xunit;
using static Elsa.Workflows.Runtime.KernelHost.TestSupport.Compiled;
using Contract = Kernel.Foundation.Contracts;

namespace Elsa.Workflows.Runtime.KernelHost.Tests;

/// <summary>
/// A .NET value supplied when a workflow starts uses the same member names as an activity result (#4178), so one
/// picked member name works for either source.
/// </summary>
public sealed class StartValueMemberReadTests
{
    [Fact]
    public async Task A_net_start_value_is_read_by_the_names_an_activity_result_uses()
    {
        // The two steps both kernel dispatchers apply to a start's inputs: conversion, then the executable's input contract.
        var supplied = new Dictionary<string, JsonElement>
        {
            ["Order"] = JsonConversionContract.SerializeToElement(new Order("order-1", new Customer("cust-7", "Ada")))
        };
        var contract = new WorkflowExecutableInputContract(WorkflowExecutableInputContract.CurrentVersion,
            [new("Order", new TypeReference("shop.order"), isRequired: true)]);
        var types = new InstalledActivityTests.Registry(("shop.order", typeof(Order)));
        var admitted = new WorkflowExecutableInputValidator(types).Validate(contract, supplied);
        Assert.True(admitted.IsValid, string.Join(" ", admitted.Findings.Select(finding => finding.Message)));
        var input = new JsonObject();
        foreach (var (name, value) in admitted.NormalizedInputs) input.Add(name, JsonNode.Parse(value.GetRawText()));

        var workflow = MapShipped(Executable(Sequence("root",
            SetOutput("id", "id", RequestMember("value", "Order", "customer", "customerId")),
            SetOutput("name", "name", RequestMember("value", "Order", "customer", "display_name")))));
        var turn = await NativeTurn.StartAsync(workflow, input: input);

        Assert.Equal(Contract.ActorStatus.Finished, turn.Status);
        Assert.Equal("cust-7", turn.Output!["id"]!.GetValue<string>());
        Assert.Equal("Ada", turn.Output["name"]!.GetValue<string>());
    }

    private sealed record Order(string OrderId, Customer Customer);

    private sealed record Customer(string CustomerId, [property: JsonPropertyName("display_name")] string DisplayName);
}
