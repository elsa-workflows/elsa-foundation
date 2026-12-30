using Elsa.Decisions;
using Elsa.Decisions.Core;
using Microsoft.Extensions.DependencyInjection;

const string table = """
    <definitions xmlns="https://www.omg.org/spec/DMN/20191111/MODEL/" id="defs" name="Example" namespace="urn:example">
      <decision id="approval" name="Approval">
        <decisionTable id="table" hitPolicy="UNIQUE">
          <input id="input"><inputExpression id="expression" typeRef="number"><text>amount</text></inputExpression></input>
          <output id="output" name="result" typeRef="number"/>
          <rule id="rule">
            <inputEntry id="test"><text>&lt;= 1000</text></inputEntry>
            <outputEntry id="value"><text>1</text></outputEntry>
          </rule>
        </decisionTable>
      </decision>
    </definitions>
    """;

var services = new ServiceCollection();
services.AddScoped<IDecisionCompiler, DecisionEngine>();
services.AddScoped<IDecisionEvaluator, DecisionEngine>();
using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
using var scope = provider.CreateScope();
var compiler = scope.ServiceProvider.GetRequiredService<IDecisionCompiler>();
var evaluator = scope.ServiceProvider.GetRequiredService<IDecisionEvaluator>();
var compilation = compiler.Compile(table);
if (!compilation.Success)
    throw new InvalidOperationException("The example table failed to compile.");

var inputs = new Dictionary<string, DecisionValue> { ["amount"] = new("number", "1000") };
var outcome = evaluator.Evaluate(compilation.Artifact!, inputs);
if (outcome.Status != "Success" || outcome.Result.GetProperty("kind").GetString() != "number"
    || outcome.Result.GetProperty("value").GetString() != "1")
    throw new InvalidOperationException("Unexpected decision result.");

Console.WriteLine("Approved at the inclusive limit.");
