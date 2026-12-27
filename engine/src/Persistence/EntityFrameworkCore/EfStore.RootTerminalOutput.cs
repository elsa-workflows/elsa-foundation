using Elsa.Actors.Core;
using Elsa.Workflows.Engine.Contracts;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

public sealed partial class EfStore
{
    private sealed class WorkflowOutputMapper : IActorContributionMapper<WorkflowOutputProjection>
    {
        public void Map(WorkflowOutputProjection output, ActorContributionContext context, IActorRowStager rows) =>
            rows.Stage(new TerminalOutputEntity
            {
                Tenant = context.Tenant, Reference = context.Reference, Revision = context.Revision, CapturedAt = context.RecordedAt,
                Names = output.Names, Output = output.Value
            });
    }
}
