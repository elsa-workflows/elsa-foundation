using Elsa.Activities.Flowchart.Contracts;
using Elsa.Activities.Flowchart.Internal.Policies;
using Elsa.Activities.Flowchart.Models;
using Elsa.Workflows.Runtime.Core.Models;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Elsa.Activities.Flowchart.Tests.FlowchartConformanceCorpus;

namespace Elsa.Activities.Flowchart.Tests;

/// <summary>
/// The determinism byte-lock for the shipping join semantics, over the same multi-feature run
/// <see cref="FlowchartExecutionDeterminismCharacterizationTests"/> pins for the reachability one: a loop
/// iteration, a named-outcome decision, and a fork with an implicit join, in one graph.
/// <para>
/// The engine derives every record id from <see cref="FlowchartExecutionState.Sequence"/>, so the persisted id
/// stream is a pure function of the order and count of state mutations. Dead-path propagation adds mutations —
/// a path, an arrival and a diagnostic per untaken edge — which is exactly why the default needs its own lock
/// rather than inheriting one: an extra or reordered emission would otherwise be invisible.
/// </para>
/// </summary>
public sealed class FlowchartDeadPathDeterminismTests
{
    [Fact]
    public async Task MultiFeatureRun_PersistedBlobIsByteIdentical()
    {
        var run = await RunMultiFeatureAsync();

        Assert.Equal(ExpectedBlob, run.RawState);
    }

    [Fact]
    public async Task MultiFeatureRun_DiagnosticIdKindSequenceIsStable()
    {
        var run = await RunMultiFeatureAsync();

        Assert.NotNull(run.State);
        var sequence = run.State.Diagnostics.Select(diagnostic => $"{diagnostic.DiagnosticId}:{(int)diagnostic.Kind}").ToArray();
        Assert.Equal(ExpectedDiagnosticSequence, sequence);
    }

    private const string ExpectedBlob =
        """{"rootExecutionScopeId":"scope:root","scopes":[{"executionScopeId":"scope:root","kind":0,"parentExecutionScopeId":null,"createdByNodeId":null,"startConnectionId":null,"ownerNodeId":"node-a","loopIterationKey":null,"status":0,"metadata":{}},{"executionScopeId":"scope:12","kind":3,"parentExecutionScopeId":"scope:root","createdByNodeId":"node-b","startConnectionId":"node-b:again->node-a","ownerNodeId":"node-a","loopIterationKey":"node-a:1","status":0,"metadata":{}}],"executionPaths":[{"executionPathId":"path:root","parentExecutionPathId":null,"executionScopeId":"scope:root","currentNodeId":"node-a","incomingConnectionId":null,"schedulingActivityExecutionId":null,"status":2,"iterationKey":null,"lastOutcomeNames":["Done"]},{"executionPathId":"path:99","parentExecutionPathId":null,"executionScopeId":"scope:12","currentNodeId":"node-f","incomingConnectionId":"node-e:Done->node-f","schedulingActivityExecutionId":"actexec-e","status":0,"iterationKey":"node-a:1","lastOutcomeNames":[]}],"arrivals":[],"activeChildren":[{"childActivityExecutionId":null,"nodeId":"node-f","executionPathId":"path:99","executionScopeId":"scope:12","schedulingCause":"join"}],"diagnostics":[{"diagnosticId":"diag:8","kind":0,"nodeId":"node-b","connectionId":"node-a:Done->node-b","executionPathId":"path:7","executionScopeId":"scope:root","message":"Flowchart scheduled node 'node-b'.","details":{}},{"diagnosticId":"diag:13","kind":4,"nodeId":"node-a","connectionId":"node-b:again->node-a","executionPathId":"path:7","executionScopeId":"scope:12","message":"Flowchart created loop iteration scope 'scope:12' for loopback to 'node-a'.","details":{}},{"diagnosticId":"diag:19","kind":0,"nodeId":"node-a","connectionId":"node-b:again->node-a","executionPathId":"path:18","executionScopeId":"scope:12","message":"Flowchart scheduled node 'node-a'.","details":{}},{"diagnosticId":"diag:23","kind":3,"nodeId":"node-c","connectionId":"node-b:done->node-c","executionPathId":"path:21","executionScopeId":"scope:root","message":"Flowchart marked connection 'node-b:done->node-c' dead because node 'node-b' completed without taking it.","details":{}},{"diagnosticId":"diag:26","kind":3,"nodeId":"node-c","connectionId":null,"executionPathId":null,"executionScopeId":"scope:root","message":"Flowchart did not schedule node 'node-c': all 1 inbound arrival(s) were dead, so the deadness carries on to its successors.","details":{}},{"diagnosticId":"diag:29","kind":3,"nodeId":"node-d","connectionId":"node-c:Done->node-d","executionPathId":"path:27","executionScopeId":"scope:root","message":"Flowchart marked connection 'node-c:Done->node-d' dead because node 'node-c' completed without taking it.","details":{}},{"diagnosticId":"diag:32","kind":3,"nodeId":"node-d","connectionId":null,"executionPathId":null,"executionScopeId":"scope:root","message":"Flowchart did not schedule node 'node-d': all 1 inbound arrival(s) were dead, so the deadness carries on to its successors.","details":{}},{"diagnosticId":"diag:35","kind":3,"nodeId":"node-f","connectionId":"node-d:Done->node-f","executionPathId":"path:33","executionScopeId":"scope:root","message":"Flowchart marked connection 'node-d:Done->node-f' dead because node 'node-d' completed without taking it.","details":{}},{"diagnosticId":"diag:38","kind":3,"nodeId":"node-e","connectionId":"node-c:Done->node-e","executionPathId":"path:36","executionScopeId":"scope:root","message":"Flowchart marked connection 'node-c:Done->node-e' dead because node 'node-c' completed without taking it.","details":{}},{"diagnosticId":"diag:41","kind":3,"nodeId":"node-e","connectionId":null,"executionPathId":null,"executionScopeId":"scope:root","message":"Flowchart did not schedule node 'node-e': all 1 inbound arrival(s) were dead, so the deadness carries on to its successors.","details":{}},{"diagnosticId":"diag:44","kind":3,"nodeId":"node-f","connectionId":"node-e:Done->node-f","executionPathId":"path:42","executionScopeId":"scope:root","message":"Flowchart marked connection 'node-e:Done->node-f' dead because node 'node-e' completed without taking it.","details":{}},{"diagnosticId":"diag:49","kind":3,"nodeId":"node-f","connectionId":null,"executionPathId":null,"executionScopeId":"scope:root","message":"Flowchart did not schedule node 'node-f': all 2 inbound arrival(s) were dead, so the deadness carries on to its successors.","details":{}},{"diagnosticId":"diag:57","kind":0,"nodeId":"node-b","connectionId":"node-a:Done->node-b","executionPathId":"path:56","executionScopeId":"scope:12","message":"Flowchart scheduled node 'node-b'.","details":{}},{"diagnosticId":"diag:66","kind":0,"nodeId":"node-c","connectionId":"node-b:done->node-c","executionPathId":"path:65","executionScopeId":"scope:12","message":"Flowchart scheduled node 'node-c'.","details":{}},{"diagnosticId":"diag:68","kind":3,"nodeId":"node-a","connectionId":"node-b:again->node-a","executionPathId":null,"executionScopeId":"scope:12","message":"Flowchart absorbed the dead path over loop-closing connection 'node-b:again->node-a': a dead path never crosses into the next iteration.","details":{}},{"diagnosticId":"diag:76","kind":0,"nodeId":"node-d","connectionId":"node-c:Done->node-d","executionPathId":"path:75","executionScopeId":"scope:12","message":"Flowchart scheduled node 'node-d'.","details":{}},{"diagnosticId":"diag:83","kind":0,"nodeId":"node-e","connectionId":"node-c:Done->node-e","executionPathId":"path:82","executionScopeId":"scope:12","message":"Flowchart scheduled node 'node-e'.","details":{}},{"diagnosticId":"diag:90","kind":1,"nodeId":"node-f","connectionId":"node-d:Done->node-f","executionPathId":"path:87","executionScopeId":"scope:12","message":"Flowchart path 'path:87' is waiting at implicit join 'node-f'.","details":{}},{"diagnosticId":"diag:100","kind":2,"nodeId":"node-f","connectionId":"node-e:Done->node-f","executionPathId":"path:99","executionScopeId":"scope:12","message":"Implicit join 'node-f' fired after 2 active arrival(s).","details":{}}],"sequence":102,"loopIterationCounters":{"node-a":1}}""";

