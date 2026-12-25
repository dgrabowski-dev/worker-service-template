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

The package says `netstandard2.0` on nuget.org. That's only because a template package has to declare a framework: it contains no code, only the project files `dotnet new` copies. **The worker it generates targets .NET 10.**

## What you get

| Concern | What the template does | Test |
|---|---|---|
| **Graceful shutdown** | On SIGTERM it stops taking work. In-flight items get `DrainTimeout` to finish; anything still running is cancelled and **handed back to the queue**, not lost. `DrainTimeout < ShutdownTimeout` is checked at startup. Docker's `stop_grace_period` and the Kubernetes `terminationGracePeriodSeconds` example are set above both. | `An_item_in_flight_at_shutdown_is_allowed_to_finish`, `…after_the_drain_timeout_is_handed_back_to_the_queue`, `No_new_items_are_taken_once_shutdown_starts` |
| **Liveness that means something** | Each processing loop reports a heartbeat, including while idle. `/health/live` fails when a loop has been silent for `StuckAfter`, which is the deadlocked worker a "process is running" check never notices. | `Liveness_fails_when_a_loop_stops_reporting` |
| **Readiness** | `/health/ready` is false while starting and **once shutdown begins**, so a draining instance is not counted as available. | `Readiness_fails_once_shutdown_has_started`, `Both_endpoints_are_healthy_on_a_running_worker` |
| **Retries and dead-lettering** | Failed attempts retry with exponential backoff, up to `MaxAttempts`. `PermanentFailureException` dead-letters at once with the reason. A fresh DI scope per attempt means a failed attempt's DbContext is never reused. | `A_transient_failure_is_retried…`, `…dead_lettered_with_the_reason`, `A_permanent_failure…`, `Each_attempt_gets_its_own_service_scope` |
| **Per-attempt timeout** (optional) | Set `Worker:AttemptTimeout` and an attempt that runs longer has its token cancelled and counts as a failed attempt: retried, then dead-lettered with the timeout as the reason. Shutdown still hands the item back rather than failing it. Must be shorter than `StuckAfter`. | `An_attempt_that_runs_past_AttemptTimeout…`, `An_item_that_always_times_out…`, `Shutdown_during_a_timed_attempt…` |
| **Validated settings** | Data annotations plus cross-field rules, with `ValidateOnStart`. A typo stops the worker at startup with the setting's name, not hours later. | `Invalid_settings_stop_the_worker_at_startup` (5 cases), `The_shipped_settings_are_valid` |
| **Structured logs** | Serilog, compact JSON in production (with trace and span ids), readable text in Development, `WorkItemId` on every line. Source-generated `LoggerMessage`, so no boxing or parsing. | |
| **Traces and metrics** | OpenTelemetry: an activity per item; counters for processed, retried, dead-lettered and abandoned items; a duration histogram; runtime metrics. Exported over OTLP when `OTEL_EXPORTER_OTLP_ENDPOINT` is set. `docker compose up` includes the Aspire dashboard to see them. | |
| **Container** | Multi-stage build onto the chiseled ASP.NET image: no shell, non-root. | |

## How a work item flows

