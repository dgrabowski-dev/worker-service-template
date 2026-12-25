using Company.Worker.Health;
using Company.Worker.Processing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Company.Worker.Tests;

public sealed class ProcessorTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static (WorkItemProcessor Processor, InMemoryWorkSource Source, TestHandler Handler, ServiceProvider Services) Create(WorkerOptions? options = null)
    {
        var handler = new TestHandler();
        var source = new InMemoryWorkSource();
        var services = new ServiceCollection()
            .AddSingleton<IWorkItemHandler>(handler)
            .AddMetrics()
            .BuildServiceProvider();
        var processor = new WorkItemProcessor(
            source,
            services.GetRequiredService<IServiceScopeFactory>(),
            Options.Create(options ?? new WorkerOptions { RetryBaseDelay = TimeSpan.FromMilliseconds(1) }),
            new Heartbeat(TimeProvider.System),
            new Telemetry(services.GetRequiredService<System.Diagnostics.Metrics.IMeterFactory>()),
            TimeProvider.System,
            NullLogger<WorkItemProcessor>.Instance);
        return (processor, source, handler, services);
    }

    [Fact]
    public async Task A_handled_item_is_completed()
    {
        var (processor, source, _, services) = Create();
        await using var _ = services;

        await processor.ProcessAsync(new WorkItem("a", "x"), Ct);

        Assert.Equal(["a"], source.Completed.Select(i => i.Id));
    }

    [Fact]
    public async Task A_transient_failure_is_retried_until_it_succeeds()
    {
        var (processor, source, handler, services) = Create();
        await using var _ = services;
        handler.Behaviour["a"] = (attempt, _) => attempt < 3 ? throw new TimeoutException("database busy") : Task.CompletedTask;

        await processor.ProcessAsync(new WorkItem("a", "x"), Ct);

        Assert.Equal(3, handler.Attempts["a"]);
        Assert.Single(source.Completed);
        Assert.Empty(source.DeadLetters);
    }

    [Fact]
    public async Task An_item_that_fails_every_attempt_is_dead_lettered_with_the_reason()
    {
        var (processor, source, handler, services) = Create(new WorkerOptions { MaxAttempts = 4, RetryBaseDelay = TimeSpan.FromMilliseconds(1) });
        await using var _ = services;
        handler.Behaviour["a"] = (_, _) => throw new InvalidOperationException("downstream says no");

        await processor.ProcessAsync(new WorkItem("a", "x"), Ct);

        Assert.Equal(4, handler.Attempts["a"]);
        Assert.Equal(("a", "downstream says no"), source.DeadLetters.Select(d => (d.Item.Id, d.Reason)).Single());
        Assert.Empty(source.Completed);
    }

    [Fact]
    public async Task A_permanent_failure_is_dead_lettered_without_retrying()
    {
        var (processor, source, handler, services) = Create();
        await using var _ = services;
        handler.Behaviour["a"] = (_, _) => throw new PermanentFailureException("payload is not valid JSON");

        await processor.ProcessAsync(new WorkItem("a", "x"), Ct);

        Assert.Equal(1, handler.Attempts["a"]);
        Assert.Single(source.DeadLetters);
    }

    [Fact]
    public async Task An_attempt_that_runs_past_AttemptTimeout_fails_and_is_retried()
    {
        var (processor, source, handler, services) = Create(new WorkerOptions { AttemptTimeout = TimeSpan.FromMilliseconds(100), RetryBaseDelay = TimeSpan.FromMilliseconds(1) });
        await using var _ = services;
        handler.Behaviour["a"] = (attempt, token) => attempt == 1 ? Task.Delay(Timeout.InfiniteTimeSpan, token) : Task.CompletedTask;

        await processor.ProcessAsync(new WorkItem("a", "x"), Ct);

        Assert.Equal(2, handler.Attempts["a"]);
        Assert.Single(source.Completed);
        Assert.Equal(0, source.Pending); // a timeout is a failed attempt, not a shutdown: nothing was handed back
    }

    [Fact]
    public async Task An_item_that_always_times_out_is_dead_lettered_with_the_timeout_as_the_reason()
    {
        var (processor, source, handler, services) = Create(new WorkerOptions { MaxAttempts = 2, AttemptTimeout = TimeSpan.FromMilliseconds(50), RetryBaseDelay = TimeSpan.FromMilliseconds(1) });
        await using var _ = services;
        handler.Behaviour["a"] = (_, token) => Task.Delay(Timeout.InfiniteTimeSpan, token);

        await processor.ProcessAsync(new WorkItem("a", "x"), Ct);

        Assert.Equal(2, handler.Attempts["a"]);
        Assert.Contains("Worker:AttemptTimeout", source.DeadLetters.Single().Reason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Shutdown_during_a_timed_attempt_still_hands_the_item_back()
    {
        var (processor, source, handler, services) = Create(new WorkerOptions { AttemptTimeout = TimeSpan.FromSeconds(30), RetryBaseDelay = TimeSpan.FromMilliseconds(1) });
        await using var _ = services;
        handler.Behaviour["a"] = (_, token) => Task.Delay(Timeout.InfiniteTimeSpan, token);
        using var drain = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));

        await processor.ProcessAsync(new WorkItem("a", "x"), drain.Token);

        Assert.Equal(1, source.Pending);
        Assert.Empty(source.DeadLetters);
    }

    [Fact]
    public async Task Each_attempt_gets_its_own_service_scope()
    {
        var scopes = new List<IServiceProvider>();
        var services = new ServiceCollection()
            .AddScoped<IWorkItemHandler>(sp => new ScopeRecorder(sp, scopes))
            .AddMetrics()
            .BuildServiceProvider();
        await using var _ = services;
        var source = new InMemoryWorkSource();
        var processor = new WorkItemProcessor(source, services.GetRequiredService<IServiceScopeFactory>(), Options.Create(new WorkerOptions { RetryBaseDelay = TimeSpan.FromMilliseconds(1) }), new Heartbeat(TimeProvider.System), new Telemetry(services.GetRequiredService<System.Diagnostics.Metrics.IMeterFactory>()), TimeProvider.System, NullLogger<WorkItemProcessor>.Instance);

        await processor.ProcessAsync(new WorkItem("a", "x"), Ct);

        Assert.Equal(3, scopes.Distinct().Count()); // a failed attempt's DbContext and the like are not reused
    }

    private sealed class ScopeRecorder(IServiceProvider scope, List<IServiceProvider> scopes) : IWorkItemHandler
    {
        public Task HandleAsync(WorkItem item, CancellationToken cancellationToken)
        {
            scopes.Add(scope);
            return scopes.Count < 3 ? throw new TimeoutException() : Task.CompletedTask;
        }
    }
}
