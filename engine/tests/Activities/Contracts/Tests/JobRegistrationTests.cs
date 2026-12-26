using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Elsa.Activities.Contracts.Tests;

public sealed class JobRegistrationTests
{
    private static readonly JobType<int, int> Double = new("tests.double");

    [Fact]
    public void Two_modules_cannot_use_one_job_name()
    {
        var services = new ServiceCollection().AddJob<int, int, DoubleHandler>(Double);

        Assert.Contains(Double.Name, Assert.Throws<InvalidOperationException>(() =>
            services.AddJob<int, int, DoubleHandler>(new JobType<int, int>(Double.Name))).Message);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(2, -1)]
    public void Retries_that_make_no_sense_are_refused(int attempts, int delaySeconds) => Assert.Throws<ArgumentException>(() =>
        new ServiceCollection().AddJob<int, int, DoubleHandler>(Double,
            new(_ => true) { MaxAttempts = attempts, FirstDelay = TimeSpan.FromSeconds(delaySeconds) }));

    private sealed class DoubleHandler : IJobHandler<int, int>
    {
        public ValueTask<int> RunAsync(int arguments, JobContext context, CancellationToken cancellationToken) => new(arguments * 2);
    }
}
