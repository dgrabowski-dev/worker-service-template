![Worker Service template icon](https://raw.githubusercontent.com/dgrabowski-dev/worker-service-template/main/icon.png)

# Production-ready Worker Service template

[![CI](https://github.com/dgrabowski-dev/worker-service-template/actions/workflows/ci.yml/badge.svg)](https://github.com/dgrabowski-dev/worker-service-template/actions/workflows/ci.yml)
[![NuGet](https://img.shields.io/nuget/v/WorkerServiceTemplate.ProductionReady.svg)](https://www.nuget.org/packages/WorkerServiceTemplate.ProductionReady)

`dotnet new worker` gives you a loop that logs "Worker running at…". I made this template to add everything that loop needs before it can run in production, so I don't have to rebuild it for every new worker. Each part has a test in the generated project.

```bash
dotnet new install WorkerServiceTemplate.ProductionReady
dotnet new worker-pro -n Acme.Billing.Worker            # --docker false, --concurrency 8
cd Acme.Billing.Worker && dotnet test
```

## What you get

| Concern | What the template does | Test |
|---|---|---|
| **Graceful shutdown** | On SIGTERM it stops taking work. In-flight items get `DrainTimeout` to finish; anything still running is cancelled and **handed back to the queue**, not lost. `DrainTimeout < ShutdownTimeout` is checked at startup. Docker's `stop_grace_period` and the Kubernetes `terminationGracePeriodSeconds` example are set above both. | `An_item_in_flight_at_shutdown_is_allowed_to_finish`, `…after_the_drain_timeout_is_handed_back_to_the_queue`, `No_new_items_are_taken_once_shutdown_starts` |
| **Liveness that means something** | Each processing loop reports a heartbeat, including while idle. `/health/live` fails when a loop has been silent for `StuckAfter`, which is the deadlocked worker a "process is running" check never notices. | `Liveness_fails_when_a_loop_stops_reporting` |
| **Readiness** | `/health/ready` is false while starting and **once shutdown begins**, so a draining instance is not counted as available. | `Readiness_fails_once_shutdown_has_started`, `Both_endpoints_are_healthy_on_a_running_worker` |
| **Retries and dead-lettering** | Failed attempts retry with exponential backoff, up to `MaxAttempts`. `PermanentFailureException` dead-letters at once with the reason. A fresh DI scope per attempt means a failed attempt's DbContext is never reused. | `A_transient_failure_is_retried…`, `…dead_lettered_with_the_reason`, `A_permanent_failure…`, `Each_attempt_gets_its_own_service_scope` |
| **Validated settings** | Data annotations plus cross-field rules, with `ValidateOnStart`. A typo stops the worker at startup with the setting's name, not hours later. | `Invalid_settings_stop_the_worker_at_startup` (4 cases), `The_shipped_settings_are_valid` |
| **Structured logs** | Serilog, compact JSON in production (with trace and span ids), readable text in Development, `WorkItemId` on every line. Source-generated `LoggerMessage`, so no boxing or parsing. | |
| **Traces and metrics** | OpenTelemetry: an activity per item; counters for processed, retried, dead-lettered and abandoned items; a duration histogram; runtime metrics. Exported over OTLP when `OTEL_EXPORTER_OTLP_ENDPOINT` is set. `docker compose up` includes the Aspire dashboard to see them. | |
| **Container** | Multi-stage build onto the chiseled ASP.NET image: no shell, non-root. | |

## How a work item flows

```mermaid
sequenceDiagram
    participant Q as IWorkSource
    participant L as Processing loop (×MaxConcurrency)
    participant H as IWorkItemHandler (new scope per attempt)
    L->>Q: ReceiveAsync(stoppingToken)
    Q-->>L: item
    loop up to MaxAttempts
        L->>H: HandleAsync(item, drainToken)
        alt success
            L->>Q: CompleteAsync
        else transient failure
            L->>L: wait RetryBaseDelay × 2^(attempt-1)
        else PermanentFailureException or last attempt
            L->>Q: DeadLetterAsync(reason)
        else cancelled at shutdown
            L->>Q: AbandonAsync (redelivered elsewhere)
        end
    end
```

Two tokens make shutdown graceful. `stoppingToken` stops the loops from **receiving**. `drainToken`, cancelled `DrainTimeout` after shutdown starts, stops **handling**. I split them so a worker stops picking up new items straight away but still gets time to finish the ones it has.

## This repository

```
templates/worker/        the template: a complete solution that builds and tests as it is
WorkerServiceTemplate.csproj   packs it: dotnet pack -o artifacts
.github/workflows/ci.yml       tests the template's own solution, then installs the package,
                               generates projects with each option and builds and tests those
```

## Known limitations

- **The in-memory work source loses everything on restart.** I included it so the template runs out of the box. Real use needs a broker whose abandon or visibility timeout gives redelivery.
- **At-least-once.** An item can be handled twice: if the worker dies after the handler finishes but before `CompleteAsync`, or when a broker redelivers. Handlers must be idempotent (my [event-driven-orders-aws](https://github.com/dgrabowski-dev/event-driven-orders-aws) shows a deduplication pattern).
- **No per-item timeout.** A handler that ignores its token can hold a loop until shutdown, which is what the liveness check catches. Add a timeout per handler if your work has a known bound.
- **.NET 10 only.**

## Licence

MIT
