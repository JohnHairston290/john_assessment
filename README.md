# Store Order Intake

A .NET 10 service that makes the final accept/reject decision for store orders. It replays the supplied OMS messages, keeps accepted reservations in SQLite, and publishes decision files. A small Blazor page shows the same capacity data as the read API.

## Run it

Install the [.NET 10 SDK](https://dotnet.microsoft.com/en-us/download/dotnet/10.0), then run these commands from the repository root:

```sh
dotnet restore
dotnet test
dotnet run --project src/StoreIntake -- --urls http://localhost:5080
```

Open [localhost:5080](http://localhost:5080). The default view is store 101 on November 23, 2026, matching the supplied data. The hosted worker processes the file once at startup; it does not watch the file for changes. Refresh the page if the first request arrives before replay finishes. Stop the service with Ctrl+C.

To replay and exit without starting an HTTP server:

```sh
dotnet run --project src/StoreIntake -- --replay-only
```

When using `dotnet run`, generated files are under `src/StoreIntake/output/`:

- `intake.db`: orders, accepted reservations, message deduplication, raw arrival receipts, and the outbox.
- `results.json`: one result for each arrival in the most recent replay, including the repeated `m-001`.
- `decisions/decision-*.json`: one `OrderAccepted` or `OrderRejected` event per evaluated order version. Each event includes the requested snapshot and the order that remains committed.

Restarting against the same database intentionally produces duplicate results and no extra decisions. For a fresh run without removing existing data:

```sh
dotnet run --project src/StoreIntake -- --replay-only --Intake:OutputDirectory=output/fresh
```

Other settings are `Intake:ConfigFile`, `Intake:MessagesFile`, `Intake:DatabaseFile`, and `Intake:ReplayOnStart`. They accept command-line values or environment variables such as `Intake__OutputDirectory`. Use absolute paths when running the published executable from a different directory. The two input files are copied into build and publish output.

## Read API

```http
GET /stores/101/capacity/2026-11-23
```

The response includes `capacity` (limits, source, effective base date, reason and shut-off flag), `committed`, `remaining`, and `carriers`. For this example, committed load is **3 orders / 10 items**, with **0 orders / 2 items remaining**. PARCEL's cutoff is `2026-11-23T11:00:00-05:00` locally and `2026-11-23T16:00:00+00:00` in UTC; staging is 30 minutes later.

Carrier entries include assignment and blackout flags, with both local and UTC deadlines. Their `available` field describes the carrier, not the store's capacity or whether an arbitrary new order is on time. Unknown stores return 404; invalid dates return 400, both as problem details. [requests.http](requests.http) contains examples. `/health` is a liveness check, not a replay-completion check.

## Supplied-message outcomes

These are fresh-database results, in the file's arrival order. The test in `SuppliedMessagesTests` checks every row against explicit expected outcomes.

| Arrival | Message | Order / version | Result | Explanation / reason codes |
| --- | --- | --- | --- | --- |
| 1 | m-001 | O-1001 / 1 | Accepted | Reserves 1 order and 4 items. |
| 2 | m-001 | O-1001 / 1 | Duplicate | Returns the original acceptance; adds no load or event. |
| 3 | m-003 | O-1003 / 2 | Accepted | Unseen update is a complete snapshot; reserves 5 items. |
| 4 | m-004 | O-1003 / 1 | Stale | Version 2 already evaluated; no event. |
| 5 | m-005 | O-1004 / 1 | Accepted | Store 101 now has 3 orders and 10 items on Nov 23. |
| 6 | m-006 | O-1005 / 1 | Rejected | `NO_ORDER_CAPACITY` |
| 7 | m-007 | O-1006 / 1 | Rejected | `PAST_CUTOFF`: 11:30 Detroit, after the 11:00 cutoff. |
| 8 | m-008 | O-2001 / 1 | Rejected | `NO_ORDER_CAPACITY`, `NO_ITEM_CAPACITY`, `STORE_SHUT_OFF`: ice storm takes precedence over the override. |
| 9 | m-009 | O-2002 / 1 | Accepted | 10:30 Chicago, before the 11:00 cutoff; 1 item. |
| 10 | m-010 | O-1007 / 1 | Rejected | `CARRIER_UNAVAILABLE`: PARCEL blackout on Nov 26. |
| 11 | m-011 | O-0901 / 1 | Rejected | `PAST_CUTOFF`: Oct 30 is still daylight time; 15:30Z is 11:30 locally. |
| 12 | m-012 | O-0902 / 1 | Accepted | Nov 2 is standard time; 15:30Z is 10:30 locally; 1 item. |
| 13 | m-013 | O-2003 / 1 | Rejected | `NO_ITEM_CAPACITY`: the Nov 30 schedule allows 10 items, not 12. |
| 14 | m-014 | O-1008 / 1 | Accepted | Black Friday override allows 20 items; reserves 15. |
| 15 | m-015 | O-9999 / 1 | Invalid | Unknown store `999` and nonpositive quantity. Quarantined in receipts; no decision event. |
| 16 | m-016 | O-1009 / 1 | Rejected | `NO_ORDER_CAPACITY`, `NO_ITEM_CAPACITY`: LASTMILE shares the existing 3 orders / 10 items. |

Totals: **6 accepted, 7 rejected, 1 duplicate, 1 stale, 1 invalid; 13 decision events.** Final reservations:

| Store | Ship date | Orders | Items |
| --- | --- | ---: | ---: |
| 101 | 2026-11-02 | 1 | 1 |
| 101 | 2026-11-23 | 3 | 10 |
| 101 | 2026-11-27 | 1 | 15 |
| 245 | 2026-11-25 | 1 | 1 |

## Design notes

### Assumptions and questions for the product owner

- **Whole orders only.** No partial acceptance. Updates are full snapshots, so an update can arrive before the create. Are patches or partial fulfillment expected later?
- **Versions belong to the order globally.** The highest evaluated valid version wins, including a rejected version. Older versions are recorded and ignored. Equal versions with the same snapshot are ignored; conflicting latest-version snapshots or reused message IDs are quarantined. Can OMS guarantee immutable versions and globally unique order IDs?
- **Rejected changes retain the old reservation.** An accepted update atomically replaces its previous load, including a store/date move. A rejected update leaves the old accepted order in place. Decision events include that retained snapshot so OMS can distinguish rejection of a change from rejection of a new order. Should rejection instead cancel the original reservation?
- **Invalid input is a transport/data problem.** Unknown stores, nonpositive quantities, missing fields, unsupported types and timestamps without an offset go to the receipt log with validation errors. No extra business reason code is invented. Should OMS receive a separate invalid-message event, or should operations handle a dead-letter queue?
- **Late means `sentAt > cutoff`.** Equality is allowed; staging is information for fulfillment, not another intake gate. Store-local calendar arithmetic happens before conversion to UTC. A repeated DST clock time uses the earlier instant; a nonexistent clock time fails closed as a configuration error. Missing effective schedules or weekdays resolve to zero. Should a post-acceptance shut-off withdraw existing promises? This version leaves them intact.

### Decisions and trade-offs

- One web project and one test project keep the flow easy to follow. `CapacityRules` owns business rules; `IntakeConsumer` owns the transaction; `ReplayWorker` and `OutboxPublisher` handle input/output. There is no cloud dependency at runtime.
- SQLite gives local persistence and atomicity without installing a server. An immediate write transaction takes the lock **before** reading the order version and load. The inbox, latest order, reservation and outbox then commit together. Each call uses a separate connection; concurrent callers and separate consumer instances cannot overbook. SQLite serializes writers, so this favors correctness over write throughput. [SQLite transaction behavior](https://learn.microsoft.com/en-us/dotnet/standard/data/sqlite/transactions).
- Committed load is the indexed count/sum of current reservations. There is no second counter to drift. Updates exclude their own reservation when checking the target bucket. Remaining capacity is clamped at zero; actual committed load stays visible if a later configuration reduces the limits.
- The supplied replay is sequential because the file explicitly specifies arrival order. Concurrent live calls are safe, but lock acquisition decides the winner for a contested slot. Strict business ordering would need a broker ordering contract.
- Decisions go into a transactional outbox, then to stable event-ID filenames through a same-directory rename. A crash after writing but before marking publication rewrites the same file. The worker retries file I/O failures; a one-shot replay exits unsuccessfully if publishing fails. Downstream consumers still deduplicate on `eventId`: this is not an exactly-once delivery claim. Deleting published files does not automatically recreate them.
- Configuration is loaded at startup. There is no cancellation flow, retention policy, authentication, or live configuration refresh in this local assessment. The optional page uses server-rendered Blazor and ordinary GET filters; no JavaScript framework or persistent browser circuit is needed.

### Azure target

Proposed flow: **OMS → Service Bus queue → intake worker → Azure SQL transaction/outbox → publisher → Service Bus decision topic → OMS**. The read API queries the same database.

| Choice | Why it fits | Alternative not chosen |
| --- | --- | --- |
| Service Bus queue, peek-lock delivery | Durable delivery, retries and dead-lettering fit an at-least-once order workload; settle only after the database commit. | Storage Queue would need more application work for the desired broker features. |
| Azure SQL Database | Relational transactions cover the order, both reservation buckets on a move, deduplication and outbox together. | Cosmos DB would require a more involved partition and cross-partition update design for order moves. |
| Azure Container Apps for the ASP.NET API and worker, deployed separately | The existing host model transfers directly, and API traffic and queue backlog can scale independently. | AKS adds cluster operations that this service does not need. |
| SQL outbox publisher to a Service Bus topic | A durable outbox closes the database/broker failure gap; stable event IDs let OMS discard duplicate publications. | Sending directly inside the request risks committing capacity without notifying OMS. |

For SQL, use a serializable transaction, lock the order and affected store/date rows in a consistent order, and retry deadlocks. Broker sessions alone cannot protect capacity shared across different orders. Use managed identities, keep the read API authenticated, and alert on oldest unpublished event, retry/dead-letter counts and rejection rates. Version capacity changes so a decision can be traced back to its configuration. This is a written target design, not a deployed system. References: [Service Bus](https://learn.microsoft.com/en-us/azure/service-bus-messaging/service-bus-queues-topics-subscriptions), [Container Apps](https://learn.microsoft.com/en-us/azure/container-apps/overview), [transactional outbox](https://learn.microsoft.com/en-us/azure/architecture/databases/guide/transactional-outbox-cosmos).

## Verification and AI use

The tests cover schedule precedence, all rejection dimensions, both sides of the DST change, exact cutoff boundaries, snapshot updates and moves, duplicate/stale/conflicting messages, concurrent contention and versions, rollback on an injected outbox failure, restart behavior, publication recovery, HTTP responses, and every supplied arrival.

[AI-USAGE.md](docs/AI-USAGE.md) records the assistance, source context, corrections, and verification. [VERIFICATION.md](docs/VERIFICATION.md) records the checks actually run. The repository includes the original assessment documents in `docs/` and unchanged inputs in `data/`.
