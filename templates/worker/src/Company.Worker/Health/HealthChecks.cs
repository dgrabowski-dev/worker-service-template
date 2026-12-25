using Company.Worker.Processing;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;

namespace Company.Worker.Health;

/// <summary>
/// Liveness: is the process making progress? A loop that has not reported in for StuckAfter is deadlocked or hung
/// on I/O without a timeout. Restarting is the fix, which is what an orchestrator does when liveness fails.
/// </summary>
internal sealed class LivenessCheck(Heartbeat heartbeat, IOptions<WorkerOptions> options) : IHealthCheck
{
    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        var silent = heartbeat.SilentLongerThan(options.Value.StuckAfter);
        return Task.FromResult(silent.Count == 0
            ? HealthCheckResult.Healthy($"{heartbeat.Loops} loops reporting")
            : HealthCheckResult.Unhealthy($"Loops {string.Join(", ", silent.Select(s => $"{s.Loop} (silent {s.Silent:g})"))} have stopped reporting"));
    }
}

/// <summary>
/// Readiness: should this instance get work? Not until the host has started and the queue is reachable, and not once
/// shutdown has begun, so a rolling deployment stops counting a draining instance as available.
/// </summary>
internal sealed class ReadinessCheck(IWorkSource queue, IHostApplicationLifetime lifetime) : IHealthCheck
{
    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        if (lifetime.ApplicationStopping.IsCancellationRequested)
        {
            return Task.FromResult(HealthCheckResult.Unhealthy("Shutting down"));
        }

        if (!lifetime.ApplicationStarted.IsCancellationRequested)
        {
            return Task.FromResult(HealthCheckResult.Unhealthy("Starting"));
        }

        return Task.FromResult(queue.IsReady ? HealthCheckResult.Healthy() : HealthCheckResult.Unhealthy("Queue not reachable"));
    }
}
