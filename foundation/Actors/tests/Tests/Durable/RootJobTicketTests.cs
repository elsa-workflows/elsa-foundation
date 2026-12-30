using Elsa.Actors.Durable;
using Elsa.Actors.Storage;
using Xunit;

namespace Elsa.Actors.Tests.Durable;

/// <summary>A background job starts with two messages that belong together: its deadline and its ticket.</summary>
public sealed class RootJobTicketTests
{
    private const string Workflow = "0/order-1";
    private const string Model = "order";

    [Fact]
    public void Jobs_start_with_a_deadline_and_a_ticket_each() =>
        Assert.True(RootJobTicket.StartsTimedJobs([.. Start("charge", 3), .. Start("ship", 4)], Workflow, Model, allowMultiple: true));

    [Fact]
    public void A_deadline_that_differs_from_its_ticket_starts_no_job()
    {
        var (deadline, ticket) = (Start("charge", 3)[0], Start("charge", 3)[1]);

        Assert.False(RootJobTicket.StartsTimedJobs([deadline with { Due = 501 }, ticket], Workflow, Model, allowMultiple: true));
        Assert.False(RootJobTicket.StartsTimedJobs([Start("ship", 4)[0], ticket], Workflow, Model, allowMultiple: true));
        Assert.False(RootJobTicket.StartsTimedJobs([ticket], Workflow, Model, allowMultiple: true));
    }

    private static Message[] Start(string key, long generation)
    {
        var job = new JobTicket(Model, key, Arguments: null, Deadline: 500, Timer: JobDeadline.TimerId(Workflow, 1, generation));
        var address = InboxKey.Ticket(Workflow, key, 1, generation);
        var ticket = (new Message(address.Id, new(Workflow), Kinds.Job, Json.Write(job), Workflow, TargetCreation: 1, SenderCreation: 1)
            { JobGeneration = generation }).WithInboxScope(address.Scope);
        return [RootJobTicket.Deadline(Workflow, job).AsEngineTicket(), ticket.AsEngineTicket()];
    }
}