    private static readonly string[] ExpectedDiagnosticSequence =
    [
    "diag:8:0", "diag:13:4", "diag:19:0", "diag:23:3", "diag:26:3", "diag:29:3", "diag:32:3", "diag:35:3",
    "diag:38:3", "diag:41:3", "diag:44:3", "diag:49:3", "diag:57:0", "diag:66:0", "diag:68:3", "diag:76:0",
    "diag:83:0", "diag:90:1", "diag:100:2"
    ];

    private static async Task<(string RawState, FlowchartExecutionState? State)> RunMultiFeatureAsync()
    {
        var loop = new ScriptedPolicy("determinism/loop", "node-a", "node-c");
        await using var fixture = await FlowchartRuntimeFixture.CreateAsync(
            [
                "actexec-flowchart",
                "actexec-a1", "actexec-b1",
                "actexec-a2", "actexec-b2",
                "actexec-c", "actexec-d", "actexec-e", "actexec-f"
            ],
            services => services.AddSingleton<IFlowchartPolicy>(loop));

        await fixture.ExecuteAsync(fixture.NewExecutable(
            children:
            [
                fixture.NewProbeNode("node-a"),
                fixture.NewProbeNode("node-b"),
                fixture.NewProbeNode("node-c"),
                fixture.NewProbeNode("node-d"),
                fixture.NewProbeNode("node-e"),
                fixture.NewProbeNode("node-f")
            ],
            connections:
            [
                fixture.NewConnection("node-a", "node-b"),
                fixture.NewConnection("node-b", "node-a", "again"),
                fixture.NewConnection("node-b", "node-c", "done"),
                fixture.NewConnection("node-c", "node-d"),
                fixture.NewConnection("node-c", "node-e"),
                fixture.NewConnection("node-d", "node-f"),
                fixture.NewConnection("node-e", "node-f")
            ],
            startNodeId: "node-a",
            nodeMetadata: new Dictionary<string, FlowchartNodeMetadata> { ["node-b"] = new(loop.PolicyKind) }));

        var raw = await fixture.GetRawFlowchartStateAsync();
        return (raw, await fixture.GetFlowchartStateAsync());
    }
}
