# SlaClock

Backend that calculates support-ticket SLA deadlines in business time and flags breaches.

.NET 10 minimal APIs · EF Core 10 + SQLite · Clean Architecture · xUnit v3

## Run it

```bash
dotnet tool restore                       # installs the local dotnet-ef
dotnet build
dotnet test
dotnet run --project src/SlaClock.Api     # http://localhost:5180
```

In Development the API applies migrations and seeds demo data on first start. The database is
`src/SlaClock.Api/slaclock.db`; delete it to start over. OpenAPI: `http://localhost:5180/openapi/v1.json`.
Sample requests are in `src/SlaClock.Api/SlaClock.Api.http`.

New migration after a model change:

```bash
dotnet ef migrations add <Name> --project src/SlaClock.Infrastructure --startup-project src/SlaClock.Api --output-dir Persistence/Migrations
```

## Layout

| Project | Contains | Depends on |
|---|---|---|
| `SlaClock.Domain` | Entities, SLA rules, `BusinessTimeCalculator`, domain events | nothing |
| `SlaClock.Application` | Use-case services, contracts (DTOs), repository and event abstractions, `SlaMonitor` | Domain |
| `SlaClock.Infrastructure` | EF Core/SQLite, repositories, migrations, seeding, event dispatch, background worker | Application |
| `SlaClock.Api` | Minimal API endpoints (thin: bind, call a service, map the result) | Application, Infrastructure |
| `tests/SlaClock.UnitTests` | Calculator and ticket clock tests (domain only, no database) | Domain |
| `tests/SlaClock.IntegrationTests` | Real HTTP pipeline, real migrations, temp SQLite file, `FakeTimeProvider` | Api |

## Tests

- **Unit (domain only):** business-time scenarios (outside hours, weekends, holidays, closing
  time, time zones and daylight saving, the largest allowed target) plus property checks over
  thousands of start/duration pairs (deadline − start = target, two-step addition = one-step,
  subtraction inverts addition); every status transition; pause/resume, priority change, breach
  and at-risk rules; validation of policies, customers and calendars.
- **Integration (real HTTP pipeline, real migrations, temp SQLite file, fake clock):** every
  endpoint including error responses, filtering and paging, due-soon, monitor passes and the
  events they publish, failing event handlers, optimistic concurrency, uniqueness races,
  round-trip precision of stored instants, and the demo seed.

## API

| Method | Route | Notes |
|---|---|---|
| GET/POST | `/api/sla-policies` | POST needs exactly one target per priority |
| GET/PUT | `/api/sla-policies/{id}` | |
| GET/POST | `/api/customers` | Each customer has one `slaPolicyId` |
| GET/PUT | `/api/customers/{id}` | |
| GET/PUT | `/api/calendar` | Working days, hours, time zone, holidays (PUT replaces) |
| POST | `/api/calendar/holidays` | |
| DELETE | `/api/calendar/holidays/{yyyy-MM-dd}` | |
| POST | `/api/tickets` | Calculates both deadlines |
| GET | `/api/tickets?status=&priority=&customerId=&breached=&page=&pageSize=` | Newest first; pageSize ≤ 100 |
| GET | `/api/tickets/{id}` | Includes history and allowed next statuses |
| PUT | `/api/tickets/{id}/status` | `{ "status": "InProgress" }` |
| PUT | `/api/tickets/{id}/priority` | `{ "priority": "High" }` |
| POST | `/api/tickets/{id}/first-response` | |
| GET | `/api/tickets/{id}/sla` | Live: business minutes remaining, paused, met/breached |
| GET | `/api/tickets/due-soon?withinMinutes=60` | Running clocks due within N business minutes |

Errors are RFC 9457 problem details with a stable `code`: 400 validation, 404 not found,
409 for business rule conflicts (invalid transition, already responded), concurrent updates of
the same ticket, and unique values that race past validation (two requests creating the same
policy name at once).

## SLA rules

- **Business time.** Clocks run only on working days between opening and closing time, in the
  calendar's time zone, skipping holidays. A ticket logged outside hours starts at the next opening.
  A deadline that uses up a day exactly lands on that day's closing time, not the next morning.
- **Two clocks per ticket.** First response and resolution, each with its own target from the
  customer's policy for the ticket's priority.
- **Deadline formula.** `due = created + target + business time spent paused`, measured in business
  time. Pause/resume and priority changes both recalculate from this one formula, so they compose.
- **First response.** Recording it stops the response clock (met if at or before the deadline).
  Resolving a ticket also stops the response clock if no response was recorded.
- **WaitingOnCustomer** pauses the resolution clock only. Leaving it (to InProgress or Resolved)
  pushes the resolution deadline out by the business time spent waiting.
- **Priority change** recalculates both deadlines from the original creation time using the
  ticket's policy, keeping paused time. Breach flags are re-evaluated: a deadline that moves into
  the past breaches immediately, one that moves into the future clears the breach. Not allowed
  once Resolved/Closed.
- **Statuses.** New → InProgress | WaitingOnCustomer | Resolved; InProgress → WaitingOnCustomer | Resolved;
  WaitingOnCustomer → InProgress | Resolved; Resolved → Closed. Everything else is rejected (409).
- **Monitor.** A background job runs every `SlaMonitoring:IntervalSeconds` (60). It marks running
  clocks past their deadline as breached (`TicketSlaBreachedEvent`) and raises `TicketSlaAtRiskEvent`
  once per deadline when ≤ `AtRiskThresholdMinutes` (30) business minutes remain. Paused clocks never
  breach. Breaches are also detected immediately when a clock stops late.
- **Remaining minutes** are rounded down: 59.9 left reports 59, 30 seconds late reports −1.
- **History.** One entry for creation and every status and priority change.

## Decisions to review

These were not specified; each is a small change if you want it different.

- Closing is only allowed from Resolved (no New → Closed for spam/duplicates).
- Resolving counts as the first response when none was recorded.
- A ticket keeps the policy it was created under; changing a customer's policy affects new tickets.
  Editing a policy affects new tickets and later priority changes, not existing deadlines.
- Editing the calendar does not recalculate deadlines that tickets already have.
- `isBreached` in ticket/list responses is the stored flag (set by the monitor within a minute, or on
  a state change). `/sla` always computes live.
- Demo seed timestamps are relative to "now" in business minutes, so the cases look right whenever
  you seed. The seed adds New Year's Day and Christmas Day for this year and next.

## Extension seams for later features

- **Escalations / notifications:** add `IDomainEventHandler<TicketSlaAtRiskEvent>` /
  `<TicketSlaBreachedEvent>` implementations and register them. Events are published after commit.
  For guaranteed delivery, replace the in-process dispatch in `UnitOfWork` with an outbox.
- **Reopening:** one line in `TicketStatusTransitions`, plus restarting the resolution `SlaTimer`
  (it already stores `StartedAt` separately from the ticket's creation time).
- **Per-customer calendars / time zones:** `SlaCalendarResolver.ForCustomerAsync` is the only place
  that picks a calendar. The calculator already converts between UTC and the calendar's zone. The
  monitor and due-soon query would need one horizon per calendar.
- **Agents, comments, attachments, users/roles, multi-tenancy:** nothing in the model prevents them.
  Tickets, customers and policies are separate aggregates referenced by id.

## Known limitations

- Single process: running two API instances would run two monitors. Disable `SlaMonitoring:Enabled`
  on all but one, or move to a distributed lock.
- Opening hours that cross a daylight-saving change, and overnight shifts, are not supported.
- SQLite stores instants as UTC text (a value converter); drop the converter when moving to
  SQL Server or PostgreSQL.

## License

[MIT](LICENSE)
