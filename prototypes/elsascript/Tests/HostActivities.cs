using Elsa.Activities;
using Microsoft.Extensions.DependencyInjection;

// The consuming application can extend the host before its first catalog lookup.
internal static class HostActivities
{
    internal static void Add(IServiceCollection services) => services.AddActivity<Sum>()
        .AddActivity<PreviousSum>().AddActivity<NewSum>().AddActivity<External>();

    [Activity("Consumer.Sum"), Elsa.Activities.Version("1.2.0"), ActivitySideEffectProfile(SideEffectProfile.ReplaySafe)]
    public sealed class Sum : Activity<long>
    {
        [ActivityInput, Required] public long[] Values { get; set; } = [];
        [ActivityInput(DefaultValue = "7")] public int Bonus { get; set; }
        protected override ValueTask<ActivityTransition> ExecuteAsync(ActivityExecutionContext context) =>
            ValueTask.FromResult(Complete(Values.Sum() + Bonus));
    }

    [Activity("Consumer.Sum"), Elsa.Activities.Version("1.0.0"), ActivitySideEffectProfile(SideEffectProfile.ReplaySafe)]
    public sealed class PreviousSum : Activity<long>
    {
        protected override ValueTask<ActivityTransition> ExecuteAsync(ActivityExecutionContext context) =>
            ValueTask.FromResult(Complete(-1L));
    }

    [Activity("Consumer.Sum"), Elsa.Activities.Version("2.0.0"), ActivitySideEffectProfile(SideEffectProfile.ReplaySafe)]
    public sealed class NewSum : Activity<string>
    {
        protected override ValueTask<ActivityTransition> ExecuteAsync(ActivityExecutionContext context) =>
            ValueTask.FromResult(Complete("second major"));
    }

    [Activity("Consumer.External"), Elsa.Activities.Version("1.0.0")]
    public sealed class External : Activity<string>
    {
        protected override ValueTask<ActivityTransition> ExecuteAsync(ActivityExecutionContext context) =>
            throw new Exception("External operations must never be dispatched by the offline host.");
    }
}
