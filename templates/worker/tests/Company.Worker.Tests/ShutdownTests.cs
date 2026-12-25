using Company.Worker.Processing;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Company.Worker.Tests;

/// <summary>The real host, as Program.cs builds it, with a scripted handler.</summary>
public sealed class ShutdownTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static WebApplicationFactory<Program> Factory(TestHandler handler, string drainTimeout = "00:00:05") =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseEnvironment("Testing");
            b.UseSetting("Worker:DrainTimeout", drainTimeout);
            b.UseSetting("Worker:MaxConcurrency", "1");
            b.UseSetting("Host:ShutdownTimeout", "00:00:10");
            b.ConfigureTestServices(s => s.AddScoped<IWorkItemHandler>(_ => handler));
        });

    [Fact]
    public async Task An_item_in_flight_at_shutdown_is_allowed_to_finish()
    {
        var handler = new TestHandler();
        var finish = new TaskCompletionSource();
        handler.Behaviour["slow"] = async (_, ct) =>
        {
            await Task.Delay(TimeSpan.FromMilliseconds(500), ct);
            finish.SetResult();
        };
        await using var factory = Factory(handler);
        _ = factory.Server; // start the host
        var source = factory.Services.GetRequiredService<InMemoryWorkSource>();

        await source.EnqueueAsync(new WorkItem("slow", "x"), Ct);
        await handler.Started.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        await factory.Services.GetRequiredService<IHostApplicationLifetime>().StopAsyncAndWait();

        Assert.True(finish.Task.IsCompletedSuccessfully);
        Assert.Equal(["slow"], source.Completed.Select(i => i.Id));
    }

    [Fact]
    public async Task An_item_still_running_after_the_drain_timeout_is_handed_back_to_the_queue()
    {
        var handler = new TestHandler();
        handler.Behaviour["stuck"] = (_, ct) => Task.Delay(Timeout.Infinite, ct);
        await using var factory = Factory(handler, drainTimeout: "00:00:00.300");
        _ = factory.Server;
        var source = factory.Services.GetRequiredService<InMemoryWorkSource>();

        await source.EnqueueAsync(new WorkItem("stuck", "x"), Ct);
        await handler.Started.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        await factory.Services.GetRequiredService<IHostApplicationLifetime>().StopAsyncAndWait();

        Assert.Empty(source.Completed);
        Assert.Equal(1, source.Pending); // abandoned, so another instance picks it up
    }

    [Fact]
    public async Task No_new_items_are_taken_once_shutdown_starts()
    {
        var handler = new TestHandler();
        handler.Behaviour["first"] = (_, ct) => Task.Delay(TimeSpan.FromMilliseconds(300), ct);
        await using var factory = Factory(handler);
        _ = factory.Server;
        var source = factory.Services.GetRequiredService<InMemoryWorkSource>();

        await source.EnqueueAsync(new WorkItem("first", "x"), Ct);
        await handler.Started.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        await source.EnqueueAsync(new WorkItem("second", "x"), Ct);
        await factory.Services.GetRequiredService<IHostApplicationLifetime>().StopAsyncAndWait();

        Assert.Equal(["first"], source.Completed.Select(i => i.Id));
        Assert.False(handler.Attempts.ContainsKey("second"));
    }
}

internal static class LifetimeExtensions
{
    /// <summary>Requests shutdown and waits until the host reports it has stopped.</summary>
    public static async Task StopAsyncAndWait(this IHostApplicationLifetime lifetime)
    {
        var stopped = new TaskCompletionSource();
        using var registration = lifetime.ApplicationStopped.Register(stopped.SetResult);
        lifetime.StopApplication();
        await stopped.Task.WaitAsync(TimeSpan.FromSeconds(30));
    }
}
