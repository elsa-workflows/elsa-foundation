using Elsa.Workflows.Engine.Durable;
using Xunit;

namespace Elsa.Workflows.Engine.Tests.Durable;

public sealed class JobDeadlineTests
{
    [Theory]
    [InlineData("0/job", 0L, 0L, "0/job#job-deadline:0")]
    [InlineData("0/job", 1L, 0L, "c5_0/job_1#job-deadline:0")]
    [InlineData("2/a_b", 23L, 9007199254740993L, "c5_2/a_b_23#job-deadline:9007199254740993")]
    public void Timer_ids_preserve_the_actor_creation_and_job_generation(string actor, long creation, long generation, string expected)
    {
        Assert.Equal(expected, JobDeadline.TimerId(actor, creation, generation));
    }
}
