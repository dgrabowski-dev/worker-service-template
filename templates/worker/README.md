# Company.Worker

A background worker generated from the production-ready Worker Service template.

## Run

```bash
dotnet run --project src/Company.Worker      # Development: a demo producer feeds the in-memory queue
curl localhost:5080/health/live              # Healthy
curl localhost:5080/health/ready             # Healthy
dotnet test
docker compose up --build                    # with an OpenTelemetry dashboard on http://localhost:18888
```

## Make it yours

1. **Replace the work source.** Implement `IWorkSource` for your broker (SQS, Service Bus, RabbitMQ, a database outbox) and register it in `ServiceRegistration.cs` instead of `InMemoryWorkSource`. There is an SQS example, and how to set its visibility timeout, in [the template's README](https://github.com/dgrabowski-dev/worker-service-template#wiring-a-real-broker).
2. **Replace the handler.** Put your logic in an `IWorkItemHandler`. Throw to fail an attempt (it is retried with backoff); throw `PermanentFailureException` for bad data (dead-lettered at once); honour the `CancellationToken` so shutdown can stop you.
3. **Delete `DemoProducer`** once real work arrives.

## Settings

| Setting | Default | |
|---|---|---|
| `Worker:MaxConcurrency` | 4 | Items processed at once |
| `Worker:MaxAttempts` | 3 | Attempts before dead-lettering |
| `Worker:RetryBaseDelay` | 1 s | Doubles each retry |
| `Worker:DrainTimeout` | 20 s | On shutdown, time for in-flight items to finish before they are handed back |
| `Worker:StuckAfter` | 2 min | Liveness fails if a loop is silent this long |
| `Worker:AttemptTimeout` | unset | Optional limit per attempt; a slower attempt fails and is retried. Shorter than `StuckAfter` |
| `Host:ShutdownTimeout` | 30 s | Must exceed `DrainTimeout`; checked at startup |
| `OTEL_EXPORTER_OTLP_ENDPOINT` | unset | Export traces and metrics when set |

Invalid settings stop the worker at startup with a message naming the setting.

## Kubernetes probes

```yaml
livenessProbe:  { httpGet: { path: /health/live,  port: 8080 }, periodSeconds: 30 }
readinessProbe: { httpGet: { path: /health/ready, port: 8080 }, periodSeconds: 10 }
terminationGracePeriodSeconds: 40   # longer than Host:ShutdownTimeout
```
