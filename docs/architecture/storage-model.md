# Storage model

> **Approved design, with conditions.** Gate 2 granted design approval on 18 November 2026 at
> `addffea7c850063d1ebe710b07866ff1640a93cb` ([verdict](https://github.com/elsa-workflows/elsa-foundation/issues/4229#issuecomment-6990560103)). The implementation evidence is owed at K1 to K12,
> and the [gate 2 conditions](../program-goals/clean-slate-kernel.md#gate-2-conditions) stay open until it lands.
> This page describes the standalone prototype's existing storage and identifies proposed additions explicitly.

The [design proposal](https://github.com/elsa-workflows/elsa-foundation/blob/78ada525487368fbbedbf25f1e3fa4016330ea29/docs/reports/clean-slate-kernel/design-sketch-draft-5.md) owns the design decisions.
The [walkthrough](https://github.com/elsa-workflows/elsa-foundation/blob/78ada525487368fbbedbf25f1e3fa4016330ea29/docs/reports/clean-slate-kernel/walkthrough.html) shows how the pieces work together.
Use the [Elsa glossary](../glossary/elsa.md) and [framework glossary](../glossary/root.md) for canonical terms;
this page is a reference for persisted records, their writers and their query paths.

The physical inventory below comes from [KernelDb and EfStore](../../essentials/src/ActorFoundation/BuiltIn/Store/EntityFrameworkCore/EfStore.cs),
[SQL engine mappings](../../essentials/src/ActorFoundation/BuiltIn/Store/EntityFrameworkCore/Engines.cs) and
[MongoStore](https://github.com/elsa-workflows/elsa-foundation/blob/28911f13c6831438b7e8bd54071bca4ead7a3fe9/prototypes/kernel-model/mongo/Kernel.Mongo/MongoStore.cs).
The [store contract](../../essentials/src/ActorFoundation/BuiltIn/Durable/Store.cs) states the operations independently of either provider.
The [in-memory store](../../essentials/src/ActorFoundation/BuiltIn/Durable/InMemoryStore.cs) is the executable reference,
not another physical schema.

## Providers

**Built in the standalone prototype:** EF Core (SQLite, PostgreSQL, SQL Server and MySQL) and MongoDB with replica-set transactions. Their physical records and current combined `IKernelStore` contract are described below; this is not product-provider acceptance.

**Log profile: planned, not designed.** The later profile would append fenced batches to a Raft-replicated partition log, keep local state and export committed records into read models. Both `IKernelStore` and ownership in `IActorRuntime` are involved. No Log provider, adapter or contract split is implemented. The [round 5 H contract paper](https://github.com/elsa-workflows/elsa-foundation/blob/78ada525487368fbbedbf25f1e3fa4016330ea29/docs/reports/clean-slate-kernel/log-profile-contract-sketch.md) proposes committed append, ownership, delivery and read-model contracts; a relational provider can implement all four.

The owner accepted recording a send atomically with sender state, with deduplicated later delivery when cross-partition transactions are unavailable. That future outbox path permits delivery lag; it does not promise exactly-once external effects. The current EF/Mongo shared-store transaction still inserts destination inbox rows atomically, as documented below. Non-owner queries, including lists and counts, belong on read models in the proposed design. The paper does not change today's tables, query paths or APIs.

**The storage contract is experimental in Elsa 4.0.** `IKernelStore`, `IEngineStore` and `ITransactionSharingEngineStore` carry `[Experimental("ELSAEXP001")]`: they are public, but may change in a minor release. A project that names them, for example to implement a store or a provider, must accept that diagnostic (`<NoWarn>$(NoWarn);ELSAEXP001</NoWarn>`). A host that only selects a store does not. Today a commit may write to several partitions at once, and a start may commit together with the Runtime store. A store that spreads partitions over several databases, or a Log provider, cannot keep those two promises, so the contract will change before it becomes stable.

## Physical records

EF Core maps nine **model tables**. Initialization also creates allocator and serialization objects described below:
SQLite has ten physical tables, MySQL eleven, PostgreSQL and SQL Server nine. MongoDB uses ten **collections**:
the extra `clocks` collection allocates order keys
for outside message insertion without writing the owner's partition document.
Capitalization below is physical: `Messages` is an EF table; `messages` is a MongoDB collection.
The EF tables are named `elsa_engine_` and a singular noun (#6906): `Partitions`, `Nodes`, `Instances`, `Subscriptions`, `Messages` and
`Journal` below are `elsa_engine_partition`, `_node`, `_actor`, `_subscription`, `_message` and `_journal`, and their column `Instance` is
`Actor`. Only the plain store that the tests use has `Events`, `Projections` and `Views`.
Column types follow each SQL provider's EF mappings; the lists below name columns, not a portable SQL DDL script.
Logical creation headers, retired high-water marks, pending-start identity and `InstanceRow.CommitTimes` are not
EF columns or MongoDB fields. Their capabilities remain in-memory only; unsupported physical writes are refused.
The timestamp boundary is detailed under [optional commit-time facts](#optional-commit-time-facts).
MongoDB `_id` is a scalar or an embedded key document as shown. Other listed fields are top-level fields.

| Purpose | EF Core table and columns | MongoDB collection and document fields |
|---|---|---|
| Partition ownership and journal allocation | `Partitions`: `Id`, `Owner`, `Epoch`, `Position`, `Died`, nullable `WindowStart`, `WindowEnd`. Key: `Id`. Node lease amendment (19 November): `LeaseUntil` moves to `Nodes`. | `partitions`: `_id` (partition), `owner`, `epoch`, `position`, `fenced` (the fence count every fenced commit increments), `died`, `clock`, `now`. |
| Outside inbox order-key allocation | No table: engine-generated `Messages.Seq`, or SQLite's allocation under its write transaction. | `clocks`: `_id` (target partition), `clock`. |
| Runtime membership and the node lease | `Nodes`: `Id` (process name, unique per process start), `SeenAt`. Key: `Id`. Node lease amendment (19 November): `LeaseUntil` added. | `nodes`: `_id` (process name), `seenAt`, `leaseUntil`. |
| Instance checkpoint | `Instances`: `Id`, `Partition`, `Model`, `Definition`, `Status`, `State`, `Jobs`, `Revision`, `Parent`, `Fault`, `History`, `Suspended`, `Children`, `StateVersion`, `CustomHandles`. Key: `Id`. | `instances`: `_id` (instance), `partition`, `model`, `definition`, `status`, `state`, `jobs`, `revision`, `parent`, `fault`, `history`, `suspended`, `children`, `stateVersion`, `customHandles`. |
| Durable inbox, including job and timer tickets | `Messages`: `Id`, `InboxScope`, `EventMatch`, `Seq`, `Partition`, `Target`, `Kind`, `Payload`, `Sender`, `Start`, `Due`, `Seen`, `Attempts`, `Trial`, `KeepUntil`, `Done`, `ReplyTo`; SQL Server/MySQL also map `IssuedWire`. Key: `(Id, InboxScope)` on PostgreSQL/SQLite, `(Id, InboxScope, IssuedWire)` on SQL Server/MySQL. | `messages`: `_id: {id: wire, scope: Int64, match?: encodedMatch}`, plus `seq`, `partition`, `target`, `kind`, `payload`, `sender`, `start`, `due`, `seen`, `attempts`, `trial`, `keepUntil`, `done`, `replyTo`. An unpaired-surrogate issued wire uses binary `id`. |
| Instance wait or start subscription | `Subscriptions`: `Key`, `Instance`, `Wait`, `Partition`, `Start`. Key: `(Key, Instance, Wait)`. | `subscriptions`: `_id: {k: key, i: instance, w: wait}`, plus `key`, `instance`, `wait`, `partition`, `start`. |
| Kept published event | `Events`: `Key`, `Id`, `Payload`, `KeepUntil`. Key: `(Key, Id)`. | `events`: `_id: {k: key, id: id}`, plus `key`, `id`, `payload`, `keepUntil`. |
| Committed history | `Journal`: `Partition`, `Position`, `Instance`, `Revision`, `Entries`. Key: `(Partition, Position)`. | `journal`: `_id: {p: partition, n: position}`, plus `partition`, `position`, `instance`, `revision`, `entries`. |
| Projector cursor | `Projections`: `Partition`, `Position`. Key: `Partition`. | `projections`: `_id` (partition), `position`. |
| Projected instance summary | `Views`: `Instance`, `Partition`, `Revision`, `Commits`. Key: `Instance`. | `views`: `_id` (instance), `partition`, `revision`, `commits`. |

### Allocators and serialization objects

Event starts receive a physical address when the store accepts their match. The retained delivery is also the
acceptance receipt: a repeat returns its original target. These objects support that operation; they are not jobs tables.

| Provider | Additional physical objects |
|---|---|
| PostgreSQL, SQLite, MySQL | None. |
| SQL Server | None. The inbox primary key is nonclustered. |

The store makes the address of a started actor in C#, from a new unique identifier. Matches with one wire ID differ in
`InboxScope`, a negative number computed from the SHA-256 of the exact match. Two inserts of one match claim the same primary key,
so the second changes nothing and reads the stored match. No lock is needed. The initializers create fresh schemas; they do not migrate an old
database's message primary key, backfill scoped identity or qualify old/new reader coexistence.
Source: [EventInsert](../../essentials/src/ActorFoundation/BuiltIn/Store/EntityFrameworkCore/EventInsert.cs) and the provider initializers.

### Inbox identity and public names

The opaque wire ID is only part of a durable inbox identity. Ordinary `AddAsync` strips any supplied origin scope;
scope zero preserves store-wide ordinary deduplication under the provider's existing text equality. Private issued
sends, job tickets, custom handles, child creators and event matches occupy separate identity domains. A public
caller cannot select an issued domain through ordinary add or post.

**Tenants (proposed, [tenancy](tenancy.md)).** The prototype has no tenant field. In the proposed design every name a
caller chooses is stored tenant-qualified, `Q(t, n)`, with `t` from the bound persistence scope: outside message and
operation ids, caller-key actor ids, the keyed-request hash and correlation keys. Store-wide scope-zero deduplication
is then deduplication within one tenant, and two tenants' equal ids never meet. Every tenant-keyed record also carries
a `tenant` column that the owner checks on load and consumption.

An event match encodes the complete stored tuple `(subscription key, event ID, instance, wait, creation)`. Under the
proposed tenancy contract the subscription key is tenant-qualified, so the tuple names the tenant, and a publish
matches only its own tenant's subscriptions. In the proposed release 1 encoding (fourth review R4-M1) the stored
match is a 64-character SHA-256 digest of the stored event's qualified key and id, and the delivery's wire id is `ev:`
and a digest of the event id, instance, creation and wait, so a delivery's key has a fixed size whatever its names;
the components travel in the delivery's payload ([observability](observability.md#resolving-a-park-a-bounded-drain)).
The publisher and catch-up paths select canonical persisted events and subscriptions using provider equality;
they do not build identity or payload from a retried caller's replacement values. SQL insertion assigns a negative
scope within the wire ID and compares exact `EventMatch` bytes. MongoDB keeps the match in its composite `_id`.
SQL row mutations also check the expected match, so a reused physical scope cannot silently mutate another tuple.

| Boundary | Representation and limit |
|---|---|
| Public actor names | Canonical spelling comes from the stored row. SQL Server/MySQL resolve equality with the database, including its configured case, accent and padding behavior; other providers use ordinal equality. A missing equivalent batch uses its first requested spelling. |
| Private issued IDs on SQL Server/MySQL | Raw big-endian UTF-16 in `IssuedWire`, with empty text `Id`; ordinary/event IDs retain native text. Declared binary limits are 900/1,020 bytes respectively; ordinary IDs retain 450 UTF-16 units on SQL Server and 255 Unicode scalar values on MySQL. This is not an unbounded-key guarantee. |
| Private issued IDs on PostgreSQL/SQLite | NUL or unpaired UTF-16 units use reversible binary/base64 encoding with a distinct scope. Representable issued IDs retain text. No ordinary caller prefix is reserved by this encoding. |
| Opaque keys in JSON | `DurableKeyJson` preserves unsupported UTF-16 units and escapes tagged property names. It applies to annotated framework keys and registries, not every application state field. |
| Event match and delivery id (proposed) | `Match` is 64 ASCII hex characters and an event delivery's `Id` 67, on every provider (128 and 134 bytes in SQL Server's UTF-16), computed from the persisted event and subscription rows. Both include the event row's publication `Incarnation`, a 16-byte random value the kernel generates on every provider before the row's insert, unique and never reused, so a later publication of the same key and event id never shares a delivery key or a `Match` with an earlier one (sixth review R6-B2, [observability](observability.md#resolving-a-park-a-bounded-drain)). Today's JSON match measured 24,787 bytes for four names at 1,024 bytes each ([observability](observability.md#resolving-a-park-a-bounded-drain)). |
| Publish ticket (proposed) | A turn's publish ticket carries the event in the delivery header's framing: a versioned, length-prefixed header (the qualified key, the generated event id, `~` and the ticket's issued id, at most `N` + 130 bytes at the origin limit (seventh review R7-M1), and the keep window) and a presence flag, then the payload bytes verbatim, with no JSON re-encoding, so the ticket is at most `C` plus the payload limit, under the row cap; its first match step inserts the event row and rewrites the ticket without the payload. An outside publish's ticket (id `pub:` and a 64-digit SHA-256 of `(Q(t, key), id, incarnation)`, 68 ASCII bytes on every provider) carries the header, with the event row's incarnation, and no payload, since the publish's own transaction writes the event row. Every publish ticket also carries the match step's subscription cursor. Today's ticket is the JSON of an `EventRow`, whose escaping measured 99,729,457 bytes for a 16,621,568-byte event of `<` (fifth review R5-M1, [observability](observability.md#resolving-a-park-a-bounded-drain)). |
| Caller-key binding (proposed) | One row per tenant and caller key, the key `Q(t, key)` in a pinned column unique under the pinned collation, holding the actor id and the reuse window. Written by a store-side insert-or-read before a keyed request is routed and never deleted, so every equivalent spelling reaches one actor ([tenancy](tenancy.md#names-one-namespace-per-tenant)). |
| Projected message metadata (proposed) | Every field a recovery page reads (full key, `Kind`, `Sender` and the fixed fields) has an admission limit checked at every ingress, giving a per-row maximum `M` = 24 KiB below the page bound `B` = 4 MiB ([observability](observability.md#resolving-a-park-a-bounded-drain)). The kernel's limit is the tighter one where a provider declares its own. Unmeasured until K4. |

Child addresses are bounded issuer identities containing destination partition, issuer partition, fenced epoch
and checked ordinal. They do not recursively concatenate their parent's address. Event starts use a provider
sequence/counter. The associated creator message handle still has the provider's own key-width limit.
See [Messages](../../essentials/src/ActorFoundation/BuiltIn/Durable/Messages.cs),
[IssuedMailKey](../../essentials/src/ActorFoundation/BuiltIn/Store/EntityFrameworkCore/IssuedMailKey.cs),
[DurableKeyJson](../../essentials/src/ActorFoundation/BuiltIn/Durable/DurableKeyJson.cs) and
[ChildIssuer](../../essentials/src/ActorFoundation/BuiltIn/Durable/ChildIssuer.cs).

### References name their partition

The reference of a run, which callers see as its id, is 64 uppercase hexadecimal digits. The first three are the run's partition, and the other 61 come from an HMAC-SHA-256 over the tenant, the actor's address and its creation, with a key that only the store holds (`elsa_engine_reference_issuer`). `FoundationRootCreator.ReferenceFor` is the only place that makes one.

The partition is in the reference so that a host can tell where a run lives without asking a store. One database does not need that: `elsa_engine_root` finds a run by its reference. A deployment that spreads partitions over several databases does, and callers keep references for as long as they like, so the format cannot change after 4.0. Callers treat a reference as opaque. A reference with other partition digits names no run, because lookups compare the whole reference.

Three digits allow 4,096 partitions, so a store refuses to be prepared with more (`EfStore.PrepareMigratedStoreAsync`). The shipped PostgreSQL store creates 1,024 by default and the SQLite store 1.

### Values and embedded shape

The two physical providers store the same opaque `State` content. MongoDB does **not** turn the execution model's
state into indexed BSON properties: `state` is a JSON **string**, as `State` is a SQL text value.
Likewise `jobs`, `children`, `customHandles`, `start` and `entries` are serialized JSON strings, not nested MongoDB arrays or documents.
The embedded MongoDB documents in the inventory are the composite `_id` keys.

| Field group | Stored meaning and shape |
|---|---|
| Instance identity | `Id` / `_id` is a string; `Partition` / `partition` is an integer routing key. `Model` and `Definition` identify the execution model and its definition. |
| Checkpoint | `State` is opaque model JSON; `StateVersion` is its integer version. `Revision` is a 64-bit optimistic concurrency value. |
| Instance lifecycle | `Status` and `History` are stored enum values; `Suspended` is Boolean. `Parent` and `Fault` are nullable strings. |
| Work in flight | `Jobs` is a nullable serialized list of job keys; opaque keys can use the framework codec. `Children` is a nullable JSON array of child instance IDs. `CustomHandles` is the nullable serialized registry of composed recallable handles; it can retain handles after remote consumption. Proposed (seventh review R7-B1): the envelope check of every commit of a live row counts `CustomHandles` at its encoded size in the projected terminal row ([observability](observability.md#every-park-operation-names-its-park), "The ending commit always fits"). Job arguments and durable job tickets live in `Messages`, not in a separate jobs table. Proposed for release 1 (fourth review R4-M3): the model also keeps each job's immutable `JobSpec` in its own `State`, so a recover's restart writes the ticket from the spec and never reads the old ticket ([observability](observability.md#recover)). |
| Subscription keep flag (proposed) | `Subscriptions.Keep` (Boolean) records that a wait asked for kept events, so a recover's catch-up can page an instance's kept-event waits after its Open by reference (fourth review R4-M2, [observability](observability.md#recover)). |
| Event matching fields (proposed) | `Messages.AcceptedAt`, a nullable 64-bit time set only on publish tickets, is the store's time at the commit that writes the ticket; the event row copies it as `Events.AcceptedAt`, and `Events.KeepUntil` is `AcceptedAt` plus the keep window; it serves nothing else. `Events.Match` stores the event's match digest, indexed, so the sweep keeps a `Done` delivery while its event row exists. `Subscriptions.RegisteredAt` is the store's time at the registering commit, written once: EF's insert keeps the first value on a repeat (`ON CONFLICT DO NOTHING`, `EfStore.cs` 686), and MongoDB, whose replace-upsert would overwrite it (`MongoStore.cs` 546), sets it with `$setOnInsert`. `Subscriptions.Incarnation` is a store-generated 16-byte id given at each insert of a subscription row, and `Events.Incarnation` a 16-byte random value the kernel generates on every provider before an event row's insert, the publication's identity (sixth review R6-B2). `CatchUpCover (Incarnation, CatchUpId, Key, P0)`, keyed by `(Incarnation, CatchUpId)`, holds one coverage entry per catch-up chain and subscription, `CatchUpId` being the chain's stable id copied to every successor meet ticket (sixth review R6-M1), with the entitlement point `P0` = max(`RegisteredAt`, `H` + 1 ms); it is inserted with the chain's first ticket, only when that ticket row is inserted and the incarnation holds no entry, so an incarnation has at most one (R6-M2), and deleted by the chain's steps or with its incarnation. `Events.Ticket` stores the full key of the event's publish ticket, the issued id for a turn's publish or the `pub:` id for an outside one, so the sweep's ticket check is one point lookup. `EventHorizon (tenant, H)` holds the greatest `KeepUntil` the sweep has deleted for the tenant, written only by the sweep and never decreasing (fifth review R5-M2, [observability](observability.md#recover)); on MongoDB the horizon document also holds the sweep cursor (sixth review R6-M3). |
| Message envelope | `Target`, `Kind` and optional `Sender` are strings. `Payload` is an optional opaque string, commonly serialized JSON. `Start` is an optional serialized `StartSpec`, including model, definition, input and execution options. |
| Message scheduling | `Seq`, `Due`, `Seen`, `Trial` and non-null `KeepUntil` are 64-bit numbers; `Attempts` is an integer and `Done` is Boolean. Stored `Due=0` means immediately due. |
| Reply address | `ReplyTo` is a nullable string carrying node, absolute deadline, request ID and an optional early-output flag. It is not a durable response receipt. |
| Journal payload | `Entries` is model history JSON. Positive `Revision` identifies a checkpoint revision; `-1` is a deletion marker; `0` can describe work dropped without an instance row. |
| MongoDB ordering state | Partition `clock` and inbox `clocks.clock` are 64-bit order-key counters. Partition `now` records the primary's milliseconds when its take or fence ran. |

Lease, due, retention and membership timestamps use epoch milliseconds. MongoDB order keys advance a clock using
`max(previous, timeInMicrosecondUnits) + sends`. The checked fence and outside add use primary time; the batch fence
uses the owner's UTC clock with its remembered-clock condition. Its `seq` must not be interpreted as a timestamp.
Nor is it an arrival watermark: a row committed later can get a lower `seq` from another clock, or from an engine
generator drawn before an earlier row became visible. The proposed recover drain therefore decides eligibility by a
row's `ReleasedBy` marker and uses `seq` only to order its pages
([observability](observability.md#resolving-a-park-a-bounded-drain)).
SQL Server/MySQL/PostgreSQL assign message sequence values through engine generation; SQLite assigns them explicitly.
A sequence value and a journal position have different allocation rules.

The [checkpoint contract](../../essentials/src/ActorFoundation/BuiltIn/Durable/Store.cs) deliberately keeps workflow
fields and durable-layer fields in one instance row. There is no separate physical record per activity or variable
in these providers. The kernel does not search inside model state.
The separate [values-by-reference witness](https://github.com/elsa-workflows/elsa-foundation/blob/28911f13c6831438b7e8bd54071bca4ead7a3fe9/prototypes/kernel-model/models/Values/VALUES.md) does not add a values table or
collection to `KernelDb` or `MongoStore`; it uses an external directory through existing jobs.
MongoDB's [document-size experiment](https://github.com/elsa-workflows/elsa-foundation/blob/28911f13c6831438b7e8bd54071bca4ead7a3fe9/prototypes/kernel-model/MONGO.md#5-findings)
records a 16 MiB document limit: the instance envelope shares that limit with its state string. This is a provider
constraint, not a chosen inline-value threshold. The proposed recovery reserve keeps every committed envelope 312 KiB below that limit, so a
recover's `ParkRecord` always fits ([observability](observability.md#recover)).

### Optional commit-time facts

The [shared commit-clock probe](https://github.com/elsa-workflows/elsa-foundation/blob/28911f13c6831438b7e8bd54071bca4ead7a3fe9/prototypes/kernel-model/models/Clock.Run/README.md) is the canonical account
of the optional API and its qualification limits. The logical
[instance row](../../essentials/src/ActorFoundation/BuiltIn/Durable/Store.cs) now has nullable `CommitTimes`, separate
from opaque `State`: a serialized map of reference strings to nullable 64-bit epoch milliseconds. New requests
carry null until stamped; retained committed facts carry their immutable timestamp. The implementation is in
[CommitClock.cs](../../essentials/src/ActorFoundation/BuiltIn/Durable/CommitClock.cs).

`IKernelStore.CommitClockAvailable` defaults to false. The in-memory prototype advertises support and stamps new
facts in the same synchronous atomic apply as the checkpoint; it returns that authoritative time in `Committed.Now`,
which the worker also uses for its cache. A provider advertising support must return that exact stamp time: the
ordinary allowance to omit store time does not apply. This is not qualification of an EF or MongoDB commit clock.
Both physical providers explicitly reject clock-bearing writes with `Failure.Definite` before codecs that would
omit the field. Their table/collection census, serializers and indexes above therefore remain unchanged.

Opt-in and requested facts travel in the ordinary owner commit. In the supporting in-memory path, retained facts
cannot be restamped or forged, and existing opt-in cannot be removed. Models can release their `turn:` facts in a
later commit; the workflow owner separately keeps `workflow:end` when an opted-in workflow persists its first
terminal checkpoint, including control and parking paths. Removing the instance removes its facts. Resolving a
reference only reads already-loaded metadata; it neither creates a fact nor adds a journal or clock query. Ordinary models retain null metadata.

This optional fact-storage contract is distinct from the `SupportsCommitWindow` guard: immutable
past timestamps do not authorize job effects or enforce an authority window at commit. Neither feature selects a
product provider profile, retention duration, key-reuse rule or default.

### Optional commit window

A guarded batch can require a closed-open database-time interval, `[from, until)`. The memory store supports it;
the bounded PostgreSQL experiment supports it only when explicitly installed with the in-batch fence.
Other physical providers refuse a requested window. Normal commits carry no window and keep their existing path.

EF maps nullable `WindowStart` and `WindowEnd` on every engine, even with enforcement disabled. A guarded PostgreSQL
fence explicitly updates them. A deferred constraint trigger checks database time as COMMIT processes that trigger;
an expired interval rolls the transaction back with the distinct `WindowExpired` outcome. The worker then resets
and rereads under a new take, rather than retrying the same time-dependent decision. The stored bounds are not
immutable commit timestamps. This experiment does not qualify portable clock facts, exactly-once external effects,
or a standalone job-actor budget. See [PgCommitWindow](../../essentials/src/ActorFoundation/BuiltIn/Store/EntityFrameworkCore/PgCommitWindow.cs).

## Record lifecycles

| Record | Creation and update | Removal or retention boundary |
|---|---|---|
| Partition | Created once for each configured virtual partition: 1,024 by default on every store (K1). A node owns a set of them, which may be scattered. A take changes owner and increments that row's epoch; every owner commit checks the fence of each partition it touches. A partition row holds no lease: its owner's node record does (node lease amendment). Journal-bearing commits advance each touched partition's position. | Release clears owner only at the matching epoch, for one row or a subset; the rest of the set is untouched. Partition rows are not swept. Partition count is fixed at store creation, and a store refuses to open at another count. |
| MongoDB inbox clock | Created at store initialization, or upserted by an outside add; increments before attempting its message insert. | Not swept. A duplicate add may advance this clock without adding another message. |
| Node | The node's heartbeat, and every take, inserts or updates its database-time `SeenAt` and `LeaseUntil` (`seenAt`, `leaseUntil`). Membership counts only heartbeats inside the supplied window; a take reads `LeaseUntil` of each owner it takes from. | The current sweep does not delete stale node rows. Expiry from the live count is not physical deletion. |
| Instance | Created with its first durable checkpoint; subsequent commits replace its opaque state and increment revision. Finish, fault and cancellation remain stored states. Suspension remains a checkpoint flag. | The workflow actor accepts delete only after the instance ends; the store deletion matches its expected revision and removes the row. There is no automatic completed-instance retirement in this schema. |
| Message | Inserted by an outside/API add or in a sender's fenced commit. Polling reads it; later commits mark it seen, put it on trial, hold it, consume it or mark it done. | Ordinary consumed messages are deleted. Handled messages with a retention window remain `Done` until sweep. Pending messages are not swept merely because their window elapsed. |
| Subscription | A turn subscribes/unsubscribes atomically with its checkpoint. A registrar separately upserts start subscriptions. Repeated subscribe/unsubscribe is idempotent. | A turn can remove a wait; forced termination or parking can remove all waits of the instance. No subscription TTL or periodic subscription sweep is configured. |
| Event | Publisher inserts `(key,id)` once. Both publisher and start registrar read the other side to close their registration race. Proposed (fifth review R5-M2): every publish, outside ones included, is first a kernel-issued publish ticket whose paged match step reads the committed subscriptions; a turn's first match step inserts the event row from its ticket, while an outside publish inserts its event row with its ticket and its match step reads that existing row; a non-keeping wait receives exactly the events whose match step reads its row; a keeping wait is entitled to the events of its keys with `KeepUntil` ≥ `P0` that its catch-up finds; a start subscription is a keeping wait whose catch-up is a kernel-issued meet ticket; a repeated idempotent subscribe keeps the row's first `RegisteredAt` ([observability](observability.md#recover)). | Kept-event lookup includes events with `KeepUntil >= now`; sweep deletes those with `KeepUntil < now`. Proposed: in batches of at most `P_page` events ordered by `KeepUntil`, each its own transaction, the sweep locks the tenant's horizon row, deletes in one statement only events whose `KeepUntil` has passed, whose publish ticket is not pending, within its window or Park-kept (a turn's dead letter does not count; a dead-lettered outside ticket holds its event row until its deduplication window ends), and that no coverage entry of their key covers with `P0` ≤ `KeepUntil`, filtered before the batch limit, and raises `H`; a registering commit takes the horizon share locks of its tenants first, in tenant-id order (on MongoDB, a write to the conflict document of each key, `eventConflict (tenant, hash of key)`, whose conflicts the owner retries); an outside publish inserts its event row by insert-or-read under provider equality with its ticket, so the event row is its receipt, and an admission after the sweep is a new publication with a new incarnation (sixth review R6-B2); the message sweep keeps a `Done` event delivery while an event row has its `Match`, which names the incarnation; on MongoDB a batch reads candidates past a persistent cursor and writes conflict documents only for the events it deletes (sixth review R6-M3). |
| Journal | A commit with non-null journal content appends at the partition's allocated positions. Full stores history entries; State stores `[]`; ordinary Minimal turns omit a journal row. | Explicit instance delete removes its positive-revision history. Deletion markers and other non-positive rows remain. No age-based journal sweep exists here. |
| Projection cursor | Initialized to zero per partition. A projector moves it with a compare-and-set against its previous position. | Not swept; advancing it is atomic with the corresponding view writes. |
| View | Projector creates or updates the instance summary from positive journal rows and removes it for a deletion marker. | Removal is projector work, so it can lag the instance delete. Views have no independent TTL. |
| Custom-handle registry | The checkpoint commit records composed recallable sends and creator handles with their private origin identity. | A successful commit can remove a locally consumed matching custom entry or a recalled extant unfinished delivery. Remote consumption does not update the sender checkpoint. Recalling an already-removed delivery can fail the required row-count check and roll back the registry update; stale entries can remain until instance deletion. No registry TTL or sweeper is configured. |
| Event-start allocator and insertion stripes | Initialization creates the fixed objects. Accepted event starts advance the provider sequence/counter. | Counters, sequences and the fixed MySQL stripe rows are not swept. The delivery's retention boundary determines its acceptance receipt's lifetime. |

### Message transition details

A poll is a plain read, not a claim that mutates the inbox. The normal durable path is:

1. **Insert.** A new message has `Seen=0`, `Trial=0`, `Attempts=0`, `Done=false`; `Due=0` unless scheduled.
   A message handed over to another instance in the same owned partition can be inserted already seen at that epoch.
2. **Observe.** Poll returns stored metadata to the owner. The owner keeps its own memory of deliveries and
   serializes the instance's turns; another poll alone does not change `Seen`.
3. **Mark.** A fenced commit sets `Seen` to the current epoch before ordinary durable delivery is allowed to run.
   A suspect selected for trial has both `Seen` and `Trial` set to that epoch.
4. **Takeover.** A successful take from another process whose node lease has expired, or whose node record is missing, increments `Attempts` on that partition's
   unfinished messages whose `Trial` equals the previous epoch. It does not increment every polled message.
   Releasing ownership, or the same process taking it again, is not that death condition, with one exception: a Worker
   retaking the partitions it stood down after its guard expired counts the death, since it lost them as an expired owner
   would.
5. **Hold or complete.** A held message stays, with `Trial` cleared when its turn commits. An ordinary consumed
   message is deleted in that commit. A handled outside command or delivery with `KeepUntil` is marked `Done`
   so a retry still encounters its message ID during the retained window.
6. **Sweep.** The current predicate is `Done && KeepUntil < databaseNow`; null windows do not qualify.
   Sweep also removes expired events. It does not remove an unfinished message, even when `KeepUntil` is in the past.

These writes are represented explicitly by `TurnCommit.Consumed`, `Done`, `Held`, and `CommitBatch.Seen` / `Trial`.
A job ticket uses this same inbox. Once the ticket creation commits, a job can run outside the transaction;
its result is applied through another turn. Cancellation consumes its ticket. The owner can execute outside work
again after recovery, so message deduplication is not an exactly-once guarantee for external effects.

`Due`, `Seen` and `Trial` control different stages: due time controls when work may run; seen epoch controls which
owner polls it; trial metadata supports poison handling. There is no separate `seen_epoch` column: the physical
field is named `Seen` in SQL and `seen` in MongoDB.

## Operations and writers

The matrix describes direct store operations. The process calling an API may also be an owner; the distinction
is which operation is authorized to write which records. An outside insert cannot update an instance checkpoint.

| Operation / caller | Reads and conditions | Writes |
|---|---|---|
| Store initialization | Existing tables/collections and partition initialization | Partitions and projection cursors; MongoDB also initializes clocks. Creates declared indexes and the provider allocator/serialization objects. Optional PostgreSQL window enforcement is installed separately by explicit opt-in. |
| Take / runtime activation | Partition free, its owner's node record missing or expired (`Nodes.LeaseUntil < now`, read in the take's transaction without a lock), or already held by this process name; a set take decides each row so, and keeps what it gets | Owner, epoch and death flag, and the taker's own node record (`SeenAt`, `LeaseUntil`); only a take from another process whose node lease has expired, or whose node record is missing, increments attempts of the previous epoch's unfinished trial messages, in the same transaction. A free-partition take or same-process retake does not, except a Worker's retake of the partitions it stood down after its guard expired, which counts the death. A retake after a reset requires this node at the held epoch. |
| Release / runtime | Matching partition epoch, per row of the released subset | Clears owner; does not record a death or delete instances. |
| Heartbeat / runtime membership and the node lease | Database time and the partitions this process owns with their epochs (a read, in the node write's statement or transaction); then, outside it, the live node count and free/expired partitions | Upserts the node's `SeenAt` and `LeaseUntil`, its only write; the Worker stands down every partition it held when it sent the heartbeat that is missing from the answer or at another epoch, and releases (or takes back) every listed partition it does not hold at that epoch and is not taking, pending partitions being taken back and never released; an answer from before a reset is discarded. The host renews only while its Workers complete passes. |
| Commit / partition owner | Expected epoch and position of every partition the batch touches (the k-row fence, its rows locked in ascending id); expected instance revision; required message affected-row counts | Checkpoints, inbox changes, outgoing inbox rows, waits and journal; each touched partition's journal allocation (and, on MongoDB, its fence count). No lease. All-or-none transaction: one stale fence rolls the whole batch back. |
| Poll / owner | The owned set's partitions, each row's unseen mark against its own partition's epoch, unfinished messages, due horizon and limit | None. One query over the set, in order-key order. Returns database time even when no messages qualify. |
| Load / owner | Requested actor IDs under provider equality | None; returns canonical names and checkpoints. A cold SQL Server/MySQL lookup combines these in its existing query; equivalent hot aliases share the cached slot. |
| Add / external API | Ordinary scope-zero message identity | Inserts one inbox row unless its ordinary ID exists; supplied private scope is stripped. MongoDB first advances its separate inbox clock. |
| AddEvent / publisher or registrar | Exact stored event/subscription match and existing receipt | Inserts a private matched delivery or returns the prior accepted target. A new event start also allocates its physical address. SQL serialization and insertion are one transaction. |
| Publish / event publisher | Event key and ID | Inserts the kept event; the publisher selects canonical persisted event/subscription matches and adds their delivery messages as separate operations. |
| Register start subscription / registrar | Subscription identity | Upserts/inserts the subscription; catch-up reads kept events and adds deliveries separately. |
| Project / projector | Journal page and cursor; cursor must still equal `from` | Moves projection cursor and writes/removes view rows in its own transaction, separate from owner commits. |
| Viewer/API reads | Projection cursor, instance views and a consistent per-instance journal tail | None. No owner commit is forced by these reads. |
| Sweep / maintenance | Database time and expiry predicates | Deletes handled expired inbox rows and expired events; no checkpoint, subscription, node, view or journal TTL cleanup. |

Clock-bearing writes add the optional metadata validation/stamping described above to the same in-memory commit;
there is no separate clock writer or transaction. EF/Mongo refuse those writes rather than silently omit the facts.
Guarded-window writes and exact inbox identities do not grant those unsupported clock/creation capabilities.

The separate checked fence runs before the data writes. The batch path includes the partition update among the writes. In the PostgreSQL trace, the subscription insert followed the fence. Both paths check the affected-row count before COMMIT.
SQL Server defaults to a checked fence; PostgreSQL, SQLite and MySQL default to the batch fence.
MongoDB supports both; its batch path uses the partition clock remembered from its own take and falls back to
checked fencing when that local knowledge is absent. A stale fence cannot authorize partial checkpoint writes.
The [engine findings](https://github.com/elsa-workflows/elsa-foundation/blob/28911f13c6831438b7e8bd54071bca4ead7a3fe9/prototypes/kernel-model/ENGINES.md) and
[MongoDB findings](https://github.com/elsa-workflows/elsa-foundation/blob/28911f13c6831438b7e8bd54071bca4ead7a3fe9/prototypes/kernel-model/MONGO.md) qualify provider behavior and failure handling.

Instance subscriptions apply in turn order: each turn's subscribes precede its unsubscribes. The normal EF batch
writes the final desired membership of each named wait once; an idempotency fallback uses tolerant statements if
a pre-existing wait or absent removal makes the tracked path fail. That fallback adds calls only on that path.
MongoDB upserts/removes the subscription documents without requiring a removed wait to have existed.

## Poll query and indexes

The poll's selection is intentionally smaller than the owner's full eligibility decision.
Its provider predicate is:

```text
partition IN (the owned set)
AND seen < the epoch of the row's own partition
AND done = false
AND due <= databaseNow + horizon
ORDER BY seq
LIMIT requested count
```

MongoDB adds `_id` to the order as a tie-breaker: `ORDER BY seq, _id`.
A set of one partition is the one-partition poll. The SQL stores write each partition's epoch into the text as a
literal, so the text changes at every take, and SQL Server caches a new ad hoc plan each time (measured in K1 slice 8;
parameters are K4's). MongoDB plans the set as a sort-merge over one index scan per partition (K1 slice 4).
Its aggregate first returns the primary's time through the partition document, then unions the qualifying messages.
SQL returns database time through a left join, including the empty-inbox result.
There is no poll predicate on `KeepUntil`, target status, suspension, job state, attempts or trial.

After the poll, the [owner loop](../../essentials/src/ActorFoundation/BuiltIn/Durable/Worker.cs) and
[workflow actor](../../essentials/tests/ActorFoundation/Legacy/Workflows/WorkflowInstance.cs) do the remaining work:

- Deliver future timers only when due, even if they entered memory inside the horizon.
- Hold suspended instances' ordinary messages while allowing their control commands through.
- Load the checkpoint by target ID; turns maintain persisted job keys and map cancellation back to durable tickets.
- Treat another epoch's seen/trial metadata as suspect work and coordinate trials before running it.
- Preserve message order, including messages waiting for their seen mark, held messages and control commands.

The store does not join `Instances` in the poll to apply these rules. Adding `Suspended` or `Jobs` to an inbox index
would not make those instance-level rules a provider-side filter.

### Declared key and index paths

Tuple order below is index column order. EF names are described by their declared columns rather than inferred
engine-generated index names. All MongoDB collections have the ordinary unique `_id` index.

| Query path | EF Core declaration | MongoDB declaration |
|---|---|---|
| Poll messages in partition order | Secondary `(Partition, Seq)`; composite inbox primary key as listed above | Named `poll`: `(partition, done, seq, _id)`; composite `_id` unique |
| Charge attempts at takeover | SQL Server/MySQL additionally declare `(Partition, Trial)` | Named `trial`: `(partition, trial)` |
| Sweep handled inbox | No additional sweep index declared | Named `sweep`: `(done, keepUntil)` |
| Sweep coverage and horizon (proposed) | `Events (tenant, KeepUntil)`; `CatchUpCover (Key, P0)`; `Events (Match)`; `EventHorizon` keyed by tenant | `events (tenant, keepUntil)`; `catchUpCover (key, p0)`; `events (match)`; `eventHorizon` keyed by tenant; `eventConflict` keyed by tenant and key hash |
| Load/update/delete one instance | Key `(Id)`; revision is a concurrency predicate, not a declared extra index | `_id`; replace/delete also matches `revision` |
| Find waits for an event key | Composite key `(Key, Instance, Wait)` begins with `Key` | Secondary `(key)` |
| Remove an instance's waits | Secondary `(Instance)` | Secondary `(instance)` |
| Find kept events by key | Composite key `(Key, Id)` | `_id: {k,id}` plus secondary `(key)` |
| Read a partition's history in position order | Composite key `(Partition, Position)` | Unique secondary `(partition, position)`; `_id: {p,n}` |
| Delete an instance's positive history | Secondary `(Partition, Instance)` | Secondary `(partition, instance)` |
| Move a projector cursor | Key `(Partition)` | `_id` (partition) |
| Read/update an instance view | Key `(Instance)` | `_id` (instance) |
| Take a partition / heartbeat a node | Keys `Partitions.Id`, `Nodes.Id` | Respective `_id` keys |

MySQL also declares `Messages.Seq` as an alternate key so its auto-increment column leads a key.
PostgreSQL and SQL Server configure sequence/identity generation; SQLite supplies the value in the store.
No additional due-time, seen-epoch, instance-suspension, job-state, event-expiry or membership-expiry index is declared.
`EventMatch` and `Done` participate in SQL concurrency predicates; that does not create secondary indexes.
Canonical event lookups join stored event/subscription keys. Exact matched insertion looks within a wire's inbox
range under serialization. The poll returns the scoped identity and match as well as the unchanged eligibility
fields; no new poll predicate selects a private domain. The dated run's retained PostgreSQL plan captured a drained
inbox: a sequential scan removed 1,106 rows by filter, with no qualifying message. That is a drained query-shape
observation, not a representative backlog plan. Loaded-workload plans and isolated wider-key cost remain unmeasured;
the [run provenance](https://github.com/elsa-workflows/elsa-foundation/blob/28911f13c6831438b7e8bd54071bca4ead7a3fe9/prototypes/kernel-model/measurements/write-cost-2026-11-14/provenance.json) identifies the retained capture.
The current EF/Mongo implementations have no index or lookup query for a stored commit-time reference.
No EF foreign-key relationships are declared between these tables. Target, parent and instance references are
application fields; a durable message may target an instance that has not been created or has already ended.
The poll indexes supply a useful ordering path; they are not covering indexes for the full message payload or every
predicate. The declaration alone does not establish a query plan or selectivity under production load.
SQL Server enables read-committed snapshot by default; its experimental `READPAST` poll is not the default because
skipping a locked earlier message can break ordering. MySQL's take uses READ COMMITTED to narrow its lock footprint.

## Invariants carried by the records

These are store requirements, not a claim that every provider, failure mode and workload is production-qualified.
The [qualification findings](https://github.com/elsa-workflows/elsa-foundation/blob/28911f13c6831438b7e8bd54071bca4ead7a3fe9/prototypes/kernel-model/FINDINGS.md) retain known gaps and measured coverage.

- **Fence:** every take advances epoch. An owner commit must match both its epoch and its believed partition position.
  The fence, checkpoint changes, consumed inputs and outgoing messages are one transaction.
- **Revision guard:** an update/delete must match the instance's expected revision. Creation is a create-only insert.
  A duplicate instance or journal key is not permission to overwrite a successor's work.
- **Journal allocation:** a batch allocates exactly as many positions as it writes non-null journal rows.
  Allocation is contiguous inside the committing batch and commits atomically with those rows. A committed position
  at or below the partition high-water mark is not awaiting a later insert; an absent positive row was explicitly deleted.
  Current journal rows need not be contiguous after deletion. Minimal commits can leave the position unchanged.
- **Message identity:** ordinary scope-zero IDs deduplicate across the store, not just within a partition. Proposed:
  outside ids are tenant-qualified at ingress, so that store-wide domain holds one tenant's ids
  ([tenancy](tenancy.md#names-one-namespace-per-tenant)).
  Private identities additionally contain origin scope and, for events, exact match. Equal wire text in different
  domains does not deduplicate. A consumed row's removal, or a handled row's eventual sweep, ends that particular
  deduplication record. The matched row is the retained event-start acceptance receipt; no permanent receipt table is supplied.
- **Event and subscription identity:** events are keyed by `(Key, Id)`; subscriptions by `(Key, Instance, Wait)`.
  Proposed: `Key` is tenant-qualified, so both keys name the tenant.
  Delivery identity retains the complete canonical match, so ambiguous derived wire text does not collapse
  different matches. Ordinary caller IDs and generated actor addresses remain different namespaces.
- **Order:** `Seq` is an order key, not a gapless commit counter. PostgreSQL sequence allocation can leave gaps;
  MongoDB can have equal order keys from its separate allocation clocks and therefore sorts by ID as well.
- **Optional clock facts:** an enabled store must commit each requested stamp atomically with its row, preserve
  retained values and attest the same timestamp to the worker. Unsupported providers must refuse clock-bearing
  writes; the ordinary checkpoint contract does not implicitly qualify this optional feature.
- **Projection:** advancing the projector cursor and changing its views is atomic and conditional on the old cursor.
  The cursor does not participate in the owner's checkpoint fence.

### Viewer read

The [viewer](../../essentials/src/ActorFoundation/BuiltIn/Durable/Viewer.cs) reads the projection cursor, the instance's
projected view, then `ReadJournalOfAsync(partition, instance, after)` for a consistent per-instance journal tail.
These are three logical store reads. A projector round can commit between them; the in-memory merge ignores
revisions already represented in the view, applies deletion markers and resets the previous run's view and count.

The tail query returns its rows from one committed snapshot. Paging across unrelated snapshots can race a deletion
and lose both history and its later marker, so providers must preserve this consistency across any cursor batches.
Snapshot and locking mechanisms, and therefore physical round trips, depend on the provider. The query reuses the
journal's partition/instance access path and adds no table, collection or owner hot-path write.

## Growth, retention and measurement limits

Logical row growth and physical write amplification are different quantities.

| Source of growth | Existing bound or cleanup | Remaining consequence |
|---|---|---|
| Checkpoints | One current row/document per instance; explicit delete | Finished instances remain until deleted. Rewriting growing state causes database version/TOAST churn even without logical row growth. |
| Ordinary inbox traffic | Consumption deletes the input | Insert/mark/delete writes and dead tuples still cost space and WAL. A pending or held backlog has no automatic age-based removal. |
| Retained input IDs | `Done` plus non-null `KeepUntil`, then sweep | Deduplication lasts while that row remains; the window is not a permanent receipt. |
| Private inbox identity and recall registry | Scoped keys/match bytes live with inbox rows; `CustomHandles` is checkpoint metadata, separate from inbox-row lifetime | Remote consumption need not prune the sender registry, and a later recall can fail when its row is absent. Stale handles can accumulate and enlarge checkpoint writes; the registry is not bounded by the current inbox. Proposed (seventh review R7-B1): the projected terminal row counts the registry, so a turn that would grow it past the envelope fails and parks, and the terminate still fits. Allocator and lock objects have separate costs. |
| Events | Kept until expiry, then sweep | Event volume and window length determine the retained set; lookup and removal are separate operations. |
| Subscriptions | Explicit unsubscribe or instance-wide removal | Waits and start subscriptions need their owning lifecycle; sweep does not age them out. |
| Journal | History level and explicit removal of positive rows on instance delete | Full/State append with history-bearing commits; deletion markers and other non-positive rows remain. No default journal-retention policy is implemented here. |
| Views and membership | View removal by projector; live membership count uses heartbeat age | Projection can lag; stale node documents/rows are not removed by current sweep. |
| Partition metadata | Fixed partition count | One ownership/cursor record per virtual partition (1,024 by default), plus MongoDB's outside-add clock per partition. Before the node lease amendment, every owned row was renewed by its owner's beat about three times per lease: on PostgreSQL about 161 MB of WAL an hour on an idle four-node cluster at 1,024 (below). Under the amendment an idle process renews one node record per heartbeat; K1b measures it. |
| Optional commit facts, in-memory prototype only | Retained in the logical instance row; model-owned references can be released in a later commit | Unreleased captures grow the metadata map. The workflow-owned terminal fact remains until instance removal. No EF/Mongo column, TTL or measured WAL cost follows from this probe. |

The [PostgreSQL write-volume measurement](https://github.com/elsa-workflows/elsa-foundation/blob/28911f13c6831438b7e8bd54071bca4ead7a3fe9/prototypes/kernel-model/WRITES.md) supplies the following historical observations,
not provider-independent capacity promises. It predates the scoped inbox keys, exact match, allocator objects and
custom-handle registry described above; it does not measure that newer physical shape.
The measurement used PostgreSQL 17.11, a checked fence, three nodes and
two kernel partitions for the stress runs, with outside traffic and killed sessions included as documented there.

| Measured workload | WAL per landed instance commit |
|---|---:|
| Small state, Full history: 1,000 starts on the owner | 708 B |
| Small state, Full history: ten durable no-op commits | 912 B |
| Small state, Full history: 1,000 starts arriving by poll, including outside inserts | About 2,339 B |
| Small state, Full history under chaos, two runs | 2,125–2,144 B |
| Full history plus a largely incompressible 4 KiB pad, under chaos | 6,913–6,931 B |

Under that chaos workload the inbox contributed roughly 0.93–1.08 kB per landed instance commit, the journal about
0.29 kB, and checkpoints about 0.64–0.71 kB. These are costs across the whole workload, not the byte size of one row.
Aborted transactions were counted separately; their relation WAL added roughly 5.5–12% on top across the variants.
With checkpoints every 30 seconds, one small-state comparison increased relation WAL from 2,032 to 2,732 B per
landed instance commit because of full-page images. These windows mostly touched small heaps and few checkpoints;
the low-image results are a floor for deployments touching many more pages.

Autovacuum kept up at the measured rates, approximately 70 instance commits per second on the shared test machine.
The 4 KiB-pad runs still grew the checkpoint TOAST table to 36–39 MB for about 17 MB of live chunks, then reused
space after vacuum rather than returning it. Setting fill factor to 70 on both Instances and Messages helped the
burst workload; the same two-table experiment's roughly 4% improvement in the stress comparison was below the
measurement's resolution. None is a selected host default.
The 13 November report did not establish MongoDB/oplog volume, SQL Server/MySQL/SQLite write amplification, production capacity,
WAL savings from the subsequently built external-values witness, or the size/write amplification of scoped/private
inbox identity, event allocators, custom handles, guarded windows or immutable commit-time facts. The clock probe
has no qualified physical-provider mapping. Further measurements must isolate new identity domains, sequence/lock work and contention, and separate baseline
from guarded-window runs; the updated baseline below does not isolate every such cost.

The [14 November scoped-inbox measurement](https://github.com/elsa-workflows/elsa-foundation/blob/28911f13c6831438b7e8bd54071bca4ead7a3fe9/prototypes/kernel-model/WRITES.md#14-november-scoped-inbox-foundation)
uses the current provider shape at kernel source `1b101defd87ae0275f0e2c2762ee317315a881e3`, PostgreSQL 17.11 and
an in-batch fence. It runs the existing cost harness on four fresh databases: Full, State, Minimal and Full with a
4 KiB incompressible pad. Each finishes with 2,215 instances, none unfinished and no unconsumed messages.
This is a bounded cost/burst sample, separate from the earlier checked-fence chaos and checkpoint experiments.

| Current-shape Full-history case | WAL | Denominator |
|---|---:|---|
| Ten durable no-op turns on the owner | 919 B | Per landed instance commit |
| 1,000 balanced starts on the owner | 711 B | Per landed instance commit |
| 1,000 starts arriving by poll, commit window | 1,953 B | Per landed instance commit, truncated |
| Outside inserts for those polled starts | 612.256 B | Per start, separate setup window |
| Same polled starts, setup plus commits | 2,566.024 B | Per start |
| Same combined case with the 4 KiB pad | 7,104.464 B | Per start |

The 16-case matrix per variant includes child creation, event-start acceptance, projection and membership. It is
not a separate stress test of every private identity domain or allocator contention. No guarded commit window or
physical commit-time facts are enabled. WAL windows include transaction/alignment, catalog and background work;
State/Minimal windows show catalog activity, so cross-run differences do not identify a causal cost of one field,
fence or worker change. Driver command and transaction counters are retained; physical wire trips were not measured.

In the padded database, checkpoint TOAST live bytes remained 9,496,302. Dead TOAST bytes fell from 141,939 to zero
after an unforced 70-second interval, while total instance relation size remained 12,877,824 bytes. Some unpadded
relations still had dead tuples. Reclaiming tuples need not shrink files, and a wait does not guarantee vacuum.
These samples do not establish sustained vacuum capacity, production sizing, tuning defaults or steady-state bloat.
The linked report retains the complete case data, tuple observations and source/provenance limits.

The [K1 ownership costs](https://github.com/elsa-workflows/elsa-foundation/blob/28911f13c6831438b7e8bd54071bca4ead7a3fe9/prototypes/kernel-model/PARTITIONS.md#k1-costs-ownership-of-a-set-in-the-integrated-worker-slice-8-19-november)
(19 November, PostgreSQL 17.11, 1,024 virtual partitions, four nodes of 256) were measured in the integrated Worker for
scattered and contiguous sets, under the per-partition lease that the node lease amendment replaces. A set take, the
store's set release and a beat were one statement each over the set's rows (the beat and a take with deaths added one
statement in their transaction); the runtime's moves, start-up and takeover through the runtime went one row at a time. Over 120 idle seconds the per-partition beat wrote 44.7 kB of WAL a
second, 96 % of it on the partition rows (lock records 41 % of that), with 95 % HOT updates; autovacuum kept the
1,024-row table at 385 kB. These are local samples, not capacity figures.

Partitioning the PostgreSQL inbox by kernel partition was probed, not adopted: global ordinary-ID uniqueness still
conflicts with a partitioned unique key that omits the partition column. Adding that column to scoped keys would
change deduplication scope and store operations. Lazy/delta snapshots, segmented checkpoints, completed-instance retirement and durable
response receipts are not added to this provider contract by this page. Candidate retention/receipt designs require
separate approval and qualification; the current tables and sweep predicates above remain the reference.
The [PostgreSQL guidance](https://github.com/elsa-workflows/elsa-foundation/blob/28911f13c6831438b7e8bd54071bca4ead7a3fe9/prototypes/kernel-model/POSTGRES.md) (16 November) holds the partitioned-inbox fit report, the
measured-against-recommended tuning table and the case for values by reference.
