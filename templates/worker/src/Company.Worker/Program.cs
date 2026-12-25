using Company.Worker;
using Company.Worker.Processing;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using Serilog;

try
{
    var builder = WebApplication.CreateSlimBuilder(args);

    // The host owns its logger; the static Log.Logger is left alone, so several hosts can share a process (tests do).
    builder.Services.AddSerilog(
        (services, logger) => logger
            .ReadFrom.Configuration(builder.Configuration)
            .ReadFrom.Services(services)
            .Enrich.FromLogContext()
            .Enrich.WithProperty("Application", builder.Environment.ApplicationName),
        preserveStaticLogger: true);

    builder.Services.AddWorkerProcessing(builder.Configuration);
    if (builder.Environment.IsDevelopment())
    {
        builder.Services.AddHostedService<DemoProducer>();
    }

    // Traces and metrics go to any OTLP endpoint (Aspire dashboard, Jaeger, Grafana, Honeycomb...) when
    // OTEL_EXPORTER_OTLP_ENDPOINT is set; without it nothing is exported and nothing fails.
    var otel = builder.Services.AddOpenTelemetry()
        .ConfigureResource(r => r.AddService(builder.Environment.ApplicationName))
        .WithTracing(t => t.AddSource(Telemetry.Name))
        .WithMetrics(m => m.AddMeter(Telemetry.Name).AddRuntimeInstrumentation());
    if (!string.IsNullOrWhiteSpace(builder.Configuration["OTEL_EXPORTER_OTLP_ENDPOINT"]))
    {
        otel.UseOtlpExporter();
    }

    var app = builder.Build();

    // Liveness only checks that the process makes progress (restart if not); readiness also checks dependencies.
    app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = c => c.Tags.Contains("live") });
    app.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = c => c.Tags.Contains("ready") });

    await app.RunAsync();
    return 0;
}
catch (Exception ex) when (ex is not HostAbortedException)
{
    // Failures before or outside the host's logger (invalid settings, a bad appsettings.json) still reach the console.
    await using var fatal = new LoggerConfiguration().WriteTo.Console().CreateLogger();
    fatal.Fatal(ex, "The worker stopped because of an unhandled exception");
    return 1;
}

/// <summary>Visible to WebApplicationFactory in the tests.</summary>
public partial class Program;
