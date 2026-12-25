using System.Diagnostics;
using Company.Worker.Health;
using Microsoft.Extensions.Options;

namespace Company.Worker.Processing;

/// <summary>
/// Runs <see cref="WorkerOptions.MaxConcurrency"/> loops that receive and handle items, with retries, dead-lettering
/// and a graceful shutdown:
/// <list type="number">
/// <item>On stop, the loops take no new items.</item>
/// <item>Items in flight get <see cref="WorkerOptions.DrainTimeout"/> to finish.</item>
/// <item>Anything still running is cancelled and abandoned, so the queue redelivers it, rather than lost.</item>
/// </list>
/// </summary>
internal sealed partial class WorkItemProcessor(
    IWorkSource queue,
    IServiceScopeFactory scopes,
    IOptions<WorkerOptions> options,
    Heartbeat heartbeat,
    Telemetry telemetry,
    TimeProvider clock,
    ILogger<WorkItemProcessor> logger) : BackgroundService
{
    private readonly CancellationTokenSource drain = new();
    private readonly WorkerOptions settings = options.Value;

    protected override Task ExecuteAsync(CancellationToken stoppingToken)
    {
        LogStarting(settings.MaxConcurrency);
        var loops = Enumerable.Range(0, settings.MaxConcurrency).Select(i => RunLoopAsync(i, stoppingToken));
        return Task.WhenAll(loops);
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        LogDraining(settings.DrainTimeout);
        drain.CancelAfter(settings.DrainTimeout);
        await base.StopAsync(cancellationToken); // cancels stoppingToken, then waits for ExecuteAsync
        LogStopped();
    }

    public override void Dispose()
    {
        drain.Dispose();
        base.Dispose();
    }

    private async Task RunLoopAsync(int loop, CancellationToken stoppingToken)
    {
        heartbeat.Beat(loop);
        while (!stoppingToken.IsCancellationRequested)
        {
            WorkItem item;

            // Receiving waits on the stopping token: no new work once shutdown starts. It also gives up after a while
            // with nothing to do, so an idle loop still reports in and is not mistaken for a stuck one. Cancelling
            // (rather than abandoning the wait with WaitAsync) matters: a receive left pending could take an item
            // later and lose it.
            using (var idle = new CancellationTokenSource(settings.StuckAfter / 2, clock))
            using (var receive = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, idle.Token))
            {
                try
                {
                    item = await queue.ReceiveAsync(receive.Token);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (OperationCanceledException) when (idle.IsCancellationRequested)
                {
                    heartbeat.Beat(loop); // idle, not stuck
                    continue;
                }
            }

            heartbeat.Beat(loop);

            // ...but handling uses the drain token, so an item that has started gets the drain timeout to finish.
            await ProcessAsync(item, drain.Token);
            heartbeat.Beat(loop);
        }
    }

    internal async Task ProcessAsync(WorkItem item, CancellationToken cancellationToken)
    {
        using var activity = Telemetry.Source.StartActivity("process work item", ActivityKind.Consumer);
        activity?.SetTag("work_item.id", item.Id);
        activity?.SetTag("work_item.delivery_count", item.DeliveryCount);
        using var scope = logger.BeginScope(new Dictionary<string, object> { ["WorkItemId"] = item.Id });
        var started = clock.GetTimestamp();

        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await using var services = scopes.CreateAsyncScope(); // a fresh scope per attempt, like a request
                await HandleWithinTimeoutAsync(services.ServiceProvider.GetRequiredService<IWorkItemHandler>(), item, cancellationToken);
                await queue.CompleteAsync(item, CancellationToken.None);
                telemetry.Processed.Add(1);
                break;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                LogAbandoned(item.Id, attempt);
                activity?.SetStatus(ActivityStatusCode.Error, "abandoned at shutdown");
                await queue.AbandonAsync(item, CancellationToken.None);
                telemetry.Abandoned.Add(1);
                break;
            }
            catch (Exception ex) when (ex is PermanentFailureException || attempt >= settings.MaxAttempts)
            {
                LogDeadLettered(ex, item.Id, attempt);
                activity?.SetStatus(ActivityStatusCode.Error, ex.Message);
                await queue.DeadLetterAsync(item, ex.Message, CancellationToken.None);
                telemetry.DeadLettered.Add(1);
                break;
            }
            catch (Exception ex)
            {
                var delay = settings.RetryBaseDelay * Math.Pow(2, attempt - 1);
                LogRetrying(ex, item.Id, attempt, delay);
                telemetry.Retried.Add(1);
                try
                {
                    await Task.Delay(delay, clock, cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    await queue.AbandonAsync(item, CancellationToken.None);
                    telemetry.Abandoned.Add(1);
                    break;
                }
            }
        }

        telemetry.Duration.Record(clock.GetElapsedTime(started).TotalSeconds);
    }

    /// <summary>
    /// Runs one attempt. With <see cref="WorkerOptions.AttemptTimeout"/> set, the handler's token is also cancelled when
    /// the attempt runs too long, and that surfaces as a <see cref="TimeoutException"/>: an ordinary failed attempt, not
    /// the shutdown cancellation that hands the item back to the queue.
    /// </summary>
    private async Task HandleWithinTimeoutAsync(IWorkItemHandler handler, WorkItem item, CancellationToken drainToken)
    {
        if (settings.AttemptTimeout is not { } timeout)
        {
            await handler.HandleAsync(item, drainToken);
            return;
        }

        using var limit = new CancellationTokenSource(timeout, clock);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(drainToken, limit.Token);
        try
        {
            await handler.HandleAsync(item, linked.Token);
        }
        catch (OperationCanceledException ex) when (limit.IsCancellationRequested && !drainToken.IsCancellationRequested)
        {
            throw new TimeoutException($"The attempt took longer than Worker:AttemptTimeout ({timeout}).", ex);
        }
    }

    [LoggerMessage(LogLevel.Information, "Processing with {Concurrency} loops")]
    private partial void LogStarting(int concurrency);

    [LoggerMessage(LogLevel.Information, "Stopping: taking no new work, in-flight items have {DrainTimeout} to finish")]
    private partial void LogDraining(TimeSpan drainTimeout);

    [LoggerMessage(LogLevel.Information, "Stopped")]
    private partial void LogStopped();

    [LoggerMessage(LogLevel.Warning, "Attempt {Attempt} for {WorkItemId} failed; retrying in {Delay}")]
    private partial void LogRetrying(Exception exception, string workItemId, int attempt, TimeSpan delay);

    [LoggerMessage(LogLevel.Error, "{WorkItemId} dead-lettered after {Attempt} attempts")]
    private partial void LogDeadLettered(Exception exception, string workItemId, int attempt);

    [LoggerMessage(LogLevel.Warning, "{WorkItemId} abandoned at shutdown during attempt {Attempt}; the queue will redeliver it")]
    private partial void LogAbandoned(string workItemId, int attempt);
}
