# Job workers outside the process

> **Approved design, with conditions.** Gate 2 granted design approval on 18 November 2026 at
> `addffea7c850063d1ebe710b07866ff1640a93cb` ([verdict](https://github.com/elsa-workflows/elsa-foundation/issues/4229#issuecomment-6990560103)). The implementation evidence is owed at K1 to K12,
> and the [gate 2 conditions](../program-goals/clean-slate-kernel.md#gate-2-conditions) stay open until it lands.
> This page answers design-now question 5. On 20 December 2026 the owner amended the scope to include
> [local and remote workflow jobs for 4.0 GA](#workflow-jobs-for-40-ga). The November design remains below as a
> historical record. The topology and protocol for GA remain open.
> See [ADR 0099](../adr/0099-clean-slate-execution-kernel.md#workflow-background-jobs-for-40-ga).

[Design-now question 5](https://github.com/elsa-workflows/elsa-foundation/blob/78ada525487368fbbedbf25f1e3fa4016330ea29/docs/reports/clean-slate-kernel/design-sketch-draft-5.md#to-answer-in-the-design-proposal-before-the-fable-review-owner-decision-12-november)
considered cross-process workers, including language-independent clients and standalone jobs. The December amendment
applies to background jobs within workflows. Standalone Elsa.Jobs, named Hangfire and Wolverine adapters,
a general queue product, and a language-independent worker SDK remain deferred.

## Terms

This table includes terms from the November candidate design alongside the current ticket terminology.

| Term | Meaning on this page |
|---|---|
| Job | Work that runs outside an actor's turn and whose result comes back as a message. It may execute more than once; its result changes state once. |
| Ticket | The engine's record of a job in flight: a message of kind `engine.job` to the instance, written in the commit of the turn that started it. Built. |
| Invocation | One accepted job request: its immutable input, policy and result route. |
| Attempt | One grant of an invocation to one worker. A retry or an expired lease starts a new attempt of the same invocation. |
| Job actor | Proposed layer 3 actor type, one per invocation that remote workers may run. It holds the invocation, its attempts and its result. A standalone job (Elsa.Jobs rebuilt on the engine) is one. |
| Queue actor | Proposed layer 3 actor type that matches waiting workers with ready jobs and counts capacity permits. |
| Worker gateway | Proposed edge adapter that serves the HTTP and gRPC protocol and turns each request into a message. |
| Attempt lease | How long an attempt stays its worker's without a heartbeat. The node lease of [ownership and fencing](ownership-and-fencing.md), which covers a process's partitions, is a different lease. |

## What is built

Every host runs background jobs, for all workflows of the cluster
([JobWorkers.cs](../../foundation/Actors/src/Actors/Durable/JobWorkers.cs)):

1. The workflow's owner saves the job with the turn that starts it, as a ticket and as a waiting row in
   `elsa_engine_worker_assignment`.
2. The host that saves the job starts it at once when it has a slot to spare: the same save gives it the job. The jobs of one pool
   that are still being saved keep no more than an equal part of the slots. Otherwise any host with a free slot takes it, unless
   the job belongs to a [worker pool](#worker-pools) that the host is not in. The database hands out the slots of a workflow, so
   its limit holds over all hosts. The host has the job for 15 seconds and renews that every 5 seconds while the job runs.
3. The workflow's current owner applies the result once, whichever host that is. An owner in the same host takes it from memory and ends the
   job in the turn that applies it. When that turn is not saved within 250 milliseconds, or the owner is another host, the job's host saves
   the result by itself. A host that dies before either leaves the job to be run again. While the owner's turn runs, the job keeps its
   place among those that the workflow may run at once.
4. If the host dies, the job goes to another host when the 15 seconds are over. A host that is
   told to stop takes no more jobs. It lets the running ones finish for a third of `ShutdownTimeoutSeconds`, 10 seconds by default,
   and then gives them back at once.

| Setting | Default | Meaning |
|---|---|---|
| `JobsPerHost` | 64 | Jobs that one host runs at once. |
| `JobsPerWorkflow` | 2 | Jobs of one workflow that run at once, over all hosts. |
| `JobAttempts` | unset | How often any job runs at most when it [reports a failure](#a-job-that-fails). 1 turns retries off. |
| `LostJobAttempts` | 10 | How many attempts of a job may be [lost with their host](#an-attempt-that-is-lost) before the job fails. With 1, an activity never gets to act on `LostAttempts`. |
| `JobPools` | `default` | The [worker pools](#worker-pools) that this host is in. |
| `Jobs` | empty | `MaxAttempts`, `FirstDelay` and `Pool` of single jobs, by job name. |

The defaults suit jobs that wait for other systems. On 4 cores shared with PostgreSQL, one host made 300 web calls of
2 seconds each in 82 seconds with 8 jobs per host, 28 with 32, 18 with 64 and 19 with 128. Jobs that only compute finish no
sooner with more jobs than cores, but running 64 at once cost no lease either.

The time limit of a background activity counts from the moment a host starts it, and starts again with a new attempt. A
run's history shows both times: the activity is scheduled when its job is saved and started when a host runs it. Until
the activity ends, the history shows the first time for both. A job that a module requests with `Wait.ForJob`
or `Effect.StartJob` can also wait in the queue for any time, and its timeout, 5 minutes by default, limits each attempt.

Code that ignores its cancellation runs on, but holds no slot: the job ends when its limit passes, its workflow is
cancelled or its lease is lost.

While the queue is full, workflows wait before they start another background activity. The queue is full when a host has
always found more work for 2 seconds and at least four jobs wait for each one that runs
([JobQueueWatch.cs](../../foundation/Actors/src/Actors/Durable/JobQueueWatch.cs)). A paused workflow looks again
after 1, 2, 4 and so on up to 30 seconds. The wait is part of its saved state, and other branches go on. A job that a
module requests with `Wait.ForJob` is not paused. Nor is a workflow with a [memory-only](../migration/elsa3-storage-drivers.md#elsa-4s-memory-only-storage)
variable, input or output: the value would start over during the pause.
Every worker pool has a queue of its own, so a full one does not hold up the activities of other pools.
The host logs a full queue. No setting turns the wait off: a high `JobsPerHost` keeps the queue from filling up.

A cancelled workflow cancels its running jobs: at once on the owner's host, within 5 seconds on another. A job may run more
than once, so its code needs the effect key below. Its result is applied once.

When a workflow cannot apply the result of a job, it is parked and its other jobs go on. Recovering the workflow drops only
that result.

### A job of a module

An activity can hand work to a background job and wait for its result. The module declares the job once, by its name and types,
and registers the code that runs it:

```csharp
public static class BillingJobs
{
    public static readonly JobType<SendInvoice, InvoiceReceipt> SendInvoice = new("acme.send-invoice");
}

internal sealed class SendInvoiceHandler(IMailer mailer) : IJobHandler<SendInvoice, InvoiceReceipt>
{
    public async ValueTask<InvoiceReceipt> RunAsync(SendInvoice arguments, JobContext context, CancellationToken cancellationToken) =>
        await mailer.SendAsync(arguments, idempotencyKey: context.EffectKey, cancellationToken);
}

services.AddJob<SendInvoice, InvoiceReceipt, SendInvoiceHandler>(BillingJobs.SendInvoice);
```

An activity starts it with `Wait.ForJob(BillingJobs.SendInvoice, arguments)`, and reads the result
when it resumes with `BillingJobs.SendInvoice.ReadResult(payload)`. With `Effect.StartJob` nothing waits for the job, and it
goes on when the workflow ends. The name is stored with every job, so a module keeps it when it renames its classes
([Jobs.cs](../../engine/src/Activities/Core/Jobs.cs)).

When a handler throws, the activity that waits for it faults with `hosted.work-failed`, and the host logs the exception. A job
whose name no host registers stays in the queue, and every host logs that name once.
The metrics show [jobs that wait for a host](../monitoring.md#what-to-watch).

An activity that must not wait longer than some time adds a second wait. The first one that ends resumes the activity. When the
time is up, the payload is empty. The job itself stays in the queue until the workflow ends, and can still run when a host comes
back. So give a job with an outside effect the same limit in its arguments:

```csharp
var sendBefore = clock.GetUtcNow().AddHours(4);
return Suspend(state, Wait.ForJob(BillingJobs.SendInvoice, new SendInvoice(orderId, sendBefore)), Wait.Until(sendBefore));

// In SendInvoiceHandler: a late job does nothing.
if (clock.GetUtcNow() >= arguments.SendBefore) return InvoiceReceipt.TooLate;
```

### A job that fails

A failed job does not run again by default: its workflow gets the failure. The module that owns the job can allow retries, for
the failures that are safe to repeat:

```csharp
services.AddJob<SendInvoice, InvoiceReceipt, SendInvoiceHandler>(BillingJobs.SendInvoice,
    new JobRetry(error => error is MailServerBusyException) { MaxAttempts = 5, FirstDelay = TimeSpan.FromSeconds(10) });
```

A background activity does the same with two declarations:

```csharp
[Background(MaxAttempts = 3, FirstRetryDelayMilliseconds = 10_000)]
public sealed class ChargeCard(IPaymentService payments) : Activity<Receipt>
{
    // ...
    return Fault("payment.busy", "The payment service is busy.", isRetryable: true);
}
```

Only a fault that the activity reports as retryable counts. An exception ends its job. A time limit that passes ends either kind of job.

A host tunes this in its settings. It can lower or raise the attempts and change the delay, but it cannot turn retries on for a
job whose module leaves them off:

```json
"JobAttempts": 5,
"Jobs": {
  "Acme.ChargeCard": { "MaxAttempts": 2, "FirstDelay": "00:01:00" },
  "acme.send-invoice": { "MaxAttempts": 1 }
}
```

The delay doubles with every attempt, up to 5 minutes or the first delay when that is longer. During the delay the job holds
no slot, and any host of its pool can run its next attempt. That attempt keeps the arguments and the effect key of the job,
and the time limit above starts again. A waiting retry counts as a waiting job for the full queue above.

Cancelling the workflow also cancels a job that waits for its next attempt. When the workflow runs on and only cancels the
activity, the job is not stopped: its attempts go on, and the result is dropped.

The host logs every retry. An attempt that is lost with its host is not a failure and does not count towards the limit
([EngineJobs.cs](../../engine/src/Hosting/EngineJobs.cs)).

### An attempt that is lost

When a host dies, or can't save a result because it loses the database, another one runs its jobs again, and an outside effect
such as an email can happen twice. An activity or a job handler can see that this may be so:

```csharp
if (context.LostAttempts > 0)
    // An earlier attempt may have sent the message. Look it up, or leave it to a person.
```

`LostAttempts` counts the attempts that started the code and ended without a result. Failures that the code reported don't count, and neither does
an operator who retries the activity: that is new work with a new effect key. Three limits:

- **It can be a false alarm.** The host may have died, or given the job back while it stopped, before the code sent anything.
  The same goes for a host that starts its own job but lost the answer to its save, or needs longer than the 15 seconds to find the code.
- **The earlier attempt may still be running.** A host that froze can wake up and send after all. Only a service that recognises
  the effect key closes that gap.
- **An inline activity gets no signal.** It runs again when its host dies before the turn is saved, so in Balanced and Ephemeral mode
  also when that happens during a later activity. An activity with an outside effect therefore belongs in the background.

A job whose code ends its host would take down one host after another. So after `LostJobAttempts` lost attempts, 10 by default, the
next host doesn't start it again: the activity faults with `job.lost`, and the host logs an error with the job and its run. A job from
`Effect.StartJob` is then dropped with only that log. Before an operator retries the activity, two things are worth checking:

- **Did the effect happen?** An earlier attempt may have sent its call before its host was gone.
- **Is this job the cause?** Other jobs that ran on the same hosts lost their attempts too. So did a long job that its hosts gave back,
  because they stopped, lost the database, or another scheduler cancelled it. For that reason a low limit does more harm than good.

### Worker pools

A host can keep workers free for some jobs, for example so that slow reports never hold up web calls. The settings give a job a
pool, and say which pools a host is in:

```json
"Jobs": { "Acme.BuildReport": { "Pool": "reports" } },
"JobPools": [ "reports" ]
```

A [workload class](../workload-classes.md) can give the jobs of its workflows a pool with `JobPool`. A job's own `Pool` goes before it.

A host runs the jobs of its own pools and no others, however much room it has. That also holds for a job that runs again, after a
failure or because its host died. Without settings, every host and every job is in the pool `default`. A host with `JobPools` is in
`default` only when it lists that name, so keep at least one host there: most jobs, and those of schedules, belong to it.

- **Give every host the same `Pool` and `JobPool` values.** The host that starts the job reads them, which is the one that owns the workflow at
  that moment. The pool is saved with the job. A change of the setting applies to new jobs.
- **A job waits while no host of its pool runs.** It uses none of its workflow's slots, so the workflow's other jobs go on.
  `JobsPerWorkflow` counts the running jobs of all pools together.
- **A host in several pools shares its workers.** `JobsPerHost` counts the jobs of all its pools together.
- **Each pool has its own full queue.** A host outside the pool cannot see whether its workers have room, so it counts the jobs that
  a free worker could start: at least four for each one that runs, and at least four times its own `JobsPerHost`.
- **A host reports a pool that stands still.** Each host whose workflows start jobs for a pool that it is not in logs a warning when
  that pool had jobs to start for a minute and none ran, and counts them in the metric `elsa.engine.jobs.stranded`.
- **Empty a pool before you rename or remove it.** Its waiting jobs keep the old name. Point the `Pool` and `JobPool` settings to the new pool
  first, and take the last host out of the old one when no job waits or runs there. No host reports a pool that its settings no longer name.
- **A pool is not a permission.** It decides where a job runs, not what it may do.

Names have 1 to 64 letters, digits, dashes and underscores, and are not case-sensitive
([JobSettings.cs](../../engine/src/Hosting/JobSettings.cs)).

### Another scheduler

A host can leave the start of its jobs to another scheduler, for example Hangfire, for its queues, dashboard or worker machines.
A module registers one `IJobDispatcher`, and the scheduler's worker calls `IJobRunner`:

```csharp
internal sealed class HangfireDispatcher(IBackgroundJobClient hangfire) : IJobDispatcher
{
    public ValueTask DispatchAsync(JobDelivery delivery, CancellationToken cancellationToken)
    {
        // JobName tells the kinds of jobs apart, for example for a display name.
        hangfire.Enqueue<IJobRunner>(delivery.Pool, runner => runner.RunAsync(delivery.Reference, CancellationToken.None));
        return ValueTask.CompletedTask;
    }
}

services.AddSingleton<IJobDispatcher, HangfireDispatcher>();
```

Elsa saves the job first, takes a slot of its workflow and then passes on a reference, without the job's arguments. A reference
starts one attempt, on any host that has the job's code and runs Elsa. From there the attempt is like any other: the host renews
its lease, watches the time limit and the cancellation, and hands in the result. So the scheduler cannot change what happens:

| When the scheduler | Elsa |
|---|---|
| repeats a job, or runs it again from its dashboard | does nothing, because the reference was used |
| loses a job, or starts it after more than 5 minutes | offers it again under a new reference |
| refuses a job, or takes more than 30 seconds to accept it | offers it again after 5 seconds |
| cancels a running job | cancels its code, and offers the job again once that code has returned |
| starts it on a host without the job's code or outside its pool | fails that call and keeps the reference usable |

A failure of the job itself never reaches the scheduler: Elsa [retries it](#a-job-that-fails) or gives it to the workflow. Turn
the scheduler's own retries on only for calls that fail. `JobsPerHost` still limits the jobs that run in one host, and a call waits
for a free slot. The jobs of schedules always run in the host that takes them, in the same slots
([JobWorkers.cs](../../foundation/Actors/src/Actors/Durable/JobWorkers.cs)).

- **The runner belongs to a shell.** The dispatcher and `IJobRunner` are services of one shell. When the scheduler lives outside it,
  or serves several shells, pass the shell's name on with the job, and take `IJobRunner` from the services of that shell.
- **The waiting jobs are the scheduler's.** Elsa counts a job that it passed on as running, so the queue here does not fill up and
  workflows do not wait. When jobs wait longer than 5 minutes in the scheduler, its queue also holds references that do nothing.

### The parts

- **Background jobs inside an instance.** `StartJob` writes a ticket (`Kinds.Job` in
  [Messages.cs](../../foundation/Actors/src/Actors/Durable/Messages.cs); `JobTicket(Model, Key, Arguments)` in
  [JobTicket.cs](../../foundation/Actors/src/Actors/Durable/JobTicket.cs)). The worker calls the actor type's
  `ExecuteJobAsync` outside the turn with a `JobContext(Instance, Key, Arguments, Creation)`
  ([WorkerJobExecution.cs](../../foundation/Actors/src/Actors/Durable/WorkerJobExecution.cs)). The outcome comes
  back as `job-finished` with a result or an error. A result is handled ahead of other messages, and a cancelled job's
  result is never applied (invariant 12). In the simulation and in test formats without waiting rows, the owner runs the
  job itself (`Worker.DriveJob`).
- **Job poison (decision 9).** Tickets are tried like messages. A ticket past the attempt threshold parks its instance
  (`Worker.cs`, the `MaxAttempts` check before `_type.Park`). The older rule, an error result with the instance going on
  (FINDINGS section 7), survives only as the mutation `Flaw.JobPoisonAsError`
  ([Flaw.cs](../../foundation/Actors/src/Actors/Partitions/Flaw.cs)), which the simulation must catch.
- **The effect key.** `EffectKey.For` in [EffectKey.cs](../../engine/tests/SampleActors/EffectKey.cs)
  (layer 3), checked by the simulation's N7 ([NATIVE.md](https://github.com/elsa-workflows/elsa-foundation/blob/28911f13c6831438b7e8bd54071bca4ead7a3fe9/prototypes/kernel-model/NATIVE.md), section 6) and
  described in [ownership and fencing](ownership-and-fencing.md#side-effects).
- **Reply addresses.** `Requests` and `IReplyTransport` in
  [Replies.cs](../../foundation/Actors/src/Actors/Durable/Replies.cs): a request waits for a reply that an
  instance emits, released by default after the commit of the turn that wrote it, up to its deadline.
- **The local lease guard** ([LEASE.md](https://github.com/elsa-workflows/elsa-foundation/blob/28911f13c6831438b7e8bd54071bca4ead7a3fe9/prototypes/kernel-model/LEASE.md)): an owner starts no new turn or job
  body after its conservative local lease deadline.
- **Still pending:** workers outside an Elsa host. The standalone Job/Queue/Reply spike and the
  mechanisms in the November candidate topology are also absent from main.

The November design used Elsa.Jobs at `a786c52f` as a reference
(`Extensions/Jobs/src/Core/JobAttempts.cs`: claim request, attempt lease, renewal, physical receipt, selected result,
attempt states). Its own store measured, on PostgreSQL 17, separate operations of 11 (admission), 14 (claim), 13
(renewal), 8 (physical start) and 14 (completion) wire round trips
([#4229 comment](https://github.com/elsa-workflows/elsa-foundation/issues/4229#issuecomment-6867483419)). They count
that store's own operations and serve as a comparison point only; they set no engine budget.

## Cooperative cancellation of recovered attempts

The current in-process worker relies on the job callback observing cancellation and exiting promptly for bounded
termination progress. A recovered attempt may need to yield to an eligible ancestor termination. Its physical execution must end
before the trial can yield. The logical job stays pending until its result or cancellation commits. The next physical
attempt gets a fresh attempt id and retains the logical effect key. Uncooperative code can hold the trial.
[Owner decisions for K2](decisions.md#owner-decisions-for-k2-acceptance-21-november)

## Where it lives

The following sections through [Standalone Jobs](#standalone-jobs) record the November candidate. They preserve
its rationale, terminology and details for reference. Its actors, gateway, attempt policy and wire records are
historical proposals. The [December requirements](#workflow-jobs-for-40-ga) leave those design choices open.

```
worker --HTTP/gRPC--> gateway --activate--> queue actor --grant--> job actor --commit--> reply --> gateway --> worker
worker --HTTP/gRPC--> gateway --renew, complete, fail--> job actor --commit--> reply --> gateway --> worker
```

| Part | Layer | Depends on |
|---|---|---|
| Worker gateway | Edge adapter: ingress plus reply | Adding a message by id (the delivery seam), reply addresses, authentication. It never sees partitions, positions or SQL. |
| Job actor and queue actor | Layer 3 actor types | The turn contract only: state, sends, timers as messages, replies, background jobs. |
| Tickets, the fenced commit, timers, polling, poison | Layer 2 | Unchanged. |

The durable path needs no new layer 2 concept. In the candidate, a job actor is placed in its queue shard's partition,
so the queue's grant reaches it in memory after the commit and both commit in the same partition's batches. The gateway
addresses a queue by its actor id (`queue/Q(tenant, name)/{shard}`, with the tenant-qualified name of
[tenancy](tenancy.md#names-one-namespace-per-tenant)) and a job by the
job id in its grant; layer 2 maps both to a partition, and the gateway treats both as opaque strings. A busy queue is
split into a fixed number of shards; the gateway spreads a worker's activates over them.

### What each actor keeps

| Actor | State |
|---|---|
| Queue shard | Capacity permits in use per job type; holds; the shard's settings. Waiting activates live in memory only. |
| Job actor | The invocation (input, or a reference to it under decision 10), policy, implementation pin, result route; its attempts (id, worker, grant token, request id, lease, deadline, outcome); the selected result. At most the policy's attempt limit of attempts. |
| Gateway | Nothing durable; open requests in memory until their reply deadline. |

The record that answers a resent request is the job actor's attempt list, so it lives as long as the invocation.

### Open limits of the candidate, to settle in the 1.x spike

Every commit rewrites an actor's whole row, so the queue shard is only cheap if its row stays small. In the candidate as
written it does not, and this page claims no bound for it:

1. **Children on the queue row.** A job actor started with `Start` is an engine child: its id lands in the queue's
   `InstanceRow.Children` ([Store.cs](../../foundation/Actors/src/Actors/Durable/Store.cs),
   `ChildRegistry` in [WorkflowInstance.cs](../../foundation/Actors/tests/Testing/SampleActors/WorkflowInstance.cs)),
   which the queue rewrites at every commit. Job actors need a start that places them in the queue's partition
   without registering them as children; the turn contract has none today.
2. **Ready jobs as held inbox rows.** Selecting matching `job.ready` messages and leaving the rest means holding them in
   memory (`Hold`, FINDINGS section 14): the owner walks the whole backlog at every turn, and one type's backlog delays
   another's. Candidates: ready jobs kept per type in separate holders, or as due timers in their job actors that offer
   themselves when a worker waits.
3. **The backlog counts against question 3's threshold.** Ready rows are due rows of the queue's virtual partition, so a
   deep queue pushes that partition over the
   [fairness page](fairness-and-backpressure.md#a-bound-on-inbox-growth)'s ingress threshold and refuses unrelated starts placed there. Candidates: give queues their own virtual partitions,
   or count job readiness apart from ordinary due depth.

## The job contract after this change

| Aspect | Today (in process, built) | Proposed (in process and remote) |
|---|---|---|
| Who owns an attempt | The partition owner, under its node lease (19 November; formerly the partition lease) | In process: unchanged. Remote: the job actor grants an attempt with its own lease and a grant token. |
| Timeouts | None in the engine; the model decides | An attempt deadline (hard), an attempt lease (renewed by heartbeat) and an optional invocation deadline. Each is a timer message in the job actor's commit, recalled when the attempt ends. In process, the deadline cancels the job's token. |
| Retries | [A job that fails](#a-job-that-fails): the module declares what is safe to retry, the host sets limits, and the job's row keeps the count and the time of the next attempt | The worker classifies a failure: retryable with an optional backoff, or terminal (Zeebe's fail-job command). The job actor keeps the count, enforces the attempt limit and applies the backoff as a due time. An expired lease or a passed deadline is a failed attempt that the job actor records itself. |
| What the code receives | Key, arguments, creation (`JobContext`) | Also the effect key, the attempt number, the attempt id, the deadline and a cancellation signal. |
| Completion | Published in memory, applied in the owner's next commit | In process: unchanged. Remote: a message from the gateway; the job actor's turn validates it and sends the result in its commit. |
| What a worker reports | Not applicable | Evidence. A stale worker's report is recorded and never replaces the selected result (an Elsa.Jobs idea the sketch keeps). |

The first grant pins the implementation (handler type, version and the worker's declared implementation identity) on
the invocation. A later attempt goes only to a worker that offers that pin, so a retry never runs on a different build.

### When a completion races its own timer

A lease or deadline timer of the job actor is its own message and fires from the owner's memory. A `Complete` arrives
from outside, by poll, behind a seen-mark commit. Left alone, a completion sent just before `LeaseUntil` would lose to
the timer and its work would run again. The rule:

- **Turn order decides.** Whichever of the completion's turn and the expiry timer's turn runs first wins. No timestamp
  from the worker or the gateway is trusted. When both are in the same turn's inbox (the same poll, or a poll and a
  timer handed over together), the job actor handles the completion first, as the engine already handles a result
  ahead of other messages.
- **The expiry timer is due a grace after `LeaseUntil`, and the deadline timer a grace after `Deadline`.** The grace
  covers the gateway's insert-to-turn delay: the poll interval plus one mark-before-run commit (proposed default: twice
  the poll interval, at most a few seconds).
- **A takeover adds the grace again.** A new owner has not yet polled the completions that arrived while the partition
  had no owner, so it defers every lease and deadline expiry to at least one grace past its take. The grant tells the worker `LeaseUntil`; the worker plans to finish or renew before it, so a
  completion sent in time normally reaches its turn before the timer.
- **A completion after the expiry turn is `Stale`.** It is recorded as evidence and changes nothing. The effect key
  lets the receiver drop the next attempt's repeat.

### Wire contract, version 1

*November candidate wire format.*

The same fields travel as JSON over HTTP and as protobuf over gRPC. Every mutating request carries an id chosen by the
worker; a resend uses the same id.

```csharp
record Activate(string RequestId, string Worker, string Queue, IReadOnlyList<HandlerSupport> Handlers,
                int MaxJobs, TimeSpan Lease, TimeSpan LongPoll);
record HandlerSupport(string Type, string Version, string Implementation);
record Grant(string JobId, string AttemptId, int Attempt, long GrantToken, string EffectKey, string Type,
             string Implementation, JsonElement Input, DateTimeOffset LeaseUntil, DateTimeOffset Deadline,
             string? TraceParent);
record Renew(string RequestId, string JobId, string AttemptId, long GrantToken);
record Complete(string RequestId, string JobId, string AttemptId, long GrantToken, JsonElement Result);
record Fail(string RequestId, string JobId, string AttemptId, long GrantToken, bool Retryable,
            TimeSpan? Backoff, string ErrorCode, string Message);
enum Disposition { Granted, Empty, Accepted, Duplicate, Stale, Refused, Unknown }
```

| Operation | What happens |
|---|---|
| Activate | The queue shard takes up to `MaxJobs` `job.ready` messages whose type, version and pin the worker supports and whose holds and capacity allow it, and sends each job actor a grant. Each job actor records its attempt, arms its lease and deadline timers and, after that commit, sends the queue a `granted` message with the grant. The queue collects them and answers the Activate once with the list, after the commit that consumed them; a job actor that refused (a cancel came first) sends `declined` instead. A built `Request` ends with its first response, so the gathering is the queue's, never the gateway's. With nothing ready, the queue keeps the request in memory until a job arrives or `LongPoll` passes (the reply deadline, decision 6). Either way the activate message itself was a row: an insert, a seen mark and the consuming commit. |
| Renew | The job actor checks attempt id, grant token and lease, extends `LeaseUntil` and returns a cancellation flag when the invocation was cancelled. An expired attempt cannot be revived. |
| Complete | The job actor checks the attempt under the rule above, selects the result, recalls its timers, sends the result along the result route and tells the queue to release the permit. |
| Fail | As Complete, then either schedules the next attempt (a `job.ready` to the queue, due after the backoff, within the attempt limit) or selects a failed result. A business error code is kept on the result, so a BPMN error boundary can match it later. |
| Late report | A Complete or Fail for an attempt that expired or was replaced is recorded as stale evidence and answered `Stale`. It changes no result and no permit. |

Every answer distinguishes granted, empty, accepted, duplicate, stale, refused and unknown. A worker whose request ends
in a broken connection resends the same request id; it never invents a new attempt id. The gateway turns a request id
into the message id `{worker}/{request id}` (decision 3). `{worker}` is the worker's authenticated principal, which
stays the same across reconnects; the gateway takes it from authentication for every request (Activate, Renew,
Complete, Fail), never from the connection or the request body, so the request records need no `Worker` field. A
resent Activate within its `keep_until` meets the duplicate id and is answered `Unknown` with no grants: the grants
of the lost answer are not replayed. They expire by their attempt lease, and the jobs are granted again, as in
Zeebe, so such jobs wait at most one attempt lease. A resent Renew, Complete or Fail gets its recorded disposition
through a read-only `job.status` message.

## The effect key the worker receives

In the November candidate, `Grant.EffectKey` names the logical effect of the invocation. It is the same on every attempt of that invocation, so a
receiver that keeps the keys it has seen drops the repeat of a call whose first attempt succeeded before its worker was
lost.

- **A job submitted by a workflow activity** carries that activity's effect key,
  `{instance origin}/{node}/{iteration path}/{attempt}` from `EffectKey.For`. The final segment is the Durable-mode
  attempt (0 or 1) of the activity. A model-level retry of the activity is a new generation in the iteration path, so it
  gets a new key; a retry of the same invocation by its job actor keeps the key.
- **A standalone job** has no node or iteration path in the owner's sense. Its key is `{job origin}/job/-/0`: the
  owner's shape with fixed parts (decision 4).
- **The attempt number and attempt id** travel separately, for logs and for receivers that want them. A worker sends
  the effect key where its receiver looks for a repeat: the `Idempotency-Key` header for HTTP, the local part of a
  `Message-ID` for email. Deduplication remains the receiver's job; no mode makes a side effect exactly once.

## How a completion re-enters the fenced commit

*November candidate completion path.*

1. The worker sends `Complete`. The gateway adds a message of kind `job.complete` to the job actor (keyed as decision 3
   says).
2. The job actor's owner reads it by poll (a wake hint makes that prompt) and marks it seen in a fenced commit, as for
   every message that arrives by poll.
3. The job actor's turn checks the attempt, selects the result, recalls the lease and deadline timers, and sends: the
   result along the result route (a `job-finished` to the waiting workflow instance, or nothing for a standalone job
   without a continuation), a permit release to its queue shard, and the reply. These writes are one commit under the
   partition fence.
4. After that commit the reply reaches the gateway, which answers `Accepted`. A stale owner's commit is refused by the
   fence and its reply is never released; the worker's resend reaches the new owner.
5. The waiting instance consumes the result in its own turn: delete and state change in one transaction, so the result
   is applied once. A cancel that the instance committed first makes the result a message to a finished wait, which is
   consumed and dropped.

No bridge, consumption proof or second store is involved: the outbox is the recipient's inbox, as for every send.

## Heartbeats

A renewal must reach the job actor's owner. If every heartbeat is a durable message, a worker pays an inbox row per
heartbeat: on PostgreSQL an outside insert alone writes about 0.5 kB of WAL, before its seen mark and consumption
([WRITES.md](https://github.com/elsa-workflows/elsa-foundation/blob/28911f13c6831438b7e8bd54071bca4ead7a3fe9/prototypes/kernel-model/WRITES.md#the-cost-run-bytes-per-commit-without-chaos), the outside-start
setup row). A thousand workers renewing every three seconds would write that 333 times a second.

The alternative delivers a renewal to the owner over the runtime's transport, as the wake signal already travels, and
keeps it in memory. The rules that keep it inside the commit contract:

- **The expiry decision stays durable.** The job actor's lease timer is a message in its commit. When it fires, the turn
  compares it with the renewed `LeaseUntil` in memory: if the lease was extended, the turn arms the next timer (one
  commit per lease period per attempt) and expires nothing.
- **A renewal is answered only by an owner within its local lease guard.** An owner past its guard starts no new work
  and answers no renewal ([LEASE.md](https://github.com/elsa-workflows/elsa-foundation/blob/28911f13c6831438b7e8bd54071bca4ead7a3fe9/prototypes/kernel-model/LEASE.md)). An extension it gave therefore ends no
  later than its node lease plus one attempt lease.
- **A takeover grants a grace.** A new owner cannot know the renewals its predecessor received, so it extends every
  attempt in flight to one attempt lease past its take. That covers every extension the predecessor could have given.
- **A lost renewal shortens a lease.** The worker learns it from its next renewal (`Stale`) and stops; another attempt
  may already run, which at-least-once allows.

A renewal travels in memory over the runtime's transport under these rules, with a durable message as the fallback when
the gateway cannot reach the owner (decision 2).

## Standalone Jobs

*November design record. Standalone jobs remain beyond the 4.0 GA workflow worker scope.*

The sketch's [mapping](https://github.com/elsa-workflows/elsa-foundation/blob/78ada525487368fbbedbf25f1e3fa4016330ea29/docs/reports/clean-slate-kernel/design-sketch-draft-5.md#standalone-jobs-elsajobs-on-the-kernel-owner-decision-12-november)
stands: one job concept, Elsa.Jobs's public API kept (`IJobClient`, `IJobHandler<TInput, TResult>`,
`JobExecutionContext`, idempotent submission, policies, schedules, holds), its own store and workflow bridge dropped. On
this contract:

- A submission is a message to the queue shard. The queue starts the job actor in its own partition (open limit 1),
  with an id derived from the tenant, the queue and the idempotency key, so a repeated submission meets the existing actor. The job actor compares
  the request digest and answers duplicate or conflict.
- A local `IJobHandler` takes grants in the job actor's own turn as a background job, with no gateway and no row per
  request. A remote worker takes them through the gateway. Both see the same attempt, effect key and result rules.
- A workflow's awaited job stays the engine's background job in the instance's partition. A workflow job meant for
  remote workers is a submission to a queue, sent in the instance's commit, with the instance as its continuation.

### A job actor's lifecycle

- **Cancel.** A workflow instance that submitted a remote job records its job id (derived from the submission) in its
  state. `CancelJob` and a terminate of the instance's tree send `job.cancel` to that job actor in the instance's
  commit. The job actor selects a cancelled result, recalls its timers, releases the permit and answers the worker's
  next renewal with the cancellation flag; a completion after that is `Stale`.
- **End.** Once its result is selected and sent, the job actor is ended. Its row stays under the retention policy of
  question 2 (the `Finished`, `Cancelled` or `Faulted` window) and is then deleted by the built delete.
- **Idempotency window.** A submission's id derives from tenant, queue and idempotency key, which makes it a caller key
  under walkthrough decision 7: a repeat is refused while the key is within its `keep_until`, and may start a fresh run
  after it. A resent worker request is recognised while its message row is kept (decision 3).

## Release 1

### November in-process design

The November release scope covered local workflow jobs. The following records the in-process design. The
[December amendment](#workflow-jobs-for-40-ga) adds GA requirements for workflow jobs.

- Background jobs inside workflows, in process, as built: the ticket, `ExecuteJobAsync`, the result applied once, job
  poison per decision 9.
- The November job context design carried an effect key, attempt information, and a deadline:
  - **the effect key**, computed by layer 3 (the workflow instance calls `EffectKey.For` when it starts the job) and
    carried by layer 2 as an opaque string on the ticket;
  - **the attempt id**, which in process layer 2 builds as `{ticket id}@{epoch}` from the epoch of the take under
    which the owner started the work. Every take increments the epoch, so a re-execution after any lost owner, in a
    trial or outside one, gets a new id. Layer 3 sees an opaque string and never parses it;
  - **the attempt number**, which in process is one plus the ticket's recorded attempts (owners lost while it was on
    trial). It is a lower bound on executions, since an owner lost outside a trial counts nothing;
  - **the deadline and the cancellation token.**
- **A restart after a Park runs the same invocation (proposed, fourth review R4-M3).** Today the ticket is the only
  durable home of a job's arguments: the model passes them to `StartJob` and keeps only the job key. Release 1's model
  also records an immutable `JobSpec` at arm (the key, the arguments and the effect key), and a recover's restart
  writes the new ticket from that spec under the next ticket generation, so it keeps the invocation's effect key and
  never reads the old ticket, which a page may have cleared to a payload-free marker or the sweep removed. A kept
  ticket of an obsolete generation is cleared and never restored, since physical entry checks no generation
  ([observability](observability.md#recover)).
- `StartJob` accepts an optional timeout. The engine writes a timer message to the instance in the same commit and
  recalls it when the result arrives; on expiry it cancels the job and gives the model a timeout result. That costs one
  timer row per job that asks for a timeout.

The in-process design used no remote protocol. The November decision to defer remote execution was superseded
for workflow background jobs on 20 December. Standalone jobs remain deferred.

### Workflow jobs for 4.0 GA

- **Bounded overlap by default.** Independent activities that are already eligible for background placement can run
  concurrently. Placement and dependency rules still apply. Sequence stays ordered and workflow state changes are
  serialized through the owner.
- **Several jobs on one workflow root.** Extend the existing engine job protocol with provider-neutral behavior.
  Track job identity, deadlines, cancellation, recovery and the accepted result independently for every job. A
  newer job settling first leaves older jobs recoverable with their original identity and deadline.
- **Host-controlled execution limit.** The host sets the limit per originating workflow instance without a second
  author opt-in. Lowering it defers new worker grants until capacity returns and leaves valid assignments intact,
  including through recovery. Queue admission and worker capacity remain separate from this execution limit.
- **Replaceable execution.** A supported public worker abstraction lets a third-party runner replace the built-in
  runner. Elsa supplies local and remote execution for workflow jobs. An eligible runner can pick up a remote
  attempt only after durable admission. Only the current workflow owner can accept a result in the fenced commit.
  A late or repeated attempt cannot settle its replacement or a sibling. Each job can have only one accepted result.
- **Attempt ownership survives workflow handover.** Each job attempt has independent ownership. A valid remote
  assignment retains its attempt identity and deadline when the workflow partition changes owner. Rebalancing or
  failover alone must not restart healthy work. Only the current workflow owner writes workflow state. It refuses
  results from expired, revoked or superseded attempts. If the acknowledgement of an accepted result is lost,
  repeating the submission must not apply the result again.
- **Implicit default pool and strict named pools.** Pool selection is host policy. Without a configured pool, an
  eligible worker participates in the default pool automatically, and untargeted work resolves there. A worker
  assigned only to a named pool cannot pick up default work. Named work stays in its selected pool even when
  capacity is available elsewhere. These rules also apply to local execution and recovery. Pool membership alone
  grants no permission. Worker authorization, tenant scope, compatible handlers and versions, capability checks,
  durable admission before remote pickup, and valid assignments through owner changes still apply.
- **Detached work starts its execution budget at worker entry.** Enqueue `Effect.StartJob` durably with no default
  queue expiration. The workflow can continue after that commit, before any worker acquisition or acknowledgement.
  Acquisition assigns an eligible worker. The execution timeout begins at actual execution start, so time between
  acquisition and entry does not use it. This supersedes arming the detached timeout in the internal worker's
  start turn before pickup. Durable ownership continues through settlement after the workflow ends. Restarts and
  retries retain the original idempotency key. The same holds for
  [`Wait.ForJob`](../adr/0101-unobtrusive-activities-on-the-kernel.md#3-a-generic-wait-and-trigger-contract).
  [Detached work ownership decision](https://github.com/elsa-workflows/elsa-foundation/issues/6782#issuecomment-7749819692)
- **Slots count valid assignments.** Reserve a slot atomically when a worker grant becomes valid. Count it once
  across every pool and node against the originating workflow instance, including detached jobs whose parents
  have finished. Unassigned queued work uses no execution slot, even if its pool is unavailable. Settlement or
  invalidation releases the slot exactly once. A healthy attempt that survives owner transfer keeps its slot.
  The grant reserves capacity before actual execution start. The detached timeout still starts at worker entry,
  and reservation does not keep the parent open.
- **Starting execution default.** The host defaults to two active worker assignments per originating workflow
  instance, with detached work included across pools and nodes. The host can override the default. Queue capacity
  and a worker's own execution capacity remain separate from this limit. Reassess the starting default before GA using the
  representative measurements below.
- **Backlog pressure.** By default, sustained overload slows the affected producer at a safe durable boundary
  before it creates more work. Once a detached enqueue commits, its workflow can continue without waiting for
  worker acknowledgement. Hosts expose queue health and keep the existing ingress and storage safeguards. There is no
  mode that only reports pressure: a high limit of jobs per host has the same effect. This policy is separate from the
  per-instance execution limit.
- **Pre-GA persistence compatibility.** Keep the existing upgrade policy. Qualify persistence changes using
  fresh disposable stores, and require incompatible readers and writers to refuse before processing, including
  after a restart. The [RC migration freeze](https://github.com/elsa-workflows/elsa-foundation/issues/2580) and
  [schema review](https://github.com/elsa-workflows/elsa-foundation/issues/6906) retain their gates.

[Decisions 1–3](https://github.com/elsa-workflows/elsa-foundation/issues/6993#issuecomment-7886915538),
[decision 4](https://github.com/elsa-workflows/elsa-foundation/issues/6993#issuecomment-7887197035),
[decision 5](https://github.com/elsa-workflows/elsa-foundation/issues/6993#issuecomment-7887326089),
[decision 6](https://github.com/elsa-workflows/elsa-foundation/issues/6993#issuecomment-7887486488),
[decision 7](https://github.com/elsa-workflows/elsa-foundation/issues/6993#issuecomment-7887823787),
[decision 8](https://github.com/elsa-workflows/elsa-foundation/issues/6993#issuecomment-7887865596),
[decision 9](https://github.com/elsa-workflows/elsa-foundation/issues/6993#issuecomment-7887988710),
[decision 10](https://github.com/elsa-workflows/elsa-foundation/issues/6993#issuecomment-7888239770) and
[decision 11](https://github.com/elsa-workflows/elsa-foundation/issues/6993#issuecomment-7888314058).

## Acceptance for 4.0 GA

1. **Overlap and dependencies.** Run a published Parallel with two gated, independent background activities. Both
   must enter before either is released. Finish them in both orders. The join waits for the outstanding branch and
   the successor runs once. An equivalent Sequence stays ordered. An independent workflow still makes progress
   while the first workflow's jobs are held.
2. **Recovery and capacity.** On SQLite and PostgreSQL, exercise stock Workbench in Balanced and Durable. Stop the
   process with both jobs outstanding, and separately after B settles while older A is still outstanding. Verify
   that settlement frees B's slot for a new grant to C. Reopen with the surviving jobs and verify their original
   identities and deadlines. Lower the host limit and verify valid assignments remain intact while further grants
   wait for capacity. Replay B's result and verify A and C stay pending without repeated execution or slot release.
   Exercise independent timeout, cancellation, retry, terminal fault and progress under saturation.
3. **Public replacement.** Run a workflow job with a third-party runner implemented against the supported public
   extension boundary. Verify durable admission, job-specific deadline and cancellation, and one accepted result
   when a completion repeats.
4. **Remote pickup with the owner fixed.** In a real two-node Elsa deployment, observe durable admission by the
   partition owner, execution by a second eligible Elsa worker, and fenced result settlement by the original owner.
   Assert the workflow partition owner and epoch stay fixed throughout.
5. **PostgreSQL owner loss.** Separately, commit B while older A is outstanding and transfer partition ownership.
   Verify the former owner cannot commit a late result, the new owner recovers A under its original effect key,
   B stays settled, and the join runs once.

6. **Healthy remote worker through owner transfer.** In a real cluster, transfer workflow partition ownership
   while the remote worker remains healthy and its attempt is in flight. Observe the same assignment, attempt
   identity and deadline after transfer and verify no restart of the callback. Verify the former owner cannot
   commit, the new owner accepts the result, and the join runs once. Drop the acknowledgement after acceptance
   and resubmit the same result. Verify the result and continuation have still been applied only once.
7. **Worker loss and redelivery.** Separately, lose the remote worker and verify redelivery with a new attempt.
   Submit a late result from the replaced attempt and verify it is refused without affecting its replacement.
   Verify refusal for expired and revoked attempts and one committed result from a valid replacement.
8. **Default pool without configuration.** In a real cluster, configure no pools and submit untargeted work.
   Verify automatic default pool participation on eligible nodes and actual pickup on another eligible node.
9. **Pool isolation and recovery.** With spare capacity on workers assigned only to a named pool, verify they
   cannot pick up default work. With spare capacity in the default pool and another named pool, verify neither
   can pick up work targeted to a different named pool. Exercise both directions through local execution and
   recovery. Lose the selected pool while the workflow owner remains able to run other work. Verify other work
   still progresses and the affected job does not run outside its pool.
10. **Detached execution budget and waiting control.** Commit a detached request and finish the originating workflow
    while its selected pool has no worker capacity. Leave it queued beyond the former five-minute budget, restart,
    and verify the original request is still eligible. Observe delayed acquisition in its selected pool and gate
    callback entry after acquisition. Verify the full execution budget starts at worker entry, and the handler receives
    the originating idempotency key. Under the same queue and restart conditions, a `Wait.ForJob` activity must
    keep waiting and get the result.
11. **Execution slots across pools and nodes.** Race two eligible grants for the last slot of the same originating
    workflow instance across different pools and nodes. Verify only one grant becomes valid. Leave work queued in
    an offline pool and confirm an eligible pool can still use available slots. Verify a detached grant counts
    after the parent finishes while the parent remains terminal. Confirm owner transfer keeps the same healthy
    grant counted once. Lose a worker and verify invalidation releases exactly one slot. Settle a grant, replay
    its settlement, and verify a single release and no oversubscription.
12. **Default, host overrides and pre-GA reassessment.** Verify the default of two, an explicit limit of one, and
    a higher override with local and remote assignments. Before GA, measure throughput, queue delay, completion
    latency and resource use on representative workloads at the default and with overrides. Reassess the default
    using those results. The current two-provider baseline refuses a second outstanding job and provides no
    measurement of the optimal limit.
    [Two-provider baseline](https://github.com/elsa-workflows/elsa-foundation/issues/6993#issuecomment-7887775385)
13. **Automatic backpressure.** Under sustained overload, verify the affected producer pauses
    at a durable boundary before adding work. Restart while paused and verify it resumes as capacity returns.
    Check that a committed detached enqueue allows the workflow to continue before worker acknowledgement.
    Exercise processing of already accepted jobs, original deadlines, independent branches, eligible pools,
    draining, result delivery and recovery. Confirm existing ingress and storage safeguards and check for lost or
    duplicate jobs.
14. **Persistence compatibility.** On fresh disposable SQLite and PostgreSQL stores, verify incompatible readers
    and writers refuse the persisted format before processing, including after these hosts restart.

## Open design questions

The public API shape, worker selection within a pool, topology, transport, protocol and storage format, rollout and
migration remain open. Pressure thresholds, aggregate worker execution capacity and unavailable-capacity policy
remain separate decisions. Hard rejection of internally generated work and custom backlog policies are deferred.

## Costs

*November candidate cost estimates.*

Reasoned from the commit shape of [ownership and fencing](ownership-and-fencing.md#why-the-check-costs-a-round-trip)
(two round trips per PostgreSQL commit with the fence in the batch); none of it is measured.

| Remote operation | Round trips before batching | Rows |
|---|---|---|
| Activate with grants | 1 insert, the poll's share, 2 for the seen mark, 2 for the queue's commit that sends the grants; 2 for the job actors' commit, which records the attempts and sends `granted` or `declined` back; 2 for the queue's second turn, which consumes those and releases the answer. Both later commits are the same partition's next flushes, shared by every job actor and queue in them | 1 request; per job 1 grant and 1 `granted` or `declined` message, all handed over in memory within the partition and written as rows |
| Activate, nothing ready | 1 insert, the poll's share, 2 for the seen mark, 2 for the consuming commit | 1 request |
| Complete or Fail | 1 insert, the poll's share, 2 for the seen mark, 2 for the job actor's commit | 1 request, the result message, the permit release |
| Renew, durable | As Complete | 1 request |
| Renew over the transport | 0 per renewal; one timer re-arm commit per lease period per attempt | 1 timer row per lease period |

The seen mark and the commits are shared by every message of the same poll and pass, so a busy queue pays them once
for many requests. An idle worker with a 30-second long poll costs one activate row and its commits per 30 seconds. The
spike the sketch asks for measures submit, claim, complete and result delivered against Elsa.Jobs's path.

## Not verified

*Open verification from the November candidate.*

- The whole remote design: no job actor, queue actor, gateway, lease or protocol exists in the prototype.
- The completion-against-timer rule and the takeover grace, against the simulation's invariants.
- That the grant reaches the job actor before any completion for it, which rests on the reply being released after the
  grant's commit and on per-target `seq` order.
- Throughput of one queue shard, and the shard count a queue needs.
- The three open limits of the candidate topology, above.

## Decisions (owner, 16–17 November 2026)

The [decision register](decisions.md#the-seven-design-now-answers-1617-november) lists the original decisions.
The [20 December amendment](#workflow-jobs-for-40-ga) supersedes decision 1's deferral of remote execution for
workflow jobs. The remaining entries record the November standalone design and its candidate mechanisms.

1. **Standalone Elsa.Jobs ships in 1.x, together with the remote worker protocol (B).** Release 1 ships workflow
   background jobs only; 1.x ships the job actor, the queue actor, local handlers and the remote protocol together. The
   open card on the first-use MySQL/SQL Server identity lookup of a standalone job
   ([#4229 comment](https://github.com/elsa-workflows/elsa-foundation/issues/4229#issuecomment-6876735446)) is settled in
   the 1.x spike. Rejected: (A) standalone Jobs in release 1; (C) after 1.x.
2. **A heartbeat reaches the job actor in memory over the runtime's transport (b),** with a durable message per renewal
   as the fallback when the gateway cannot reach the owner. Both are 1.x work. Rejected as the default: (a) a durable
   message per renewal.
3. **The gateway keys its messages `{worker}/{request id}` with a `keep_until` (a),** following the ingress rule.
   Rejected: (b) a fresh message id per request, deduplicated in actor state.
4. **A standalone job's effect key is `{job origin}/job/-/0` (a),** the owner's shape with fixed parts. Rejected: (b)
   the job actor's origin alone.
