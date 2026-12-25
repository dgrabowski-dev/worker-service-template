using System.Net;
using Company.Worker.Health;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

namespace Company.Worker.Tests;

public sealed class HealthTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Liveness_fails_when_a_loop_stops_reporting()
    {
        var clock = new FakeTimeProvider();
        var heartbeat = new Heartbeat(clock);
        var check = new LivenessCheck(heartbeat, Options.Create(new WorkerOptions { StuckAfter = TimeSpan.FromMinutes(2) }));
        heartbeat.Beat(0);
        heartbeat.Beat(1);

        clock.Advance(TimeSpan.FromMinutes(1));
        heartbeat.Beat(0);
        Assert.Equal(HealthStatus.Healthy, (await check.CheckHealthAsync(new HealthCheckContext(), Ct)).Status);

        clock.Advance(TimeSpan.FromMinutes(1.5)); // loop 1 silent for 2.5 minutes, loop 0 for 1.5
        var result = await check.CheckHealthAsync(new HealthCheckContext(), Ct);
        Assert.Equal(HealthStatus.Unhealthy, result.Status);
        Assert.Contains("Loops 1 ", result.Description, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Both_endpoints_are_healthy_on_a_running_worker()
    {
        await using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(b => b.UseEnvironment("Testing"));
        using var client = factory.CreateClient();

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health/live", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health/ready", Ct)).StatusCode);
    }

    [Fact]
    public async Task Readiness_fails_once_shutdown_has_started()
    {
        using var lifetime = new FakeLifetime();
        var check = new ReadinessCheck(new Processing.InMemoryWorkSource(), lifetime);

        Assert.Equal("Starting", (await check.CheckHealthAsync(new HealthCheckContext(), Ct)).Description);
        lifetime.Start();
        Assert.Equal(HealthStatus.Healthy, (await check.CheckHealthAsync(new HealthCheckContext(), Ct)).Status);
        lifetime.StopApplication();
        Assert.Equal("Shutting down", (await check.CheckHealthAsync(new HealthCheckContext(), Ct)).Description);
    }

    [Theory]
    [InlineData("Worker:MaxConcurrency", "0")]
    [InlineData("Worker:RetryBaseDelay", "00:00:00")]
    [InlineData("Worker:DrainTimeout", "00:01:00")] // longer than the host's 30 second shutdown timeout
    [InlineData("Worker:StuckAfter", "00:00:01")]
    [InlineData("Worker:AttemptTimeout", "00:05:00")] // longer than StuckAfter: a slow but healthy attempt would fail liveness
    public async Task Invalid_settings_stop_the_worker_at_startup(string key, string value)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?> { [key] = value });
        builder.Services.AddWorkerProcessing(builder.Configuration);
        using var host = builder.Build();

        var error = await Assert.ThrowsAsync<OptionsValidationException>(() => host.StartAsync(Ct));
        Assert.Contains(key.Split(':')[1], error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_shipped_settings_are_valid()
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration.AddJsonFile(Path.Combine(AppContext.BaseDirectory, "appsettings.json"), optional: false);
        builder.Services.AddWorkerProcessing(builder.Configuration);
        using var host = builder.Build();

        await host.StartAsync(Ct);
        await host.StopAsync(Ct);
    }

    private sealed class FakeLifetime : IHostApplicationLifetime, IDisposable
    {
        private readonly CancellationTokenSource started = new();
        private readonly CancellationTokenSource stopping = new();

        public CancellationToken ApplicationStarted => started.Token;

        public CancellationToken ApplicationStopping => stopping.Token;

        public CancellationToken ApplicationStopped => CancellationToken.None;

        public void Start() => started.Cancel();

        public void StopApplication() => stopping.Cancel();

        public void Dispose()
        {
            started.Dispose();
            stopping.Dispose();
        }
    }
}
