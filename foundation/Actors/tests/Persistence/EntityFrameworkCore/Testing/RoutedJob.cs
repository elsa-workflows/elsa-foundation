using Elsa.Actors.Persistence.Conformance.Jobs;
using Elsa.Actors.Persistence.EntityFrameworkCore.Commits;
using Contract = Elsa.Actors.Core;

namespace Elsa.Actors.Persistence.EntityFrameworkCore.Testing;

/// <summary>A job held between discovery and the attempt to reserve a slot.</summary>
public sealed class RoutedJob
{
    private readonly QueuedWorkerDispatch _dispatch;

    private RoutedJob(QueuedWorkerDispatch dispatch) => _dispatch = dispatch;

    public string Key => _dispatch.Queued.Job.Key;
    public string Tenant => _dispatch.Queued.Job.Tenant;
    public long Generation => _dispatch.Queued.Job.Generation;
    public string Reference => _dispatch.Binding.Reference;
    public string TypeData => _dispatch.Binding.TypeData;
    public string Model => _dispatch.Model;
    public IReadOnlyList<KeyValuePair<string, string>> Labels => _dispatch.Binding.Labels;
    public string TicketPayload => _dispatch.TicketPayload;

    public static ActorJobHost For(string tenant, params Contract.IActorType[] actors) =>
        new(CheckJobWorkers.For(tenant, actors));

    public static ActorJobHost For(string tenant, Contract.IActorType actor, Func<RoutedJob, CancellationToken, ValueTask<bool>> eligible,
        TimeSpan? workerLease = null, int jobsPerHost = 2, int jobsPerWorkflow = 2) =>
        new(CheckJobWorkers.For(tenant, actor, (dispatch, token) => eligible(new(dispatch), token), workerLease, jobsPerHost, jobsPerWorkflow));

    public async Task<bool> RefusesPayloadAsync(Func<ActorDb> open, string payload, CancellationToken token) =>
        await new EfStore(open).WorkerJobs.TryGrantDispatchedWorkerJobAsync(_dispatch with { TicketPayload = payload },
            "route-control", 2, TimeSpan.FromSeconds(3), token) is null;

    public static async Task<long[]> OccupiedSlotsAsync(Func<ActorDb> open, string tenant, CancellationToken token)
    {
        var jobs = new EfStore(open).WorkerJobs;
        var page = await jobs.ReadQueuedWorkerJobsAsync(new(tenant, JobPool.Default), 0, null, 24, token);
        return [.. page.Jobs.Select(row => row.OccupiedSlots)];
    }
}