![A processing loop receives an item, then up to MaxAttempts times calls the handler: on success it completes the item, on a transient failure or timeout it waits and retries, on a permanent failure or the last attempt it dead-letters it, and when cancelled at shutdown it abandons it for redelivery](https://raw.githubusercontent.com/dgrabowski-dev/worker-service-template/main/docs/work-item-flow.png)

Two tokens make shutdown graceful. `stoppingToken` stops the loops from **receiving**. `drainToken`, cancelled `DrainTimeout` after shutdown starts, stops **handling**. I split them so a worker stops picking up new items straight away but still gets time to finish the ones it has.

## Wiring a real broker

The generated project uses an in-memory queue, so it runs with nothing installed. For production, implement `IWorkSource` for your broker and register it in `ServiceRegistration.cs` instead. Here is Amazon SQS (package `AWSSDK.SQS`):

```csharp
using System.Collections.Concurrent;
using Amazon.SQS;
using Amazon.SQS.Model;

namespace Company.Worker.Processing;

/// <summary>
/// Amazon SQS. A received message stays invisible to other consumers for the visibility timeout; deleting it
/// completes it, and setting its visibility to zero hands it back at once.
/// </summary>
public sealed class SqsWorkSource(IAmazonSQS sqs, string queueUrl, string deadLetterQueueUrl) : IWorkSource
{
    // Must be longer than the longest this worker can hold one item, or SQS hands it to a second worker while
    // the first is still on it: MaxAttempts × AttemptTimeout, plus the retry delays. 3 × 60 s + 1 s + 2 s < 300 s.
    private const int VisibilityTimeoutSeconds = 300;

    private readonly ConcurrentDictionary<string, string> receipts = new(); // message id -> receipt handle

    public bool IsReady => true;

    public async ValueTask<WorkItem> ReceiveAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            var response = await sqs.ReceiveMessageAsync(new ReceiveMessageRequest
            {
                QueueUrl = queueUrl,
                MaxNumberOfMessages = 1,
                WaitTimeSeconds = 20, // long polling: an empty queue costs one request per 20 seconds
                VisibilityTimeout = VisibilityTimeoutSeconds,
                MessageSystemAttributeNames = ["ApproximateReceiveCount"],
            }, cancellationToken);

            if (response.Messages is [var message, ..])
            {
                receipts[message.MessageId] = message.ReceiptHandle;
                var deliveries = message.Attributes?.GetValueOrDefault("ApproximateReceiveCount") is { } count ? int.Parse(count, System.Globalization.CultureInfo.InvariantCulture) : 1;
                return new WorkItem(message.MessageId, message.Body, deliveries);
            }
        }
    }

    public async ValueTask CompleteAsync(WorkItem item, CancellationToken cancellationToken)
    {
        if (receipts.TryRemove(item.Id, out var receipt))
        {
            await sqs.DeleteMessageAsync(queueUrl, receipt, cancellationToken);
        }
    }

    public async ValueTask AbandonAsync(WorkItem item, CancellationToken cancellationToken)
    {
        if (receipts.TryRemove(item.Id, out var receipt))
        {
            await sqs.ChangeMessageVisibilityAsync(queueUrl, receipt, 0, cancellationToken); // visible again now
        }
    }

    public async ValueTask DeadLetterAsync(WorkItem item, string reason, CancellationToken cancellationToken)
    {
        await sqs.SendMessageAsync(new SendMessageRequest
        {
            QueueUrl = deadLetterQueueUrl,
            MessageBody = item.Payload,
            MessageAttributes = new() { ["Reason"] = new MessageAttributeValue { DataType = "String", StringValue = reason } },
        }, cancellationToken);
        await CompleteAsync(item, cancellationToken); // remove the original only once the copy is safe
    }
}
```

**Set the visibility timeout from the worker's settings.** While the worker holds a message, SQS keeps it hidden, but only for the visibility timeout. If the timeout runs out first, SQS gives the same message to another worker while the first is still processing it. So the timeout must be longer than the most time one item can take: `MaxAttempts × AttemptTimeout`, plus the retry delays (`RetryBaseDelay × (2^(MaxAttempts−1) − 1)`). This is why `AttemptTimeout` matters with a real broker: without it, an item has no upper bound. For work that is long but healthy, extend the visibility instead (`ChangeMessageVisibility`) from a timer while the handler runs.

On shutdown, `AbandonAsync` sets the visibility to zero, so another instance picks the message up at once rather than when the timeout runs out.

The other brokers have the same four operations under other names:

| `IWorkSource` | Azure Service Bus (peek-lock) | RabbitMQ |
|---|---|---|
| `ReceiveAsync` | `ReceiveMessageAsync`; the lock duration is the visibility timeout | `BasicConsume` with manual acks |
| `CompleteAsync` | `CompleteMessageAsync` | `BasicAck` |
| `AbandonAsync` | `AbandonMessageAsync` | `BasicNack(requeue: true)` |
| `DeadLetterAsync` | `DeadLetterMessageAsync(reason)` | `BasicNack(requeue: false)` with a dead-letter exchange |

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
- **`AttemptTimeout` is cooperative.** It cancels the handler's token, so it stops handlers that pass the token on to their I/O. A handler that ignores its token still holds its loop, and that's what the liveness check catches.
- **Generated projects target .NET 10.**

## Release notes

[CHANGELOG.md](https://github.com/dgrabowski-dev/worker-service-template/blob/main/CHANGELOG.md)

## Support

I maintain this in my spare time.

- **Bugs, questions and ideas:** [open an issue](https://github.com/dgrabowski-dev/worker-service-template/issues/new/choose). I usually reply within a week.
- **Security problems:** report them privately, as [SECURITY.md](https://github.com/dgrabowski-dev/worker-service-template/blob/main/SECURITY.md) explains.
- **Fixes reach new projects only.** A generated project is your own code from then on, so the [changelog](https://github.com/dgrabowski-dev/worker-service-template/blob/main/CHANGELOG.md) says what to change by hand when a fix matters.

## Licence

MIT
