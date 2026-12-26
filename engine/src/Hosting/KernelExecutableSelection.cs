using System.Text.Json;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Engine.Serving;
using Elsa.Workflows.Engine.Model;
using Elsa.Workflows.Engine.Model.WorkflowActors;

namespace Elsa.Workflows.Engine.Hosting;

internal sealed record KernelExecutableSelection(string Workflow, string Definition, WorkflowExecutableIdentity Executable,
    WorkflowPublishedStart? PublishedStart, WorkflowTestStart? TestStart)
{
    internal static bool IsDetachedWork(string type, string typeData)
    {
        try
        {
            return WorkflowActor.DescribeStart(type, typeData) is
            {
                Model: DetachedRegisteredWork.ModelKey, Workflow: DetachedRegisteredWork.ModelKey,
                Definition: DetachedRegisteredWork.ModelKey, ExecutableSelection: null, PublishedStart: null, TestStart: null
            };
        }
        catch (JsonException)
        {
            return false;
        }
    }

    internal static KernelExecutableSelection? Read(string type, string typeData)
    {
        try
        {
            if (WorkflowActor.DescribeStart(type, typeData) is not { } start ||
                start.Model != NativeExecutionModel.ModelKey || start is { PublishedStart: not null, TestStart: not null } ||
                string.IsNullOrWhiteSpace(start.Workflow) ||
                string.IsNullOrWhiteSpace(start.Definition) || start.ExecutableSelection is null) return null;
            // The material keeps its original source fields when another logical definition publishes it.
            return NativeExecutableMapper.ReadMaterialSelection(start.ExecutableSelection, start.Workflow) is { } identity
                ? new(start.Workflow, start.Definition, identity, start.PublishedStart, start.TestStart) : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
